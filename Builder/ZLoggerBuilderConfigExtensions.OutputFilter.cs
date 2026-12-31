using LyuLogExtension.Core;
using Microsoft.Extensions.Logging;

namespace LyuLogExtension.Builder;

/// <summary>
/// ZLoggerBuilder 输出级别过滤器配置扩展
/// </summary>
public static partial class ZLoggerBuilderConfigExtensions
{
    /// <summary>
    /// 为最后添加的文件输出设置独立过滤器（若尚未添加文件输出则忽略）
    /// </summary>
    /// <param name="builder">构建器</param>
    /// <param name="category">类别名称</param>
    /// <param name="minLevel">最小日志级别</param>
    public static ZLoggerBuilder WithOutputFilter(
        this ZLoggerBuilder builder,
        string category,
        LogLevel minLevel
    )
    {
        ArgumentNullException.ThrowIfNull(builder);

        var lastOutput = builder.Config.Outputs.LastOrDefault();
        if (lastOutput != null)
        {
            lastOutput.CategoryFilters[category] = minLevel;
        }
        return builder;
    }

    /// <summary>
    /// 为最后添加的文件输出设置多个独立过滤器（若尚未添加文件输出则忽略）
    /// </summary>
    public static ZLoggerBuilder WithOutputFilters(
        this ZLoggerBuilder builder,
        Dictionary<string, LogLevel> filters
    )
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(filters);

        var lastOutput = builder.Config.Outputs.LastOrDefault();
        if (lastOutput != null)
        {
            foreach (var filter in filters)
            {
                lastOutput.CategoryFilters[filter.Key] = filter.Value;
            }
        }
        return builder;
    }

    /// <summary>
    /// 设置最后添加的文件输出不使用全局过滤器（若尚未添加文件输出则忽略）
    /// </summary>
    public static ZLoggerBuilder WithoutGlobalFilters(this ZLoggerBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        var lastOutput = builder.Config.Outputs.LastOrDefault();
        if (lastOutput != null)
        {
            lastOutput.UseGlobalFilters = false;
        }
        return builder;
    }

    /// <summary>
    /// 为最后添加的文件输出添加分类白名单前缀（仅写入匹配前缀的日志，忽略大小写）
    /// </summary>
    public static ZLoggerBuilder OnlyCategory(this ZLoggerBuilder builder, string categoryPrefix)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(categoryPrefix);

        var lastOutput = GetRequiredLastOutput(builder);
        CategoryPrefixMatcher.AddDistinct(lastOutput.IncludeCategories, [categoryPrefix]);
        return builder;
    }

    /// <summary>
    /// 为最后添加的文件输出添加多个分类白名单前缀（命中任一即写入，忽略大小写）
    /// </summary>
    public static ZLoggerBuilder OnlyCategories(this ZLoggerBuilder builder, params string[] categoryPrefixes)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(categoryPrefixes);

        var normalized = CategoryPrefixMatcher.Normalize(categoryPrefixes);
        if (normalized.Length == 0)
        {
            throw new ArgumentException("至少需要提供一个非空的分类前缀。", nameof(categoryPrefixes));
        }

        var lastOutput = GetRequiredLastOutput(builder);
        CategoryPrefixMatcher.AddDistinct(lastOutput.IncludeCategories, normalized);
        return builder;
    }

    /// <summary>
    /// 为最后添加的文件输出添加分类排除前缀（匹配前缀的日志不写入此输出，忽略大小写）
    /// </summary>
    public static ZLoggerBuilder ExcludeCategory(this ZLoggerBuilder builder, string categoryPrefix)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(categoryPrefix);

        var lastOutput = GetRequiredLastOutput(builder);
        CategoryPrefixMatcher.AddDistinct(lastOutput.ExcludeCategories, [categoryPrefix]);
        return builder;
    }

    /// <summary>
    /// 为最后添加的文件输出添加多个分类排除前缀（匹配任一前缀的日志不写入此输出，忽略大小写）
    /// </summary>
    public static ZLoggerBuilder ExcludeCategories(this ZLoggerBuilder builder, params string[] categoryPrefixes)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(categoryPrefixes);

        var lastOutput = GetRequiredLastOutput(builder);
        CategoryPrefixMatcher.AddDistinct(lastOutput.ExcludeCategories, categoryPrefixes);
        return builder;
    }

    /// <summary>
    /// 将最后添加的文件输出设为独占分流：其白名单分类自动从其他未设白名单的通用文件输出中排除。
    /// 注意：需配合 <see cref="OnlyCategory"/> / <see cref="OnlyCategories"/> 或 <see cref="AddFeatureOutput(ZLoggerBuilder, string, string, LogLevel, LogLevel?, string?, bool)"/> 配置白名单前缀才会生效。
    /// </summary>
    public static ZLoggerBuilder Exclusive(this ZLoggerBuilder builder, bool enabled = true)
    {
        ArgumentNullException.ThrowIfNull(builder);

        var lastOutput = GetRequiredLastOutput(builder);
        lastOutput.IsExclusive = enabled;
        return builder;
    }

    /// <summary>
    /// 为控制台设置独立过滤器
    /// </summary>
    public static ZLoggerBuilder WithConsoleFilter(
        this ZLoggerBuilder builder,
        string category,
        LogLevel minLevel
    )
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Config.ConsoleCategoryFilters[category] = minLevel;
        return builder;
    }

    /// <summary>
    /// 为控制台设置多个独立过滤器
    /// </summary>
    public static ZLoggerBuilder WithConsoleFilters(
        this ZLoggerBuilder builder,
        Dictionary<string, LogLevel> filters
    )
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(filters);

        foreach (var filter in filters)
        {
            builder.Config.ConsoleCategoryFilters[filter.Key] = filter.Value;
        }
        return builder;
    }

    /// <summary>
    /// 设置控制台不使用全局过滤器
    /// </summary>
    public static ZLoggerBuilder WithConsoleWithoutGlobalFilters(this ZLoggerBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Config.ConsoleUseGlobalFilters = false;
        return builder;
    }

    /// <summary>
    /// 为控制台添加分类白名单前缀（仅输出匹配前缀的日志，忽略大小写）
    /// </summary>
    public static ZLoggerBuilder WithConsoleOnlyCategory(this ZLoggerBuilder builder, string categoryPrefix)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(categoryPrefix);

        CategoryPrefixMatcher.AddDistinct(builder.Config.ConsoleIncludeCategories, [categoryPrefix]);
        return builder;
    }

    /// <summary>
    /// 为控制台添加多个分类白名单前缀（命中任一即输出，忽略大小写）
    /// </summary>
    public static ZLoggerBuilder WithConsoleOnlyCategories(
        this ZLoggerBuilder builder,
        params string[] categoryPrefixes
    )
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(categoryPrefixes);

        var normalized = CategoryPrefixMatcher.Normalize(categoryPrefixes);
        if (normalized.Length == 0)
        {
            throw new ArgumentException("至少需要提供一个非空的分类前缀。", nameof(categoryPrefixes));
        }

        CategoryPrefixMatcher.AddDistinct(builder.Config.ConsoleIncludeCategories, normalized);
        return builder;
    }

    /// <summary>
    /// 为控制台添加分类排除前缀（匹配前缀的日志不输出到控制台，忽略大小写）
    /// </summary>
    public static ZLoggerBuilder WithConsoleExcludeCategory(this ZLoggerBuilder builder, string categoryPrefix)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(categoryPrefix);

        CategoryPrefixMatcher.AddDistinct(builder.Config.ConsoleExcludeCategories, [categoryPrefix]);
        return builder;
    }

    /// <summary>
    /// 为控制台添加多个分类排除前缀（匹配任一前缀的日志不输出到控制台，忽略大小写）
    /// </summary>
    public static ZLoggerBuilder WithConsoleExcludeCategories(
        this ZLoggerBuilder builder,
        params string[] categoryPrefixes
    )
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(categoryPrefixes);

        CategoryPrefixMatcher.AddDistinct(builder.Config.ConsoleExcludeCategories, categoryPrefixes);
        return builder;
    }

    private static LogOutputConfig GetRequiredLastOutput(ZLoggerBuilder builder)
    {
        return builder.Config.Outputs.LastOrDefault()
            ?? throw new InvalidOperationException("请先调用 AddFileOutput / AddFeatureOutput 等方法添加文件输出，再配置输出路由或过滤规则。");
    }
}
