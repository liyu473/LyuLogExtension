using LyuLogExtension.Core;
using Microsoft.Extensions.Logging;
using ZLogger.Providers;

namespace LyuLogExtension.Builder;

/// <summary>
/// ZLoggerBuilder 文件输出配置扩展
/// </summary>
public static partial class ZLoggerBuilderConfigExtensions
{
    /// <summary>
    /// 添加文件输出
    /// </summary>
    /// <param name="builder">构建器</param>
    /// <param name="path">日志文件路径</param>
    /// <param name="minLevel">最小日志级别（包含）</param>
    /// <param name="maxLevel">最大日志级别（包含），null 表示无上限</param>
    public static ZLoggerBuilder AddFileOutput(
        this ZLoggerBuilder builder,
        string path,
        LogLevel minLevel = LogLevel.Trace,
        LogLevel? maxLevel = null)
    {
        builder.Config.Outputs.Add(new LogOutputConfig
        {
            Path = path,
            MinLevel = minLevel,
            MaxLevel = maxLevel
        });
        return builder;
    }

    /// <summary>
    /// 添加文件输出（带滚动配置）
    /// </summary>
    public static ZLoggerBuilder AddFileOutput(
        this ZLoggerBuilder builder,
        string path,
        LogLevel minLevel,
        LogLevel? maxLevel,
        RollingInterval rollingInterval,
        int rollingSizeKB)
    {
        builder.Config.Outputs.Add(new LogOutputConfig
        {
            Path = path,
            MinLevel = minLevel,
            MaxLevel = maxLevel,
            RollingInterval = rollingInterval,
            RollingSizeKB = rollingSizeKB
        });
        return builder;
    }

    /// <summary>
    /// 添加 Trace 文件输出（Trace + Debug）
    /// </summary>
    public static ZLoggerBuilder AddTraceOutput(this ZLoggerBuilder builder, string path = "logs/trace/")
    {
        return builder.AddFileOutput(path, LogLevel.Trace, LogLevel.Debug);
    }

    /// <summary>
    /// 添加 Info 文件输出（Information 及以上）
    /// </summary>
    public static ZLoggerBuilder AddInfoOutput(this ZLoggerBuilder builder, string path = "logs/")
    {
        return builder.AddFileOutput(path, LogLevel.Information);
    }

    /// <summary>
    /// 添加 Error 文件输出（Error 及以上）
    /// </summary>
    public static ZLoggerBuilder AddErrorOutput(this ZLoggerBuilder builder, string path = "logs/error/")
    {
        return builder.AddFileOutput(path, LogLevel.Error);
    }

    /// <summary>
    /// 添加按功能/模块区分的文件输出（单个分类前缀白名单）
    /// </summary>
    /// <param name="builder">构建器</param>
    /// <param name="featureName">功能名称，未指定 path 时默认输出到 logs/{featureName}/</param>
    /// <param name="categoryPrefix">允许写入此输出的日志分类前缀（忽略大小写）</param>
    /// <param name="minLevel">最小日志级别（包含）</param>
    /// <param name="maxLevel">最大日志级别（包含），null 表示无上限</param>
    /// <param name="path">自定义输出目录或文件前缀（为 null 时使用 logs/{featureName}/）</param>
    /// <param name="exclusive">是否独占分流（为 true 时，自动从其他未设白名单的通用文件输出中排除）</param>
    public static ZLoggerBuilder AddFeatureOutput(
        this ZLoggerBuilder builder,
        string featureName,
        string categoryPrefix,
        LogLevel minLevel = LogLevel.Trace,
        LogLevel? maxLevel = null,
        string? path = null,
        bool exclusive = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(categoryPrefix);
        return builder.AddFeatureOutput(featureName, [categoryPrefix], minLevel, maxLevel, path, exclusive);
    }

    /// <summary>
    /// 添加按功能/模块区分的文件输出（多个分类前缀白名单）
    /// </summary>
    /// <param name="builder">构建器</param>
    /// <param name="featureName">功能名称，未指定 path 时默认输出到 logs/{featureName}/</param>
    /// <param name="categoryPrefixes">允许写入此输出的日志分类前缀集合（命中任一即写入，忽略大小写）</param>
    /// <param name="minLevel">最小日志级别（包含）</param>
    /// <param name="maxLevel">最大日志级别（包含），null 表示无上限</param>
    /// <param name="path">自定义输出目录或文件前缀（为 null 时使用 logs/{featureName}/）</param>
    /// <param name="exclusive">是否独占分流（为 true 时，自动从其他未设白名单的通用文件输出中排除）</param>
    public static ZLoggerBuilder AddFeatureOutput(
        this ZLoggerBuilder builder,
        string featureName,
        IEnumerable<string> categoryPrefixes,
        LogLevel minLevel = LogLevel.Trace,
        LogLevel? maxLevel = null,
        string? path = null,
        bool exclusive = false)
    {
        ArgumentNullException.ThrowIfNull(categoryPrefixes);

        var prefixes = categoryPrefixes
            .Where(static prefix => !string.IsNullOrWhiteSpace(prefix))
            .Select(static prefix => prefix.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (prefixes.Count == 0)
        {
            throw new ArgumentException("至少需要提供一个非空的分类前缀。", nameof(categoryPrefixes));
        }

        string resolvedPath;
        if (!string.IsNullOrWhiteSpace(path))
        {
            resolvedPath = path;
        }
        else
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(featureName);
            var normalizedFeature = featureName.Trim().Trim('/', '\\');
            if (string.IsNullOrWhiteSpace(normalizedFeature))
            {
                throw new ArgumentException("功能名称不能为空或仅包含路径分隔符。", nameof(featureName));
            }

            resolvedPath = $"logs/{normalizedFeature}/";
        }

        builder.Config.Outputs.Add(new LogOutputConfig
        {
            Path = resolvedPath,
            MinLevel = minLevel,
            MaxLevel = maxLevel,
            IncludeCategories = prefixes,
            IsExclusive = exclusive
        });

        return builder;
    }
}
