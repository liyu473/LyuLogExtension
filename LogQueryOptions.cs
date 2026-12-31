using Microsoft.Extensions.Logging;

namespace LyuLogExtension;

public sealed class LogQueryOptions
{
    public DateTime? StartTime { get; set; }

    public DateTime? EndTime { get; set; }

    public IReadOnlyCollection<LogLevel>? Levels { get; set; }

    /// <summary>
    /// 按单个分类前缀筛选（忽略大小写，例如 "LyuMotionFlow.Flow.Loading"）
    /// </summary>
    public string? CategoryPrefix { get; set; }

    /// <summary>
    /// 按多个分类前缀筛选（忽略大小写，命中任一前缀即满足）
    /// </summary>
    public IReadOnlyCollection<string>? CategoryPrefixes { get; set; }

    /// <summary>
    /// 按关键字筛选（匹配 Message 与 Category）
    /// </summary>
    public string? Keyword { get; set; }

    /// <summary>
    /// 关键字匹配使用的字符串比较方式（默认忽略大小写）
    /// </summary>
    public StringComparison KeywordComparison { get; set; } = StringComparison.OrdinalIgnoreCase;

    public bool SortDescending { get; set; } = true;

    public int PageNumber { get; set; } = 1;

    public int PageSize { get; set; } = 200;
}
