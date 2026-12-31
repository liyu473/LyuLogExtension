using System.Diagnostics;
using LyuLogExtension.Core;
using LyuLogExtension.Extensions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace LyuLogExtension;

/// <summary>
/// ZLogger 工厂类，提供全局日志工厂管理
/// </summary>
public static class ZLogFactory
{
    private static readonly object FactorySyncRoot = new();
    private static ILoggerFactory? _customFactory;
    private static PendingFactorySlot? _pendingSlot;
    private static readonly ZLoggerConfig DefaultConfig = new();

    private static readonly Lazy<ILoggerFactory> LazyDefaultFactory = new(
        CreateDefaultFactory,
        LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>
    /// 默认 Factory（支持线程安全的懒加载，若已通过 AddZLogger 登记延迟工厂则优先原子实例化并共享）
    /// </summary>
    public static ILoggerFactory Factory
    {
        get
        {
            while (true)
            {
                PendingFactorySlot? slot;
                ILoggerFactory? current;
                lock (FactorySyncRoot)
                {
                    slot = _pendingSlot;
                    current = _customFactory;
                }

                if (slot is null)
                {
                    return current ?? LazyDefaultFactory.Value;
                }

                // 在锁外执行工厂构造，避免与外部代码或文件 I/O 形成锁竞争
                var built = slot.GetOrCreate();
                lock (FactorySyncRoot)
                {
                    if (ReferenceEquals(_pendingSlot, slot))
                    {
                        _pendingSlot = null;
                        _customFactory = built;
                        return built;
                    }
                }
            }
        }
    }

    /// <summary>
    /// 获取指定类型的 Logger
    /// </summary>
    public static ILogger<T> Get<T>() => Factory.CreateLogger<T>();

    /// <summary>
    /// 获取指定分类名称的 Logger（适合功能/操作模块命名日志）
    /// </summary>
    public static ILogger Get(string categoryName) => Factory.CreateLogger(categoryName);

    /// <summary>
    /// 配置初始化全局 LoggerFactory（静态方式）
    /// </summary>
    public static void Configure(Action<Builder.ZLoggerBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);

        var builder = new Builder.ZLoggerBuilder();
        configure(builder);
        var newFactory = builder.Build();

        ILoggerFactory? previous;
        lock (FactorySyncRoot)
        {
            _pendingSlot = null;
            previous = _customFactory;
            _customFactory = newFactory;
        }

        if (previous is not null && !ReferenceEquals(previous, newFactory))
        {
            previous.Dispose();
        }
    }

    #region 内部方法

    /// <summary>
    /// 获取已设置的自定义工厂（若未显式配置或尚未实例化则为 null）
    /// </summary>
    internal static ILoggerFactory? CustomFactory
    {
        get
        {
            lock (FactorySyncRoot)
            {
                return _customFactory;
            }
        }
    }

    /// <summary>
    /// 获取当前存活的已配置自定义工厂（排除已释放实例）
    /// </summary>
    internal static ILoggerFactory? TryGetActiveCustomFactory()
    {
        lock (FactorySyncRoot)
        {
            return _customFactory is null or CompositeLoggerFactory { IsDisposed: true }
                ? null
                : _customFactory;
        }
    }

    /// <summary>
    /// 设置自定义 LoggerFactory（内部使用）
    /// </summary>
    internal static void SetFactory(ILoggerFactory factory)
    {
        lock (FactorySyncRoot)
        {
            _pendingSlot = null;
            _customFactory = factory;
        }
    }

    /// <summary>
    /// 登记延迟构建槽位：注册期不立刻创建定时器与文件流，无论静态 ZLogFactory.Get 还是 DI 解析先到达均共享同一实例
    /// </summary>
    internal static PendingFactorySlot RegisterPendingFactory(Func<CompositeLoggerFactory> factoryCreator)
    {
        var slot = new PendingFactorySlot(factoryCreator);
        lock (FactorySyncRoot)
        {
            _pendingSlot = slot;
        }

        return slot;
    }

    /// <summary>
    /// 物化已登记的延迟构建槽位；若之前物化的实例已被前一个容器释放，则按需重建新实例
    /// </summary>
    internal static CompositeLoggerFactory MaterializePendingFactory(PendingFactorySlot slot)
    {
        var built = slot.GetOrCreate();
        if (built.IsDisposed)
        {
            built = slot.CreateFresh();
            lock (FactorySyncRoot)
            {
                if (ReferenceEquals(_pendingSlot, slot))
                {
                    _pendingSlot = null;
                }

                _customFactory = built;
            }

            return built;
        }

        lock (FactorySyncRoot)
        {
            if (ReferenceEquals(_pendingSlot, slot))
            {
                _pendingSlot = null;
                _customFactory = built;
            }
        }

        return built;
    }

    /// <summary>
    /// 仅当全局静态引用仍指向指定工厂实例时将其置空，避免工厂释放后留下悬垂引用
    /// </summary>
    internal static void ClearFactoryIfMatch(ILoggerFactory factory)
    {
        lock (FactorySyncRoot)
        {
            if (ReferenceEquals(_customFactory, factory))
            {
                _customFactory = null;
            }
        }
    }

    /// <summary>
    /// 使用指定配置创建 LoggerFactory（内部使用）
    /// </summary>
    internal static CompositeLoggerFactory CreateFactoryWithConfig(
        ZLoggerConfig config,
        bool enableCleanup = true,
        bool deferDiResolution = false)
    {
        var baseDirectory = config.ResolveEffectiveBaseDirectory();
        var factories = new List<ILoggerFactory>();

        foreach (var output in config.Outputs)
        {
            if (output.IsExclusive && output.IncludeCategories.Count == 0)
            {
                Trace.TraceWarning(
                    $"[LyuLogExtension] 输出 '{output.Path}' 启用了 Exclusive，但未配置任何白名单分类前缀（OnlyCategory / IncludeCategories），独占分流不会生效。");
            }
        }

        // 汇总所有独占功能输出的白名单前缀，自动从其他未配置白名单的通用文件输出中排除
        var exclusiveCategories = CategoryPrefixMatcher.Normalize(
            config.Outputs
                .Where(static output => output.IsExclusive && output.IncludeCategories.Count > 0)
                .SelectMany(static output => output.IncludeCategories));

        foreach (var output in config.Outputs)
        {
            var extraExcludes = output.IncludeCategories.Count == 0 && exclusiveCategories.Length > 0
                ? exclusiveCategories
                : null;
            factories.Add(output.CreateFactoryForOutput(config, baseDirectory, extraExcludes));
        }

        // 如果没有配置任何输出，添加默认输出
        if (factories.Count == 0)
        {
            var defaultOutput = new LogOutputConfig { Path = "logs/" };
            factories.Add(defaultOutput.CreateFactoryForOutput(config, baseDirectory));
        }

        // 添加控制台工厂
        if (config.EnableConsole || config.EnableConsoleWithDetails)
        {
            factories.Add(config.CreateConsoleFactory());
        }

        // 独立添加额外配置工厂，确保不依赖控制台启用且不受控制台专属过滤规则影响
        if (config.AdditionalConfiguration is not null)
        {
            factories.Add(config.CreateAdditionalFactory());
        }

        var cleanupService = enableCleanup && config.RetentionDays > 0
            ? new LogCleanupService(config, config.ResolveCleanupDirectories(baseDirectory))
            : null;

        // 始终挂载轻量级拦截管线（无拦截器时 IsEmptyAndResolved 直接零开销短路），
        // 以便静态 ZLogFactory.Configure 创建的工厂后续通过 services.AddZLogger() 复用时也能无缝绑定 DI 拦截器
        var interceptorPipeline = new LogInterceptorPipeline(config.Interceptors, deferDiResolution);

        var queryConfiguration = config.CreateQueryConfiguration(baseDirectory);

        return new CompositeLoggerFactory([.. factories], queryConfiguration, cleanupService, interceptorPipeline);
    }

    /// <summary>
    /// 从 IConfiguration 创建 LoggerFactory（内部使用）
    /// </summary>
    internal static ILoggerFactory CreateFactoryFromConfiguration(
        IConfiguration configuration,
        string configSectionName = "ZLogger",
        Action<ILoggingBuilder>? configureLogging = null)
    {
        var config = configuration.ParseFromConfiguration(configSectionName);
        config.AdditionalConfiguration = configureLogging;
        return CreateFactoryWithConfig(config);
    }

    private static ILoggerFactory CreateDefaultFactory()
    {
        return CreateFactoryWithConfig(DefaultConfig);
    }

    /// <summary>
    /// 延迟工厂注册槽位，保证首次触发时只构造一次实例
    /// </summary>
    internal sealed class PendingFactorySlot(Func<CompositeLoggerFactory> creator)
    {
        private readonly Lazy<CompositeLoggerFactory> _lazy = new(
            creator,
            LazyThreadSafetyMode.ExecutionAndPublication);

        public CompositeLoggerFactory GetOrCreate() => _lazy.Value;

        public CompositeLoggerFactory CreateFresh() => creator();
    }

    #endregion
}
