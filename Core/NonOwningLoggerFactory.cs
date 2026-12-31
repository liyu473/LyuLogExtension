using Microsoft.Extensions.Logging;

namespace LyuLogExtension.Core;

/// <summary>
/// 不接管底层 LoggerFactory 生命周期的轻量透明包装器：
/// 使外部/静态工厂接入 DI 容器时既能绑定 DI 拦截器并继承查询配置，又绝不会在容器释放时误销毁外部工厂。
/// </summary>
internal sealed class NonOwningLoggerFactory : ILoggerFactory
{
    private readonly ILoggerFactory _inner;
    private readonly IServiceProvider? _attachedServiceProvider;
    private int _disposed;

    public NonOwningLoggerFactory(ILoggerFactory inner, IServiceProvider? attachedServiceProvider = null)
    {
        _inner = inner is NonOwningLoggerFactory wrapper ? wrapper._inner : inner;
        _attachedServiceProvider = attachedServiceProvider;
    }

    internal LogQueryConfiguration? QueryConfiguration =>
        (_inner as CompositeLoggerFactory)?.QueryConfiguration;

    public void AddProvider(ILoggerProvider provider) => _inner.AddProvider(provider);

    public ILogger CreateLogger(string categoryName) => _inner.CreateLogger(categoryName);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return;

        // 仅解绑当前容器的 DI 拦截器引用，保留底层外部/静态工厂完好存活
        if (_attachedServiceProvider is not null && _inner is CompositeLoggerFactory composite)
        {
            composite.DetachServiceProvider(_attachedServiceProvider);
        }
    }
}
