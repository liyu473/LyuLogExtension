using System.Diagnostics;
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
/// 日志拦截执行管线：负责无锁延迟解析 DI 拦截器、重入保护、异常隔离与资源释放
/// </summary>
internal sealed class LogInterceptorPipeline : IDisposable
{
    private const int ResolveStateUnresolved = 0;
    private const int ResolveStateResolving = 1;
    private const int ResolveStateResolved = 2;

    // AsyncLocal 同时阻止同步递归与拦截器内 Task.Run 引发的异步死循环
    private static readonly AsyncLocal<bool> IsInInterceptor = new();

    // 正在延迟解析 DI 拦截器时的重入标记，避免拦截器构造函数写日志造成循环依赖
    private static readonly AsyncLocal<bool> IsResolvingFromDi = new();

    // 零分配保护 ShouldIntercept 过滤判断期间的同步重入
    [ThreadStatic]
    private static bool _isEvaluatingFilter;

    // 线程局部作用域收集缓冲，避免无活跃作用域或收集作用域时分配闭包
    [ThreadStatic]
    private static List<object?>? _threadScopeBuffer;

    private static readonly Action<object?, object?> AppendScopeToBuffer = static (scope, _) =>
    {
        (_threadScopeBuffer ??= []).Add(scope);
    };

    private readonly LogInterceptorDescriptor[] _descriptors;
    private readonly bool _deferDiResolution;
    private readonly ILogInterceptor[] _baseInterceptors;
    private readonly List<IDisposable> _ownedDisposables = [];

    private volatile ILogInterceptor[] _activeInterceptors;
    private int _resolveState;
    private IServiceProvider? _serviceProvider;
    private int _disposed;

    public LogInterceptorPipeline(IReadOnlyList<LogInterceptorDescriptor> descriptors, bool deferDiResolution)
    {
        _descriptors = [.. descriptors];
        _deferDiResolution = deferDiResolution;

        // 静态模式下没有 DI 容器，立即构造所有拦截器；DI 模式下先缓存直接实例，等待容器就绪后合并解析
        if (!deferDiResolution)
        {
            _baseInterceptors = BuildStaticInterceptors();
            _activeInterceptors = _baseInterceptors;
            _resolveState = ResolveStateResolved;
        }
        else
        {
            _baseInterceptors = ExtractDirectInterceptors();
            _activeInterceptors = _baseInterceptors;
            _resolveState = ResolveStateUnresolved;
        }
    }

    internal LoggerExternalScopeProvider ScopeProvider { get; } = new();

    /// <summary>
    /// 当前是否已释放或已完成解析且无任何活跃拦截器（用于热路径跳过 Scope 压栈）
    /// </summary>
    internal bool IsEmptyAndResolved =>
        Volatile.Read(ref _disposed) == 1 ||
        (Volatile.Read(ref _resolveState) == ResolveStateResolved && _activeInterceptors.Length == 0);

    /// <summary>
    /// 绑定已构建的 DI 容器，供首次记录日志时无锁延迟解析 DI 拦截器
    /// </summary>
    internal void AttachServiceProvider(IServiceProvider serviceProvider)
    {
        if (Volatile.Read(ref _disposed) == 1)
            return;

        var previous = Interlocked.Exchange(ref _serviceProvider, serviceProvider);
        if (!ReferenceEquals(previous, serviceProvider))
        {
            Interlocked.CompareExchange(ref _resolveState, ResolveStateUnresolved, ResolveStateResolved);
        }
    }

    /// <summary>
    /// 当外部/静态工厂所绑定的 DI 容器释放时安全解绑，恢复静态拦截器集合避免访问已释放的 DI 拦截器
    /// </summary>
    internal void DetachServiceProvider(IServiceProvider serviceProvider)
    {
        if (Volatile.Read(ref _disposed) == 1)
            return;

        if (ReferenceEquals(Interlocked.CompareExchange(ref _serviceProvider, null, serviceProvider), serviceProvider))
        {
            _activeInterceptors = _baseInterceptors;
            var targetState = _deferDiResolution ? ResolveStateUnresolved : ResolveStateResolved;
            Interlocked.CompareExchange(ref _resolveState, targetState, ResolveStateResolved);
        }
    }

    /// <summary>
    /// 检查是否存在命中指定类别与级别的拦截器（用于 IsEnabled 短路判断）
    /// </summary>
    public bool HasMatchingInterceptor(string category, LogLevel logLevel)
    {
        if (IsEmptyAndResolved ||
            logLevel == LogLevel.None ||
            _isEvaluatingFilter ||
            IsInInterceptor.Value ||
            IsResolvingFromDi.Value)
        {
            return false;
        }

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
        if (IsEmptyAndResolved ||
            logLevel == LogLevel.None ||
            _isEvaluatingFilter ||
            IsInInterceptor.Value ||
            IsResolvingFromDi.Value)
        {
            return false;
        }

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

                // 命中时直接同步固化消息与作用域快照，零闭包分配且确保异步投递后安全可读
                context ??= new LogInterceptContext(
                    DateTimeOffset.Now,
                    logLevel,
                    category,
                    eventId,
                    exception,
                    FormatMessageSafe(formatter, state, exception),
                    CollectScopes(ScopeProvider));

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
            if (enteredGuard)
                IsInInterceptor.Value = false;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return;

        Interlocked.Exchange(ref _serviceProvider, null);
        _activeInterceptors = [];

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
        while (true)
        {
            if (Volatile.Read(ref _disposed) == 1)
                return [];

            if (Volatile.Read(ref _resolveState) == ResolveStateResolved)
                return _activeInterceptors;

            var sp = Volatile.Read(ref _serviceProvider);
            if (sp is null || IsResolvingFromDi.Value)
                return _activeInterceptors;

            // 无锁单飞解析：绝不在持锁状态下调用 DI 容器，避免与容器单例锁形成 AB-BA 死锁
            if (Interlocked.CompareExchange(ref _resolveState, ResolveStateResolving, ResolveStateUnresolved) != ResolveStateUnresolved)
                return _activeInterceptors;

            ILogInterceptor[]? resolvedInterceptors = null;
            IsResolvingFromDi.Value = true;
            try
            {
                var diInterceptors = sp.GetServices<ILogInterceptor>().ToList();
                resolvedInterceptors = MergeInterceptors(diInterceptors);
            }
            catch (Exception ex)
            {
                // 隔离所有 DI 解析异常，避免击穿 IsEnabled/Log 与业务线程
                Trace.TraceError($"[LyuLogExtension] Failed to resolve DI log interceptors: {ex}");
            }
            finally
            {
                IsResolvingFromDi.Value = false;
            }

            if (Volatile.Read(ref _disposed) == 1)
            {
                _activeInterceptors = [];
                Interlocked.Exchange(ref _resolveState, ResolveStateResolved);
                return [];
            }

            // 解析期间若容器被切换或解绑，放弃陈旧结果并重置状态供新容器解析
            var currentSp = Volatile.Read(ref _serviceProvider);
            if (!ReferenceEquals(sp, currentSp))
            {
                if (currentSp is null)
                {
                    _activeInterceptors = _baseInterceptors;
                }

                Interlocked.Exchange(
                    ref _resolveState,
                    currentSp is null && !_deferDiResolution
                        ? ResolveStateResolved
                        : ResolveStateUnresolved);
                continue;
            }

            if (resolvedInterceptors is not null)
            {
                _activeInterceptors = resolvedInterceptors;
            }

            Interlocked.Exchange(ref _resolveState, ResolveStateResolved);

            // 全屏障发布后再次校验容器引用，闭合与并发 AttachServiceProvider/DetachServiceProvider 之间的竞态窗口
            currentSp = Volatile.Read(ref _serviceProvider);
            if (!ReferenceEquals(sp, currentSp))
            {
                if (currentSp is null)
                {
                    _activeInterceptors = _baseInterceptors;
                }

                var targetState = currentSp is null && !_deferDiResolution
                    ? ResolveStateResolved
                    : ResolveStateUnresolved;
                Interlocked.CompareExchange(ref _resolveState, targetState, ResolveStateResolved);
                continue;
            }

            return Volatile.Read(ref _disposed) == 1 ? [] : _activeInterceptors;
        }
    }

    private ILogInterceptor[] MergeInterceptors(List<ILogInterceptor> diInterceptors)
    {
        if (!_deferDiResolution)
        {
            // 静态构造的工厂后续绑定 DI 容器时，保留既有静态实例并追加 DI 中未重复的拦截器；
            // 若同一拦截器类型同时以类型方式静态注册并注册到 DI，避免重复执行两遍
            HashSet<Type>? staticTypes = null;
            foreach (var descriptor in _descriptors)
            {
                if (descriptor.InterceptorType is not null)
                {
                    staticTypes ??= [];
                    staticTypes.Add(descriptor.InterceptorType);
                }
            }

            var staticMerged = new List<ILogInterceptor>(_baseInterceptors.Length + diInterceptors.Count);
            staticMerged.AddRange(_baseInterceptors);
            foreach (var diInterceptor in diInterceptors)
            {
                if (ContainsReference(staticMerged, diInterceptor))
                    continue;

                if (staticTypes is not null && staticTypes.Contains(diInterceptor.GetType()))
                    continue;

                staticMerged.Add(diInterceptor);
            }

            return [.. staticMerged];
        }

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

        return [.. merged];
    }

    private static bool ContainsReference(List<ILogInterceptor> list, ILogInterceptor candidate)
    {
        foreach (var item in list)
        {
            if (ReferenceEquals(item, candidate))
                return true;
        }

        return false;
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

    private static string FormatMessageSafe<TState>(
        Func<TState, Exception?, string> formatter,
        TState state,
        Exception? exception)
    {
        try
        {
            return formatter(state, exception) ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static IReadOnlyList<object?> CollectScopes(LoggerExternalScopeProvider scopeProvider)
    {
        var buffer = _threadScopeBuffer;
        buffer?.Clear();

        try
        {
            scopeProvider.ForEachScope(AppendScopeToBuffer, (object?)null);

            buffer = _threadScopeBuffer;
            if (buffer is null || buffer.Count == 0)
                return [];

            return buffer.ToArray();
        }
        finally
        {
            _threadScopeBuffer?.Clear();
        }
    }
}
