using System.Runtime.ExceptionServices;
using Microsoft.Extensions.Logging;

namespace LyuLogExtension.Core;

/// <summary>
/// 组合多个 Logger，同时写入所有日志记录器，并在命中时触发拦截器管线
/// </summary>
internal sealed class CompositeLogger(
    string categoryName,
    ILogger[] loggers,
    LogInterceptorPipeline? interceptorPipeline = null,
    ExternalProviderHost? externalProviders = null) : ILogger
{
    private ILogger? _externalLogger;

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull
    {
        // 已解析且无任何拦截器时跳过 AsyncLocal 作用域压栈，减少高频请求场景的 ExecutionContext 分配
        var scopeProvider = interceptorPipeline is { IsEmptyAndResolved: false }
            ? interceptorPipeline.ScopeProvider
            : null;
        var externalLogger = GetExternalLogger();

        // 单输出且无外部 Provider/拦截器作用域时直接透传，避免多余数组与包装对象分配
        if (scopeProvider is null && externalLogger is null && loggers.Length == 1)
        {
            return loggers[0].BeginScope(state);
        }

        var count = loggers.Length + (externalLogger is null ? 0 : 1) + (scopeProvider is null ? 0 : 1);
        var scopes = new IDisposable?[count];
        var index = 0;
        for (var i = 0; i < loggers.Length; i++)
        {
            scopes[index++] = loggers[i].BeginScope(state);
        }

        if (externalLogger is not null)
        {
            scopes[index++] = externalLogger.BeginScope(state);
        }

        if (scopeProvider is not null)
        {
            scopes[index] = scopeProvider.Push(state);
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

        var externalLogger = GetExternalLogger();
        if (externalLogger is not null && externalLogger.IsEnabled(logLevel))
            return true;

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

        GetExternalLogger()?.Log(logLevel, eventId, state, exception, formatter);
    }

    private ILogger? GetExternalLogger()
    {
        if (externalProviders is null || !externalProviders.HasProviders)
            return null;

        var cached = Volatile.Read(ref _externalLogger);
        if (cached is not null)
            return cached;

        var created = externalProviders.TryCreateLogger(categoryName);
        if (created is null)
            return null;

        return Interlocked.CompareExchange(ref _externalLogger, created, null) ?? created;
    }

    /// <summary>
    /// 逆序释放多个作用域并隔离单个异常，避免前置异常导致 AsyncLocal 作用域泄漏
    /// </summary>
    private sealed class CompositeDisposable(IDisposable?[] disposables) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1)
                return;

            List<Exception>? exceptions = null;
            for (var i = disposables.Length - 1; i >= 0; i--)
            {
                var disposable = disposables[i];
                if (disposable is null)
                    continue;

                try
                {
                    disposable.Dispose();
                }
                catch (Exception ex)
                {
                    exceptions ??= [];
                    exceptions.Add(ex);
                }
            }

            if (exceptions is { Count: 1 })
            {
                ExceptionDispatchInfo.Capture(exceptions[0]).Throw();
            }
            else if (exceptions is { Count: > 1 })
            {
                throw new AggregateException(exceptions);
            }
        }
    }
}
