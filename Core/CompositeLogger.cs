using Microsoft.Extensions.Logging;

namespace LyuLogExtension.Core;

/// <summary>
/// 组合多个 Logger，同时写入所有日志记录器，并在命中时触发拦截器管线
/// </summary>
internal sealed class CompositeLogger(
    string categoryName,
    ILogger[] loggers,
    LogInterceptorPipeline? interceptorPipeline = null) : ILogger
{
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull
    {
        var scopeProvider = interceptorPipeline?.ScopeProvider;
        var count = loggers.Length + (scopeProvider is null ? 0 : 1);
        var scopes = new IDisposable?[count];
        for (var i = 0; i < loggers.Length; i++)
        {
            scopes[i] = loggers[i].BeginScope(state);
        }

        if (scopeProvider is not null)
        {
            scopes[loggers.Length] = scopeProvider.Push(state);
        }

        return new CompositeDisposable(scopes);
    }

    public bool IsEnabled(LogLevel logLevel)
    {
        if (logLevel == LogLevel.None)
            return false;

        foreach (var logger in loggers)
        {
            if (logger.IsEnabled(logLevel))
                return true;
        }

        return interceptorPipeline?.HasMatchingInterceptor(categoryName, logLevel) == true;
    }

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        if (logLevel == LogLevel.None)
            return;

        if (interceptorPipeline is not null &&
            interceptorPipeline.Execute(categoryName, logLevel, eventId, state, exception, formatter))
        {
            return;
        }

        foreach (var logger in loggers)
        {
            logger.Log(logLevel, eventId, state, exception, formatter);
        }
    }

    /// <summary>
    /// 组合多个 IDisposable，统一释放
    /// </summary>
    private sealed class CompositeDisposable(IDisposable?[] disposables) : IDisposable
    {
        public void Dispose()
        {
            foreach (var disposable in disposables)
            {
                disposable?.Dispose();
            }
        }
    }
}
