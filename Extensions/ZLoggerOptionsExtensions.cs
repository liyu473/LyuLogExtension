using System.Collections.Concurrent;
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
        string baseDirectory,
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

        // 在工厂构建期固化绝对路径前缀，确保写入、清理与查询使用统一基准目录且不受运行时 CWD 变化影响
        var resolvedPathPrefix = ZLoggerConfig.ResolveOutputPathPrefix(output.Path, baseDirectory);

        return LoggerFactory.Create(logging =>
        {
            logging.ClearProviders();
            logging.SetMinimumLevel(LogLevel.Trace);

            logging.AddZLoggerRollingFile(options =>
            {
                options.FilePathSelector = (timestamp, sequenceNumber) =>
                    $"{resolvedPathPrefix}{timestamp.ToLocalTime():yyyy-MM-dd-HH}_{sequenceNumber:000}.log";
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

            // 使用单条统一过滤谓词同时校验白名单、黑名单与分类最低级别
            logging.AddFilter(filter);
        });
    }

    /// <summary>
    /// 为 WithAdditionalConfiguration 创建独立 LoggerFactory，脱离控制台独立生效且仅继承全局过滤规则
    /// </summary>
    internal static ILoggerFactory CreateAdditionalFactory(this ZLoggerConfig config)
    {
        return LoggerFactory.Create(logging =>
        {
            logging.ClearProviders();
            logging.SetMinimumLevel(LogLevel.Trace);

            // 逐条注册全局分类过滤规则，避免无类别全局谓词覆盖用户在 WithAdditionalConfiguration 中调用的 SetMinimumLevel
            foreach (var (category, level) in config.CategoryFilters)
            {
                logging.AddFilter(category, level);
            }

            config.AdditionalConfiguration?.Invoke(logging);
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
        var includes = CategoryPrefixMatcher.Normalize(includeCategories);
        var excludes = CategoryPrefixMatcher.Normalize(excludeCategories);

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

        // 按前缀长度降序预排序，使首次命中即最长前缀规则（与 Microsoft.Extensions.Logging 一致）
        var orderedFilters = mergedFilters
            .OrderByDescending(static kv => kv.Key.Length)
            .ToArray();

        var ruleState = new CategoryFilterRuleState(minLevel, includes, excludes, orderedFilters);
        var categoryMinLevelCache = new ConcurrentDictionary<string, LogLevel>(StringComparer.OrdinalIgnoreCase);

        return (category, level) =>
        {
            if (level == LogLevel.None)
            {
                return false;
            }

            if (maxLevel.HasValue && level > maxLevel.Value)
            {
                return false;
            }

            var categoryName = category ?? string.Empty;
            var effectiveMinLevel = categoryMinLevelCache.GetOrAdd(
                categoryName,
                static (name, state) => ResolveEffectiveMinLevel(name, state),
                ruleState);

            return effectiveMinLevel != LogLevel.None && level >= effectiveMinLevel;
        };
    }

    private static LogLevel ResolveEffectiveMinLevel(string categoryName, CategoryFilterRuleState state)
    {
        if (state.Includes.Length > 0 && !CategoryPrefixMatcher.MatchesAny(categoryName, state.Includes))
        {
            return LogLevel.None;
        }

        if (state.Excludes.Length > 0 && CategoryPrefixMatcher.MatchesAny(categoryName, state.Excludes))
        {
            return LogLevel.None;
        }

        var resolvedMin = state.MinLevel;
        foreach (var (prefix, ruleMinLevel) in state.OrderedFilters)
        {
            if (prefix.Length == 0 || categoryName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                if (ruleMinLevel > resolvedMin)
                {
                    resolvedMin = ruleMinLevel;
                }

                break;
            }
        }

        return resolvedMin;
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
                if (ex is null)
                    return;

                // 直接格式化 ex.ToString()，完整保留异常类型、消息、InnerException/AggregateException 链与堆栈
                Utf8String.Format(writer, $"\n异常: {ex}");
            });
        });
    }

    /// <summary>
    /// 配置日志选项
    /// </summary>
    internal static void ConfigureOptions(this ZLoggerRollingFileOptions options)
    {
        // 文件格式化器不输出 Scope 与线程元数据，关闭采集以减少每条日志热路径的额外开销
        options.IncludeScopes = false;
        options.CaptureThreadInfo = false;
    }

    /// <summary>
    /// 从 IConfiguration 解析配置
    /// </summary>
    internal static ZLoggerConfig ParseFromConfiguration(
        this IConfiguration configuration,
        string sectionName)
    {
        var config = new ZLoggerConfig();
        config.ApplyFromConfiguration(configuration, sectionName);
        return config;
    }

    /// <summary>
    /// 将 IConfiguration 中的有效配置项合并到目标配置（未配置的键保留目标原有设置，不强行覆写）
    /// </summary>
    internal static void ApplyFromConfiguration(
        this ZLoggerConfig config,
        IConfiguration configuration,
        string sectionName)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var section = configuration.GetSection(sectionName);
        if (!section.Exists())
            return;

        // 解析全局滚动配置（仅当配置节显式提供了有效值时覆盖）
        if (Enum.TryParse<RollingInterval>(section["GlobalRollingInterval"], ignoreCase: true, out var interval))
            config.GlobalRollingInterval = interval;

        if (int.TryParse(section["GlobalRollingSizeKB"], out var sizeKB) && sizeKB > 0)
            config.GlobalRollingSizeKB = sizeKB;

        // 解析输出配置
        var outputsSection = section.GetSection("Outputs");
        if (outputsSection.Exists())
        {
            foreach (var outputSection in outputsSection.GetChildren())
            {
                var rawPath = outputSection["Path"];
                var output = new LogOutputConfig
                {
                    Path = string.IsNullOrWhiteSpace(rawPath) ? "logs/" : rawPath.Trim()
                };

                if (Enum.TryParse<LogLevel>(outputSection["MinLevel"], ignoreCase: true, out var minLevel))
                    output.MinLevel = minLevel;

                if (Enum.TryParse<LogLevel>(outputSection["MaxLevel"], ignoreCase: true, out var maxLevel))
                    output.MaxLevel = maxLevel;

                if (Enum.TryParse<RollingInterval>(outputSection["RollingInterval"], ignoreCase: true, out var outputInterval))
                    output.RollingInterval = outputInterval;

                if (int.TryParse(outputSection["RollingSizeKB"], out var outputSizeKB) && outputSizeKB > 0)
                    output.RollingSizeKB = outputSizeKB;

                if (bool.TryParse(outputSection["UseGlobalFilters"], out var useGlobalFilters))
                    output.UseGlobalFilters = useGlobalFilters;

                if (bool.TryParse(outputSection["Exclusive"], out var isExclusive))
                    output.IsExclusive = isExclusive;

                CategoryPrefixMatcher.AddDistinct(
                    output.IncludeCategories,
                    outputSection.GetSection("IncludeCategories").GetChildren().Select(static x => x.Value ?? string.Empty));

                CategoryPrefixMatcher.AddDistinct(
                    output.ExcludeCategories,
                    outputSection.GetSection("ExcludeCategories").GetChildren().Select(static x => x.Value ?? string.Empty));

                var outputLogLevelSection = outputSection.GetSection("LogLevel");
                if (outputLogLevelSection.Exists())
                {
                    foreach (var item in outputLogLevelSection.GetChildren())
                    {
                        if (Enum.TryParse<LogLevel>(item.Value, ignoreCase: true, out var level))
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
                if (Enum.TryParse<LogLevel>(item.Value, ignoreCase: true, out var level))
                    config.CategoryFilters[item.Key] = level;
            }
        }
    }

    private sealed record CategoryFilterRuleState(
        LogLevel MinLevel,
        string[] Includes,
        string[] Excludes,
        KeyValuePair<string, LogLevel>[] OrderedFilters);
}
