using Microsoft.Extensions.Logging;

namespace LyuLogExtension.Core;

/// <summary>
/// 基于委托的日志拦截器实现
/// </summary>
internal sealed class DelegateLogInterceptor : ILogInterceptor
{
    private readonly Action<LogInterceptContext> _onLog;
    private readonly Func<string, LogLevel, bool>? _filter;

    public DelegateLogInterceptor(
        Action<LogInterceptContext> onLog,
        LogLevel minLevel = LogLevel.Trace,
        LogLevel? maxLevel = null,
        string? categoryPrefix = null)
    {
        _onLog = onLog;
        MinLevel = minLevel;
        MaxLevel = maxLevel;
        CategoryPrefix = categoryPrefix;
    }

    public DelegateLogInterceptor(
        Action<LogInterceptContext> onLog,
        Func<string, LogLevel, bool> filter)
    {
        _onLog = onLog;
        _filter = filter;
    }

    public LogLevel MinLevel { get; }

    public LogLevel? MaxLevel { get; }

    public string? CategoryPrefix { get; }

    public bool ShouldIntercept(string category, LogLevel logLevel)
    {
        if (logLevel == LogLevel.None)
            return false;

        if (_filter is not null)
            return _filter(category, logLevel);

        if (logLevel < MinLevel)
            return false;

        if (MaxLevel.HasValue && logLevel > MaxLevel.Value)
            return false;

        if (!string.IsNullOrEmpty(CategoryPrefix) &&
            !category.StartsWith(CategoryPrefix, StringComparison.OrdinalIgnoreCase))
            return false;

        return true;
    }

    public void OnLog(LogInterceptContext context) => _onLog(context);
}
