using Microsoft.Extensions.Logging;

namespace LyuLogExtension;

/// <summary>
/// 日志拦截上下文，承载单条日志的元数据、固化后的消息与作用域快照以及下游输出控制位。
/// 上下文在命中拦截器时才创建并固化消息与作用域，可安全异步投递至 UI 线程或后台队列。
/// </summary>
public sealed class LogInterceptContext
{
    internal LogInterceptContext(
        DateTimeOffset timestamp,
        LogLevel logLevel,
        string category,
        EventId eventId,
        Exception? exception,
        string message,
        IReadOnlyList<object?> scopes)
    {
        Timestamp = timestamp;
        LogLevel = logLevel;
        Category = category;
        EventId = eventId;
        Exception = exception;
        Message = message;
        Scopes = scopes;
    }

    /// <summary>
    /// 日志产生时间（本地时间，含时区偏移）
    /// </summary>
    public DateTimeOffset Timestamp { get; }

    /// <summary>
    /// 日志级别
    /// </summary>
    public LogLevel LogLevel { get; }

    /// <summary>
    /// 日志类别名称（通常为类型全名）
    /// </summary>
    public string Category { get; }

    /// <summary>
    /// 事件标识
    /// </summary>
    public EventId EventId { get; }

    /// <summary>
    /// 关联异常（无异常时为 null）
    /// </summary>
    public Exception? Exception { get; }

    /// <summary>
    /// 格式化后的日志消息（命中拦截器时同步固化，可安全跨线程异步读取）
    /// </summary>
    public string Message { get; }

    /// <summary>
    /// 日志产生时刻的作用域快照列表（无活跃作用域时为空集合，可安全跨线程异步读取）
    /// </summary>
    public IReadOnlyList<object?> Scopes { get; }

    /// <summary>
    /// 是否抑制下游输出（文件、控制台等底层 Logger）。
    /// 任意拦截器将其设为 <see langword="true"/> 后，该条日志将跳过底层输出。
    /// </summary>
    public bool SuppressOutput { get; set; }
}
