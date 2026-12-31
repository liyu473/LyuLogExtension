using Microsoft.Extensions.Logging;

namespace LyuLogExtension.Core;

/// <summary>
/// 组合多个 LoggerFactory，创建的 Logger 会同时写入所有工厂并支持日志拦截器
/// </summary>
internal sealed class CompositeLoggerFactory : ILoggerFactory
{
    private readonly ILoggerFactory[] _factories;
    private readonly ExternalProviderHost _externalProviders = new();
    private readonly LogCleanupService? _cleanupService;
    private readonly LogInterceptorPipeline? _interceptorPipeline;
    private int _disposed;

    public CompositeLoggerFactory(
        ILoggerFactory[] factories,
        LogQueryConfiguration queryConfiguration,
        LogCleanupService? cleanupService = null,
        LogInterceptorPipeline? interceptorPipeline = null)
    {
        _factories = factories;
        QueryConfiguration = queryConfiguration;
        _cleanupService = cleanupService;
        _interceptorPipeline = interceptorPipeline;
    }

    internal LogQueryConfiguration QueryConfiguration { get; }

    internal bool IsDisposed => Volatile.Read(ref _disposed) == 1;

    internal void AttachServiceProvider(IServiceProvider serviceProvider)
    {
        _interceptorPipeline?.AttachServiceProvider(serviceProvider);
    }

    internal void DetachServiceProvider(IServiceProvider serviceProvider)
    {
        _interceptorPipeline?.DetachServiceProvider(serviceProvider);
    }

    public void AddProvider(ILoggerProvider provider)
    {
        _externalProviders.AddProvider(provider);
    }

    public ILogger CreateLogger(string categoryName)
    {
        var loggers = new ILogger[_factories.Length];
        for (var i = 0; i < _factories.Length; i++)
        {
            loggers[i] = _factories[i].CreateLogger(categoryName);
        }

        return new CompositeLogger(categoryName, loggers, _interceptorPipeline, _externalProviders);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return;

        // 释放时清理全局静态引用，防止宿主/容器销毁后 ZLogFactory 悬垂指向已释放实例
        ZLogFactory.ClearFactoryIfMatch(this);

        _cleanupService?.Dispose();
        _interceptorPipeline?.Dispose();

        foreach (var factory in _factories)
        {
            factory.Dispose();
        }

        _externalProviders.Dispose();
    }
}

/// <summary>
/// 外部 Provider 懒激活宿主：
/// 仅在首次调用 AddProvider 时创建专用底层 LoggerFactory，避免未调用时影响单输出零分配热路径，
/// 同时确保同一外部 Provider 仅收到单份日志并仅被释放一次。
/// </summary>
internal sealed class ExternalProviderHost : IDisposable
{
    private readonly object _syncRoot = new();
    private ILoggerFactory? _factory;
    private int _disposed;

    public bool HasProviders => Volatile.Read(ref _factory) is not null;

    public void AddProvider(ILoggerProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);

        lock (_syncRoot)
        {
            if (Volatile.Read(ref _disposed) == 1)
                throw new ObjectDisposedException(nameof(CompositeLoggerFactory));

            if (_factory is null)
            {
                var created = LoggerFactory.Create(static logging => logging.SetMinimumLevel(LogLevel.Trace));
                created.AddProvider(provider);
                Volatile.Write(ref _factory, created);
            }
            else
            {
                _factory.AddProvider(provider);
            }
        }
    }

    public ILogger? TryCreateLogger(string categoryName)
    {
        return Volatile.Read(ref _factory)?.CreateLogger(categoryName);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return;

        ILoggerFactory? factory;
        lock (_syncRoot)
        {
            factory = _factory;
            _factory = null;
        }

        factory?.Dispose();
    }
}
