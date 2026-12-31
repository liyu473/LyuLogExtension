using LyuLogExtension.Builder;
using LyuLogExtension.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace LyuLogExtension.Extensions;

/// <summary>
/// ZLogger 依赖注入扩展方法
/// </summary>
public static class ZLogServiceExtensions
{
    /// <summary>
    /// 添加 ZLogger 日志服务（使用默认配置；若此前已通过 ZLogFactory.Configure 初始化则复用其配置且不接管其释放）
    /// </summary>
    public static IServiceCollection AddZLogger(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        var capturedBaseDirectory = Path.GetFullPath(Environment.CurrentDirectory);

        services.AddSingleton<ILoggerFactory>(sp =>
        {
            if (ZLogFactory.TryGetActiveCustomFactory() is { } existing)
            {
                return WrapExistingFactoryForDi(existing, sp);
            }

            var config = new ZLoggerConfig { BaseDirectory = capturedBaseDirectory };
            var factory = ZLogFactory.CreateFactoryWithConfig(config, enableCleanup: true, deferDiResolution: true);
            factory.AttachServiceProvider(sp);
            ZLogFactory.SetFactory(factory);
            return factory;
        });
        services.TryAddSingleton(typeof(ILogger<>), typeof(Logger<>));
        services.AddSingleton<ILogQueryService>(sp =>
        {
            var loggerFactory = sp.GetService<ILoggerFactory>();
            var queryConfig = ExtractQueryConfiguration(loggerFactory)
                ?? LogQueryConfiguration.CreateDefault(capturedBaseDirectory);
            return new LogQueryService(queryConfig);
        });
        return services;
    }

    /// <summary>
    /// 添加 ZLogger 日志服务（使用链式配置）
    /// </summary>
    public static IServiceCollection AddZLogger(
        this IServiceCollection services,
        Action<ZLoggerBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        var builder = new ZLoggerBuilder();
        builder.Config.BaseDirectory = Path.GetFullPath(Environment.CurrentDirectory);
        configure(builder);

        services.RegisterBuilderInterceptorTypes(builder.Config);
        return services.RegisterDeferredManagedFactory(builder, builder.Config.CreateQueryConfiguration());
    }

    /// <summary>
    /// 添加 ZLogger 日志服务（使用自定义工厂，不由 DI 容器接管释放）
    /// </summary>
    public static IServiceCollection AddZLogger(
        this IServiceCollection services,
        ILoggerFactory customFactory)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(customFactory);

        ZLogFactory.SetFactory(customFactory);
        var queryConfig = ExtractQueryConfiguration(customFactory) ?? LogQueryConfiguration.CreateDefault();

        services.AddSingleton<ILoggerFactory>(sp => WrapExistingFactoryForDi(customFactory, sp));
        services.TryAddSingleton(typeof(ILogger<>), typeof(Logger<>));
        services.AddSingleton<ILogQueryService>(_ => new LogQueryService(queryConfig));
        return services;
    }

    /// <summary>
    /// 添加 ZLogger 日志服务（从 IConfiguration 读取配置）
    /// </summary>
    public static IServiceCollection AddZLogger(
        this IServiceCollection services,
        IConfiguration configuration,
        string configSectionName = "ZLogger")
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var builder = new ZLoggerBuilder();
        builder.Config.BaseDirectory = Path.GetFullPath(Environment.CurrentDirectory);
        builder.FromConfiguration(configuration, configSectionName);

        return services.RegisterDeferredManagedFactory(builder, builder.Config.CreateQueryConfiguration());
    }

    /// <summary>
    /// 添加 ZLogger 日志服务（从 IConfiguration 读取配置并覆盖）
    /// </summary>
    public static IServiceCollection AddZLogger(
        this IServiceCollection services,
        IConfiguration configuration,
        Action<ZLoggerBuilder> configure,
        string configSectionName = "ZLogger")
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(configure);

        var builder = new ZLoggerBuilder();
        builder.Config.BaseDirectory = Path.GetFullPath(Environment.CurrentDirectory);
        builder.FromConfiguration(configuration, configSectionName);
        configure(builder);

        services.RegisterBuilderInterceptorTypes(builder.Config);
        return services.RegisterDeferredManagedFactory(builder, builder.Config.CreateQueryConfiguration());
    }

    /// <summary>
    /// 注册由 DI 容器构造的日志拦截器（支持构造函数注入其他服务）
    /// </summary>
    public static IServiceCollection AddLogInterceptor<TInterceptor>(this IServiceCollection services)
        where TInterceptor : class, ILogInterceptor
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddEnumerable(ServiceDescriptor.Singleton<ILogInterceptor, TInterceptor>());
        return services;
    }

    /// <summary>
    /// 注册日志拦截器实例到 DI 容器（外部传入实例不由 DI 容器自动释放）
    /// </summary>
    public static IServiceCollection AddLogInterceptor(
        this IServiceCollection services,
        ILogInterceptor interceptor)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(interceptor);

        services.AddSingleton<ILogInterceptor>(interceptor);
        return services;
    }

    /// <summary>
    /// 通过工厂委托注册日志拦截器到 DI 容器
    /// </summary>
    public static IServiceCollection AddLogInterceptor(
        this IServiceCollection services,
        Func<IServiceProvider, ILogInterceptor> factory)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(factory);

        services.AddSingleton(factory);
        return services;
    }

    /// <summary>
    /// 通过委托快速注册日志拦截器到 DI 容器
    /// </summary>
    public static IServiceCollection AddLogInterceptor(
        this IServiceCollection services,
        Action<LogInterceptContext> onLog,
        LogLevel minLevel = LogLevel.Trace,
        LogLevel? maxLevel = null,
        string? categoryPrefix = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(onLog);

        services.AddSingleton<ILogInterceptor>(new DelegateLogInterceptor(onLog, minLevel, maxLevel, categoryPrefix));
        return services;
    }

    /// <summary>
    /// 通过委托与自定义过滤条件注册日志拦截器到 DI 容器
    /// </summary>
    public static IServiceCollection AddLogInterceptor(
        this IServiceCollection services,
        Action<LogInterceptContext> onLog,
        Func<string, LogLevel, bool> filter)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(onLog);
        ArgumentNullException.ThrowIfNull(filter);

        services.AddSingleton<ILogInterceptor>(new DelegateLogInterceptor(onLog, filter));
        return services;
    }

    private static void RegisterBuilderInterceptorTypes(this IServiceCollection services, ZLoggerConfig config)
    {
        foreach (var descriptor in config.Interceptors)
        {
            if (descriptor.InterceptorType is not null)
            {
                services.TryAddEnumerable(ServiceDescriptor.Singleton(typeof(ILogInterceptor), descriptor.InterceptorType));
            }
        }
    }

    /// <summary>
    /// 延迟到首次触发时再构建 CompositeLoggerFactory：
    /// ConfigureServices 阶段零定时器/文件流泄漏，且无论 ZLogFactory.Get 还是 DI 容器先访问均共享同一实例
    /// </summary>
    private static IServiceCollection RegisterDeferredManagedFactory(
        this IServiceCollection services,
        ZLoggerBuilder builder,
        LogQueryConfiguration queryConfiguration)
    {
        var pendingSlot = ZLogFactory.RegisterPendingFactory(builder.BuildForDi);

        services.AddSingleton<ILoggerFactory>(sp =>
        {
            var factory = ZLogFactory.MaterializePendingFactory(pendingSlot);
            factory.AttachServiceProvider(sp);
            return factory;
        });
        services.TryAddSingleton(typeof(ILogger<>), typeof(Logger<>));
        services.AddSingleton<ILogQueryService>(_ => new LogQueryService(queryConfiguration));
        return services;
    }

    private static ILoggerFactory WrapExistingFactoryForDi(ILoggerFactory existing, IServiceProvider serviceProvider)
    {
        if (existing is CompositeLoggerFactory composite)
        {
            composite.AttachServiceProvider(serviceProvider);
            return new NonOwningLoggerFactory(composite, serviceProvider);
        }

        return new NonOwningLoggerFactory(existing);
    }

    private static LogQueryConfiguration? ExtractQueryConfiguration(ILoggerFactory? factory) => factory switch
    {
        CompositeLoggerFactory composite => composite.QueryConfiguration,
        NonOwningLoggerFactory wrapper => wrapper.QueryConfiguration,
        _ => null
    };
}
