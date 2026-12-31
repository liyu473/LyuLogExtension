using Microsoft.Extensions.Logging;

namespace LyuLogExtension;

/// <summary>
/// 日志拦截上下文，承载单条日志的元数据、延迟格式化消息以及下游输出控制位。
/// </summary>
public sealed class LogInterceptContext
{
    private Func<string>? _messageFactory;
    private Func<IReadOnlyList<object?>>? _scopesFactory;
    private string? _message;
    private IReadOnlyList<object?>? _scopes;

    internal LogInterceptContext(
        DateTimeOffset timestamp,
        LogLevel logLevel,
        string category,
        EventId eventId,
        Exception? exception,
        Func<string> messageFactory,
        Func<IReadOnlyList<object?>>? scopesFactory = null)
    {
        Timestamp = timestamp;
        LogLevel = logLevel;
        Category = category;
        EventId = eventId;
        Exception = exception;
        _messageFactory = messageFactory;
        _scopesFactory = scopesFactory;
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
    /// 格式化后的日志消息（首次访问时按需计算并缓存）
    /// </summary>
    public string Message => _message ??= _messageFactory?.Invoke() ?? string.Empty;

    /// <summary>
    /// 当前日志作用域列表（首次访问时按需收集；无作用域时为空集合）
    /// </summary>
    public IReadOnlyList<object?> Scopes => _scopes ??= _scopesFactory?.Invoke() ?? [];

    /// <summary>
    /// 是否抑制下游输出（文件、控制台等底层 Logger）。
    /// 任意拦截器将其设为 <see langword="true"/> 后，该条日志将跳过底层输出。
    /// </summary>
    public bool SuppressOutput { get; set; }

    /// <summary>
    /// 在同步日志调用结束前固化消息并释放底层委托引用，
    /// 避免拦截器将上下文异步投递到 UI 线程（如 Dispatcher.BeginInvoke / Channel）后读取到已回收的 ZLogger 缓冲区。
    /// </summary>
    internal void Complete()
    {
        if (_message is null && _messageFactory is not null)
        {
            try
            {
                _message = _messageFactory();
            }
            catch
            {
                _message = string.Empty;
            }
        }

        _messageFactory = null;
        _scopesFactory = null;
    }
}
