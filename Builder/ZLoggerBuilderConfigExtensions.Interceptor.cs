using LyuLogExtension.Core;
using Microsoft.Extensions.Logging;

namespace LyuLogExtension.Builder;

/// <summary>
/// ZLoggerBuilder 日志拦截器配置扩展
/// </summary>
public static partial class ZLoggerBuilderConfigExtensions
{
    /// <summary>
    /// 添加自定义日志拦截器实例
    /// </summary>
    public static ZLoggerBuilder AddInterceptor(
        this ZLoggerBuilder builder,
        ILogInterceptor interceptor)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(interceptor);

        builder.Config.Interceptors.Add(new LogInterceptorDescriptor(interceptor, null));
        return builder;
    }

    /// <summary>
    /// 添加基于委托的日志拦截器，可按级别范围与类别前缀过滤
    /// </summary>
    /// <param name="builder">构建器</param>
    /// <param name="onLog">日志命中时的回调</param>
    /// <param name="minLevel">最低拦截级别（包含），默认 <see cref="LogLevel.Trace"/></param>
    /// <param name="maxLevel">最高拦截级别（包含），<see langword="null"/> 表示无上限</param>
    /// <param name="categoryPrefix">类别前缀（忽略大小写），<see langword="null"/> 表示匹配全部类别</param>
    public static ZLoggerBuilder AddInterceptor(
        this ZLoggerBuilder builder,
        Action<LogInterceptContext> onLog,
        LogLevel minLevel = LogLevel.Trace,
        LogLevel? maxLevel = null,
        string? categoryPrefix = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(onLog);

        var interceptor = new DelegateLogInterceptor(onLog, minLevel, maxLevel, categoryPrefix);
        builder.Config.Interceptors.Add(new LogInterceptorDescriptor(interceptor, null));
        return builder;
    }

    /// <summary>
    /// 添加基于委托的日志拦截器，并使用自定义过滤条件
    /// </summary>
    /// <param name="builder">构建器</param>
    /// <param name="onLog">日志命中时的回调</param>
    /// <param name="filter">过滤谓词，接收类别名称和日志级别</param>
    public static ZLoggerBuilder AddInterceptor(
        this ZLoggerBuilder builder,
        Action<LogInterceptContext> onLog,
        Func<string, LogLevel, bool> filter)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(onLog);
        ArgumentNullException.ThrowIfNull(filter);

        var interceptor = new DelegateLogInterceptor(onLog, filter);
        builder.Config.Interceptors.Add(new LogInterceptorDescriptor(interceptor, null));
        return builder;
    }

    /// <summary>
    /// 按类型注册日志拦截器。
    /// 通过 <c>services.AddZLogger(...)</c> 使用时将从 DI 容器延迟解析；
    /// 通过静态 <c>ZLogFactory.Configure(...)</c> 使用时要求具备公共无参构造函数。
    /// </summary>
    public static ZLoggerBuilder AddInterceptor<TInterceptor>(this ZLoggerBuilder builder)
        where TInterceptor : class, ILogInterceptor
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Config.Interceptors.Add(new LogInterceptorDescriptor(null, typeof(TInterceptor)));
        return builder;
    }
}
