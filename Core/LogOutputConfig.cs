using Microsoft.Extensions.Logging;
using ZLogger.Providers;

namespace LyuLogExtension.Core;

/// <summary>
/// 日志输出配置（内部使用）
/// </summary>
internal class LogOutputConfig
{
    /// <summary>
    /// 日志文件路径
    /// </summary>
    public required string Path { get; set; }

    /// <summary>
    /// 最小日志级别（包含）
    /// </summary>
    public LogLevel MinLevel { get; set; } = LogLevel.Trace;

    /// <summary>
    /// 最大日志级别（包含），null 表示无上限
    /// </summary>
    public LogLevel? MaxLevel { get; set; }

    /// <summary>
    /// 日志滚动间隔（null 使用全局配置）
    /// </summary>
    public RollingInterval? RollingInterval { get; set; }

    /// <summary>
    /// 单个日志文件最大大小 KB（null 使用全局配置）
    /// </summary>
    public int? RollingSizeKB { get; set; }

    /// <summary>
    /// 此输出的独立类别过滤器（优先于全局过滤器）
    /// </summary>
    public Dictionary<string, LogLevel> CategoryFilters { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 是否使用全局过滤器（默认 true）
    /// </summary>
    public bool UseGlobalFilters { get; set; } = true;

    /// <summary>
    /// 分类白名单前缀（非空时仅允许匹配任一前缀的分类写入）
    /// </summary>
    public List<string> IncludeCategories { get; set; } = [];

    /// <summary>
    /// 分类黑名单前缀（匹配任一前缀的分类将被排除）
    /// </summary>
    public List<string> ExcludeCategories { get; set; } = [];

    /// <summary>
    /// 是否独占分流（为 true 且配置了白名单时，自动从其他未设白名单的通用文件输出中排除）
    /// </summary>
    public bool IsExclusive { get; set; }
}
