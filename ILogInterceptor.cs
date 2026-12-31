using Microsoft.Extensions.Logging;

namespace LyuLogExtension;

/// <summary>
/// 日志拦截器契约。
/// 实现该接口可在日志写入文件或控制台的同时执行界面推送、报警联动、输出抑制等扩展逻辑。
/// </summary>
public interface ILogInterceptor
{
    /// <summary>
    /// 拦截的最低日志级别（包含），默认 <see cref="LogLevel.Trace"/>。
    /// </summary>
    LogLevel MinLevel => LogLevel.Trace;

    /// <summary>
    /// 拦截的最高日志级别（包含），默认 <see langword="null"/> 表示无上限。
    /// </summary>
    LogLevel? MaxLevel => null;

    /// <summary>
    /// 仅拦截指定类别前缀的日志（忽略大小写），默认 <see langword="null"/> 表示匹配所有类别。
    /// </summary>
    string? CategoryPrefix => null;

    /// <summary>
    /// 快速判断是否应拦截指定类别与级别的日志。
    /// 在消息格式化之前调用，用于避免未命中日志产生额外字符串分配。
    /// </summary>
    bool ShouldIntercept(string category, LogLevel logLevel)
    {
        if (logLevel == LogLevel.None || logLevel < MinLevel)
            return false;

        if (MaxLevel.HasValue && logLevel > MaxLevel.Value)
            return false;

        if (!string.IsNullOrEmpty(CategoryPrefix) &&
            !category.StartsWith(CategoryPrefix, StringComparison.OrdinalIgnoreCase))
            return false;

        return true;
    }

    /// <summary>
    /// 处理命中的日志条目。
    /// 注意：该方法在日志调用线程同步执行，请避免在其中执行耗时操作或阻塞 UI 线程。
    /// </summary>
    void OnLog(LogInterceptContext context);
}
