using LyuLogExtension.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Utf8StringInterpolation;
using ZLogger;
using ZLogger.Providers;

namespace LyuLogExtension.Extensions;

/// <summary>
/// ZLogger 内部配置扩展方法
/// </summary>
internal static class ZLoggerOptionsExtensions
{
    /// <summary>
    /// 为指定输出配置创建 LoggerFactory
    /// </summary>
    internal static ILoggerFactory CreateFactoryForOutput(
        this LogOutputConfig output,
        ZLoggerConfig globalConfig,
        IReadOnlyList<string>? extraExcludeCategories = null)
    {
        var excludeCategories = extraExcludeCategories is { Count: > 0 }
            ? [.. output.ExcludeCategories, .. extraExcludeCategories]
            : output.ExcludeCategories;

        var filter = CreateCategoryLevelFilter(
            output.MinLevel,
            output.MaxLevel,
            output.IncludeCategories,
            excludeCategories,
            output.UseGlobalFilters,
            globalConfig.CategoryFilters,
            output.CategoryFilters);

        return LoggerFactory.Create(logging =>
        {
            logging.ClearProviders();
            logging.SetMinimumLevel(LogLevel.Trace);

            logging.AddZLoggerRollingFile(options =>
            {
                options.FilePathSelector = (timestamp, sequenceNumber) =>
                    $"{output.Path}{timestamp.ToLocalTime():yyyy-MM-dd-HH}_{sequenceNumber:000}.log";
                options.RollingInterval = output.RollingInterval ?? globalConfig.GlobalRollingInterval;
                options.RollingSizeKB = output.RollingSizeKB ?? globalConfig.GlobalRollingSizeKB;

                options.ConfigureFormatter();
                options.ConfigureOptions();
            });

            // 使用单条统一过滤谓词，避免按 Category 注册规则覆盖默认谓词导致 MinLevel/MaxLevel 失效
            logging.AddFilter(filter);
        });
    }

    /// <summary>
    /// 创建控制台 LoggerFactory
    /// </summary>
    internal static ILoggerFactory CreateConsoleFactory(this ZLoggerConfig config)
    {
        var filter = CreateCategoryLevelFilter(
            LogLevel.Trace,
            null,
            config.ConsoleIncludeCategories,
            config.ConsoleExcludeCategories,
            config.ConsoleUseGlobalFilters,
            config.CategoryFilters,
            config.ConsoleCategoryFilters);

        return LoggerFactory.Create(logging =>
        {
            logging.ClearProviders();
            logging.SetMinimumLevel(LogLevel.Trace);

            if (config.EnableConsoleWithDetails)
                logging.AddZLoggerConsoleWithDetails();
            else
                logging.AddZLoggerConsoleWithTimestamp();

            // 应用额外配置
            config.AdditionalConfiguration?.Invoke(logging);

            // 使用单条统一过滤谓词同时校验白名单、黑名单与分类最低级别
            logging.AddFilter(filter);
        });
    }

    private static Func<string?, LogLevel, bool> CreateCategoryLevelFilter(
        LogLevel minLevel,
        LogLevel? maxLevel,
        IReadOnlyList<string> includeCategories,
        IReadOnlyList<string> excludeCategories,
        bool useGlobalFilters,
        IReadOnlyDictionary<string, LogLevel> globalFilters,
        IReadOnlyDictionary<string, LogLevel> localFilters)
    {
        var includes = NormalizePrefixes(includeCategories);
        var excludes = NormalizePrefixes(excludeCategories);

        // 合并全局与输出独立分类过滤器，同键时独立规则覆盖全局规则
        var mergedFilters = new Dictionary<string, LogLevel>(StringComparer.OrdinalIgnoreCase);
        if (useGlobalFilters)
        {
            foreach (var (key, value) in globalFilters)
            {
                mergedFilters[key] = value;
            }
        }

        foreach (var (key, value) in localFilters)
        {
            mergedFilters[key] = value;
        }

        // 按前缀长度降序预排序，使运行时首次命中即最长前缀规则（与 Microsoft.Extensions.Logging 一致）
        var orderedFilters = mergedFilters
            .OrderByDescending(static kv => kv.Key.Length)
            .ToArray();

        return (category, level) =>
        {
            if (level == LogLevel.None)
            {
                return false;
            }

            if (level < minLevel || (maxLevel.HasValue && level > maxLevel.Value))
            {
                return false;
            }

            var categoryName = category ?? string.Empty;

            if (includes.Length > 0 && !MatchesAnyPrefix(categoryName, includes))
            {
                return false;
            }

            if (excludes.Length > 0 && MatchesAnyPrefix(categoryName, excludes))
            {
                return false;
            }

            foreach (var (prefix, ruleMinLevel) in orderedFilters)
            {
                if (prefix.Length == 0 || categoryName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return level >= ruleMinLevel;
                }
            }

            return true;
        };
    }

    private static string[] NormalizePrefixes(IReadOnlyList<string> prefixes)
    {
        if (prefixes.Count == 0)
        {
            return [];
        }

        return prefixes
            .Where(static p => !string.IsNullOrWhiteSpace(p))
            .Select(static p => p.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static bool MatchesAnyPrefix(string categoryName, string[] prefixes)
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

    /// <summary>
    /// 配置日志格式化器
    /// </summary>
    internal static void ConfigureFormatter(this ZLoggerRollingFileOptions options)
    {
        options.UsePlainTextFormatter(formatter =>
        {
            formatter.SetPrefixFormatter(
                $"{0:local-longdate} [{1:short}] [{2}:{3}] ",
                (in MessageTemplate template, in LogInfo info) =>
                    template.Format(info.Timestamp, info.LogLevel, info.Category, info.LineNumber));

            formatter.SetExceptionFormatter((writer, ex) =>
            {
                var message = ex?.Message ?? "Unknown error";
                var stackTrace = ex?.StackTrace ?? "No stack trace available";
                Utf8String.Format(writer, $"\n异常: {message}\n堆栈: {stackTrace}");
            });
        });
    }

    /// <summary>
    /// 配置日志选项
    /// </summary>
    internal static void ConfigureOptions(this ZLoggerRollingFileOptions options)
    {
        options.IncludeScopes = true;
        options.CaptureThreadInfo = true;
    }

    /// <summary>
    /// 从 IConfiguration 解析配置
    /// </summary>
    internal static ZLoggerConfig ParseFromConfiguration(
        this IConfiguration configuration,
        string sectionName)
    {
        var config = new ZLoggerConfig();
        var section = configuration.GetSection(sectionName);

        if (!section.Exists())
            return config;

        // 解析全局滚动配置
        if (Enum.TryParse<RollingInterval>(section["GlobalRollingInterval"], out var interval))
            config.GlobalRollingInterval = interval;

        if (int.TryParse(section["GlobalRollingSizeKB"], out var sizeKB))
            config.GlobalRollingSizeKB = sizeKB;

        // 解析输出配置
        var outputsSection = section.GetSection("Outputs");
        if (outputsSection.Exists())
        {
            foreach (var outputSection in outputsSection.GetChildren())
            {
                var output = new LogOutputConfig
                {
                    Path = outputSection["Path"] ?? "logs/"
                };

                if (Enum.TryParse<LogLevel>(outputSection["MinLevel"], out var minLevel))
                    output.MinLevel = minLevel;

                if (Enum.TryParse<LogLevel>(outputSection["MaxLevel"], out var maxLevel))
                    output.MaxLevel = maxLevel;

                if (Enum.TryParse<RollingInterval>(outputSection["RollingInterval"], out var outputInterval))
                    output.RollingInterval = outputInterval;

                if (int.TryParse(outputSection["RollingSizeKB"], out var outputSizeKB))
                    output.RollingSizeKB = outputSizeKB;

                if (bool.TryParse(outputSection["UseGlobalFilters"], out var useGlobalFilters))
                    output.UseGlobalFilters = useGlobalFilters;

                if (bool.TryParse(outputSection["Exclusive"], out var isExclusive))
                    output.IsExclusive = isExclusive;

                foreach (var includeItem in outputSection.GetSection("IncludeCategories").GetChildren())
                {
                    if (!string.IsNullOrWhiteSpace(includeItem.Value))
                    {
                        output.IncludeCategories.Add(includeItem.Value.Trim());
                    }
                }

                foreach (var excludeItem in outputSection.GetSection("ExcludeCategories").GetChildren())
                {
                    if (!string.IsNullOrWhiteSpace(excludeItem.Value))
                    {
                        output.ExcludeCategories.Add(excludeItem.Value.Trim());
                    }
                }

                var outputLogLevelSection = outputSection.GetSection("LogLevel");
                if (outputLogLevelSection.Exists())
                {
                    foreach (var item in outputLogLevelSection.GetChildren())
                    {
                        if (Enum.TryParse<LogLevel>(item.Value, out var level))
                            output.CategoryFilters[item.Key] = level;
                    }
                }

                config.Outputs.Add(output);
            }
        }

        // 解析类别过滤器
        var logLevelSection = section.GetSection("LogLevel");
        if (logLevelSection.Exists())
        {
            foreach (var item in logLevelSection.GetChildren())
            {
                if (Enum.TryParse<LogLevel>(item.Value, out var level))
                    config.CategoryFilters[item.Key] = level;
            }
        }

        return config;
    }
}
