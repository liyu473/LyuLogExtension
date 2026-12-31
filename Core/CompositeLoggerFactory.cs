using Microsoft.Extensions.Logging;

namespace LyuLogExtension.Core;

/// <summary>
/// 组合多个 LoggerFactory，创建的 Logger 会同时写入所有工厂并支持日志拦截器
/// </summary>
internal sealed class CompositeLoggerFactory : ILoggerFactory
{
    private readonly ILoggerFactory[] _factories;
    private readonly LogCleanupService? _cleanupService;
    private readonly LogInterceptorPipeline? _interceptorPipeline;
    private int _disposed;

    public CompositeLoggerFactory(
        ILoggerFactory[] factories,
        LogCleanupService? cleanupService = null,
        LogInterceptorPipeline? interceptorPipeline = null)
    {
        _factories = factories;
        _cleanupService = cleanupService;
        _interceptorPipeline = interceptorPipeline;
    }

    internal void AttachServiceProvider(IServiceProvider serviceProvider)
    {
        _interceptorPipeline?.AttachServiceProvider(serviceProvider);
    }

    public void AddProvider(ILoggerProvider provider)
    {
        foreach (var factory in _factories)
        {
            factory.AddProvider(provider);
        }
    }

    public ILogger CreateLogger(string categoryName)
    {
        var loggers = new ILogger[_factories.Length];
        for (var i = 0; i < _factories.Length; i++)
        {
            loggers[i] = _factories[i].CreateLogger(categoryName);
        }
        return new CompositeLogger(categoryName, loggers, _interceptorPipeline);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return;

        _cleanupService?.Dispose();
        _interceptorPipeline?.Dispose();

        foreach (var factory in _factories)
        {
            factory.Dispose();
        }
    }
}
