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
    /// 添加 ZLogger 日志服务（使用默认配置）
    /// </summary>
    public static IServiceCollection AddZLogger(this IServiceCollection services)
    {
        if (ZLogFactory.CustomFactory is not null)
        {
            return services.RegisterExistingFactory(ZLogFactory.CustomFactory, LogQueryConfiguration.CreateDefault());
        }

        var config = new ZLoggerConfig();
        var factory = ZLogFactory.CreateFactoryWithConfig(config, enableCleanup: true, deferDiResolution: true);
        ZLogFactory.SetFactory(factory);
        return services.RegisterManagedFactory(factory, config.CreateQueryConfiguration());
    }

    /// <summary>
    /// 添加 ZLogger 日志服务（使用链式配置）
    /// </summary>
    public static IServiceCollection AddZLogger(
        this IServiceCollection services,
        Action<ZLoggerBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);

        var builder = new ZLoggerBuilder();
        configure(builder);

        services.RegisterBuilderInterceptorTypes(builder.Config);
        var factory = builder.BuildForDi();
        ZLogFactory.SetFactory(factory);
        return services.RegisterManagedFactory(factory, builder.Config.CreateQueryConfiguration());
    }

    /// <summary>
    /// 添加 ZLogger 日志服务（使用自定义工厂）
    /// </summary>
    public static IServiceCollection AddZLogger(
        this IServiceCollection services,
        ILoggerFactory customFactory)
    {
        ArgumentNullException.ThrowIfNull(customFactory);

        ZLogFactory.SetFactory(customFactory);
        return services.RegisterExistingFactory(customFactory, LogQueryConfiguration.CreateDefault());
    }

    /// <summary>
    /// 添加 ZLogger 日志服务（从 IConfiguration 读取配置）
    /// </summary>
    public static IServiceCollection AddZLogger(
        this IServiceCollection services,
        IConfiguration configuration,
        string configSectionName = "ZLogger")
    {
        var config = configuration.ParseFromConfiguration(configSectionName);
        var factory = ZLogFactory.CreateFactoryWithConfig(config, enableCleanup: true, deferDiResolution: true);
        ZLogFactory.SetFactory(factory);
        return services.RegisterManagedFactory(factory, config.CreateQueryConfiguration());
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
        ArgumentNullException.ThrowIfNull(configure);

        var builder = new ZLoggerBuilder();
        builder.FromConfiguration(configuration, configSectionName);
        configure(builder);

        services.RegisterBuilderInterceptorTypes(builder.Config);
        var factory = builder.BuildForDi();
        ZLogFactory.SetFactory(factory);
        return services.RegisterManagedFactory(factory, builder.Config.CreateQueryConfiguration());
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
    /// 注册日志拦截器实例到 DI 容器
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
    /// 注册由 DI 容器托管并绑定延迟解析的 LoggerFactory
    /// </summary>
    private static IServiceCollection RegisterManagedFactory(
        this IServiceCollection services,
        CompositeLoggerFactory factory,
        LogQueryConfiguration queryConfiguration)
    {
        services.AddSingleton<ILoggerFactory>(sp =>
        {
            factory.AttachServiceProvider(sp);
            return factory;
        });
        services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
        services.AddSingleton<ILogQueryService>(_ => new LogQueryService(queryConfiguration));
        return services;
    }

    /// <summary>
    /// 注册外部提供的 LoggerFactory 实例（不由 DI 接管释放）
    /// </summary>
    private static IServiceCollection RegisterExistingFactory(
        this IServiceCollection services,
        ILoggerFactory factory,
        LogQueryConfiguration queryConfiguration)
    {
        services.AddSingleton(factory);
        services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
        services.AddSingleton<ILogQueryService>(_ => new LogQueryService(queryConfiguration));
        return services;
    }
}
