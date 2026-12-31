using Microsoft.Extensions.Logging;

namespace LyuLogExtension.Core;

/// <summary>
/// 分类前缀归一化、去重与匹配辅助工具
/// </summary>
internal static class CategoryPrefixMatcher
{
    public static string[] Normalize(IEnumerable<string> prefixes)
    {
        List<string>? result = null;
        foreach (var raw in prefixes)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;

            var trimmed = raw.Trim();
            result ??= [];
            if (!result.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
            {
                result.Add(trimmed);
            }
        }

        return result is null ? [] : [.. result];
    }

    public static void AddDistinct(List<string> target, IEnumerable<string> prefixes)
    {
        foreach (var raw in prefixes)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;

            var trimmed = raw.Trim();
            if (!target.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
            {
                target.Add(trimmed);
            }
        }
    }

    public static bool MatchesAny(string categoryName, string[] prefixes)
    {
        foreach (var prefix in prefixes)
        {
            if (categoryName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static bool MatchesInterceptor(
        string category,
        LogLevel logLevel,
        LogLevel minLevel,
        LogLevel? maxLevel,
        string? categoryPrefix)
    {
        if (logLevel == LogLevel.None || logLevel < minLevel)
            return false;

        if (maxLevel.HasValue && logLevel > maxLevel.Value)
            return false;

        if (!string.IsNullOrEmpty(categoryPrefix) &&
            !category.StartsWith(categoryPrefix, StringComparison.OrdinalIgnoreCase))
            return false;

        return true;
    }
}
