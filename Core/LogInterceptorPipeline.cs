using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LyuLogExtension.Core;

/// <summary>
/// 拦截器注册描述项（支持直接实例与 DI 类型延迟解析，保持声明顺序）
/// </summary>
internal readonly record struct LogInterceptorDescriptor(
    ILogInterceptor? Instance,
    Type? InterceptorType);

/// <summary>
/// 日志拦截执行管线：负责延迟解析 DI 拦截器、重入保护、异常隔离与资源释放
/// </summary>
internal sealed class LogInterceptorPipeline : IDisposable
{
    // AsyncLocal 同时阻止同步递归与拦截器内 Task.Run 引发的异步死循环
    private static readonly AsyncLocal<bool> IsInInterceptor = new();

    // 正在延迟解析 DI 拦截器时的重入标记，避免拦截器构造函数写日志造成循环依赖或死锁
    private static readonly AsyncLocal<bool> IsResolvingFromDi = new();

    // 零分配保护 ShouldIntercept 过滤判断期间的同步重入
    [ThreadStatic]
    private static bool _isEvaluatingFilter;

    private readonly LogInterceptorDescriptor[] _descriptors;
    private readonly List<IDisposable> _ownedDisposables = [];
    private readonly object _resolveLock = new();

    private volatile ILogInterceptor[] _activeInterceptors;
    private volatile bool _resolved;
    private IServiceProvider? _serviceProvider;
    private int _disposed;

    public LogInterceptorPipeline(IReadOnlyList<LogInterceptorDescriptor> descriptors, bool deferDiResolution)
    {
        _descriptors = [.. descriptors];

        // 静态模式下没有 DI 容器，立即构造所有拦截器；DI 模式下先缓存直接实例，等待容器就绪后合并解析
        if (!deferDiResolution)
        {
            _activeInterceptors = BuildStaticInterceptors();
            _resolved = true;
        }
        else
        {
            _activeInterceptors = ExtractDirectInterceptors();
            _resolved = false;
        }
    }

    internal LoggerExternalScopeProvider ScopeProvider { get; } = new();

    /// <summary>
    /// 绑定已构建的 DI 容器，供首次记录日志时延迟解析 DI 拦截器
    /// </summary>
    internal void AttachServiceProvider(IServiceProvider serviceProvider)
    {
        if (Volatile.Read(ref _disposed) == 1)
            return;

        lock (_resolveLock)
        {
            if (ReferenceEquals(_serviceProvider, serviceProvider))
                return;

            _serviceProvider = serviceProvider;
            _resolved = false;
        }
    }

    /// <summary>
    /// 检查是否存在命中指定类别与级别的拦截器（用于 IsEnabled 短路判断）
    /// </summary>
    public bool HasMatchingInterceptor(string category, LogLevel logLevel)
    {
        if (logLevel == LogLevel.None || _isEvaluatingFilter || IsInInterceptor.Value || IsResolvingFromDi.Value)
            return false;

        var interceptors = GetInterceptors();
        if (interceptors.Length == 0)
            return false;

        _isEvaluatingFilter = true;
        try
        {
            foreach (var interceptor in interceptors)
            {
                try
                {
                    if (interceptor.ShouldIntercept(category, logLevel))
                        return true;
                }
                catch
                {
                    // 单个拦截器过滤异常不影响其他拦截器与正常日志流程
                }
            }
        }
        finally
        {
            _isEvaluatingFilter = false;
        }

        return false;
    }

    /// <summary>
    /// 执行所有命中的拦截器，返回是否抑制下游输出
    /// </summary>
    public bool Execute<TState>(
        string category,
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        if (logLevel == LogLevel.None || _isEvaluatingFilter || IsInInterceptor.Value || IsResolvingFromDi.Value)
            return false;

        var interceptors = GetInterceptors();
        if (interceptors.Length == 0)
            return false;

        LogInterceptContext? context = null;
        var enteredGuard = false;

        try
        {
            foreach (var interceptor in interceptors)
            {
                if (!SafeShouldIntercept(interceptor, category, logLevel))
                    continue;

                if (!enteredGuard)
                {
                    // 仅在真正命中拦截器时开启 AsyncLocal 重入守卫，避免未命中高频日志产生 ExecutionContext 分配
                    IsInInterceptor.Value = true;
                    enteredGuard = true;
                }

                context ??= new LogInterceptContext(
                    DateTimeOffset.Now,
                    logLevel,
                    category,
                    eventId,
                    exception,
                    () => formatter(state, exception) ?? string.Empty,
                    () => CollectScopes(ScopeProvider));

                try
                {
                    interceptor.OnLog(context);
                }
                catch
                {
                    // 隔离拦截器回调异常，防止影响后续拦截器、底层落盘或调用线程
                }
            }

            return context?.SuppressOutput ?? false;
        }
        finally
        {
            context?.Complete();

            if (enteredGuard)
                IsInInterceptor.Value = false;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return;

        _serviceProvider = null;

        // 仅释放非 DI 托管的自有拦截器，避免与 ServiceProvider 重复释放
        foreach (var disposable in _ownedDisposables)
        {
            try
            {
                disposable.Dispose();
            }
            catch
            {
                // 避免单个拦截器释放失败阻碍底层 LoggerFactory 刷盘释放
            }
        }
    }

    private ILogInterceptor[] GetInterceptors()
    {
        if (_resolved || Volatile.Read(ref _disposed) == 1)
            return _activeInterceptors;

        if (IsResolvingFromDi.Value)
            return [];

        lock (_resolveLock)
        {
            if (_resolved || Volatile.Read(ref _disposed) == 1)
                return _activeInterceptors;

            if (_serviceProvider is null)
                return _activeInterceptors;

            IsResolvingFromDi.Value = true;
            try
            {
                var diInterceptors = _serviceProvider.GetServices<ILogInterceptor>().ToList();
                var merged = new List<ILogInterceptor>(_descriptors.Length + diInterceptors.Count);

                // 按 Builder 声明顺序组装直接实例与 DI 拦截器，避免重复执行
                foreach (var descriptor in _descriptors)
                {
                    if (descriptor.Instance is not null)
                    {
                        merged.Add(descriptor.Instance);
                        diInterceptors.RemoveAll(x => ReferenceEquals(x, descriptor.Instance));
                    }
                    else if (descriptor.InterceptorType is not null)
                    {
                        var matchedIndex = diInterceptors.FindIndex(x => x.GetType() == descriptor.InterceptorType);
                        if (matchedIndex >= 0)
                        {
                            merged.Add(diInterceptors[matchedIndex]);
                            diInterceptors.RemoveAt(matchedIndex);
                        }
                    }
                }

                // 追加仅通过 services.AddLogInterceptor 注册的 DI 拦截器
                foreach (var remaining in diInterceptors)
                {
                    merged.Add(remaining);
                }

                _activeInterceptors = [.. merged];
                _resolved = true;
            }
            catch (ObjectDisposedException)
            {
                // 容器已释放时保留现有直接拦截器并停止重试解析
                _resolved = true;
            }
            finally
            {
                IsResolvingFromDi.Value = false;
            }

            return _activeInterceptors;
        }
    }

    private ILogInterceptor[] BuildStaticInterceptors()
    {
        if (_descriptors.Length == 0)
            return [];

        var list = new List<ILogInterceptor>(_descriptors.Length);
        foreach (var descriptor in _descriptors)
        {
            if (descriptor.Instance is not null)
            {
                list.Add(descriptor.Instance);
                TrackOwnedDisposable(descriptor.Instance);
            }
            else if (descriptor.InterceptorType is not null)
            {
                var instance = CreateStaticInterceptor(descriptor.InterceptorType);
                list.Add(instance);
                TrackOwnedDisposable(instance);
            }
        }

        return [.. list];
    }

    private ILogInterceptor[] ExtractDirectInterceptors()
    {
        var list = new List<ILogInterceptor>(_descriptors.Length);
        foreach (var descriptor in _descriptors)
        {
            if (descriptor.Instance is not null)
            {
                list.Add(descriptor.Instance);
                TrackOwnedDisposable(descriptor.Instance);
            }
        }

        return [.. list];
    }

    private static ILogInterceptor CreateStaticInterceptor(Type type)
    {
        try
        {
            return (ILogInterceptor)(Activator.CreateInstance(type)
                ?? throw new InvalidOperationException($"无法创建拦截器实例：{type.FullName}"));
        }
        catch (MissingMethodException ex)
        {
            throw new InvalidOperationException(
                $"无法无参实例化拦截器 '{type.FullName}'。带依赖注入构造参数的拦截器请通过 services.AddZLogger(...) 或 services.AddLogInterceptor<T>() 注册。",
                ex);
        }
    }

    private void TrackOwnedDisposable(ILogInterceptor interceptor)
    {
        if (interceptor is IDisposable disposable && !_ownedDisposables.Contains(disposable))
        {
            _ownedDisposables.Add(disposable);
        }
    }

    private static bool SafeShouldIntercept(ILogInterceptor interceptor, string category, LogLevel logLevel)
    {
        _isEvaluatingFilter = true;
        try
        {
            return interceptor.ShouldIntercept(category, logLevel);
        }
        catch
        {
            return false;
        }
        finally
        {
            _isEvaluatingFilter = false;
        }
    }

    private static IReadOnlyList<object?> CollectScopes(LoggerExternalScopeProvider scopeProvider)
    {
        List<object?>? scopes = null;
        scopeProvider.ForEachScope((scope, _) =>
        {
            scopes ??= [];
            scopes.Add(scope);
        }, (object?)null);

        return scopes is null ? [] : scopes;
    }
}
