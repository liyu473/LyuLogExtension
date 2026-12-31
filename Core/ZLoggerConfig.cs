using Microsoft.Extensions.Logging;
using ZLogger.Providers;

namespace LyuLogExtension.Core;

/// <summary>
/// ZLogger 配置选项（内部使用）
/// </summary>
internal class ZLoggerConfig
{
    internal static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    internal static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

    /// <summary>
    /// 解析相对输出路径时固化的基准目录（为 null 时按构建期 Environment.CurrentDirectory 固化）
    /// </summary>
    public string? BaseDirectory { get; set; }

    /// <summary>
    /// 日志输出配置列表
    /// </summary>
    public List<LogOutputConfig> Outputs { get; set; } = [];

    /// <summary>
    /// 全局日志滚动间隔（默认：每小时）
    /// </summary>
    public RollingInterval GlobalRollingInterval { get; set; } = RollingInterval.Hour;

    /// <summary>
    /// 全局单个日志文件最大大小 KB（默认：2048KB = 2MB）
    /// </summary>
    public int GlobalRollingSizeKB { get; set; } = 2048;

    /// <summary>
    /// 日志级别过滤规则
    /// Key: 类别名称（如 "System.Net.Http"）
    /// Value: 最低日志级别
    /// </summary>
    public Dictionary<string, LogLevel> CategoryFilters { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 额外的日志配置回调（如添加控制台、Debug 输出等）
    /// </summary>
    public Action<ILoggingBuilder>? AdditionalConfiguration { get; set; }

    /// <summary>
    /// 是否启用控制台输出
    /// </summary>
    public bool EnableConsole { get; set; }

    /// <summary>
    /// 是否启用控制台详情输出（带类名）
    /// </summary>
    public bool EnableConsoleWithDetails { get; set; }

    /// <summary>
    /// 控制台独立过滤器（优先于全局过滤器）
    /// </summary>
    public Dictionary<string, LogLevel> ConsoleCategoryFilters { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 控制台是否使用全局过滤器（默认 true）
    /// </summary>
    public bool ConsoleUseGlobalFilters { get; set; } = true;

    /// <summary>
    /// 控制台分类白名单前缀（非空时仅允许匹配任一前缀的分类输出）
    /// </summary>
    public List<string> ConsoleIncludeCategories { get; set; } = [];

    /// <summary>
    /// 控制台分类黑名单前缀（匹配任一前缀的分类将被排除）
    /// </summary>
    public List<string> ConsoleExcludeCategories { get; set; } = [];

    /// <summary>
    /// 日志文件保留天数（默认：7天，0 表示不清理）
    /// </summary>
    public int RetentionDays { get; set; } = 7;

    /// <summary>
    /// 是否启用后台定时清理（默认：true）
    /// </summary>
    public bool EnableBackgroundCleanup { get; set; } = true;

    /// <summary>
    /// 后台清理间隔（默认：1小时）
    /// </summary>
    public TimeSpan CleanupInterval { get; set; } = TimeSpan.FromHours(1);

    /// <summary>
    /// 日志拦截器注册列表（保持声明顺序）
    /// </summary>
    public List<LogInterceptorDescriptor> Interceptors { get; set; } = [];

    internal string ResolveEffectiveBaseDirectory()
    {
        return string.IsNullOrWhiteSpace(BaseDirectory)
            ? Path.GetFullPath(Environment.CurrentDirectory)
            : Path.GetFullPath(BaseDirectory);
    }

    internal LogQueryConfiguration CreateQueryConfiguration(string? baseDirectory = null)
    {
        var effectiveBase = string.IsNullOrWhiteSpace(baseDirectory)
            ? ResolveEffectiveBaseDirectory()
            : Path.GetFullPath(baseDirectory);

        if (Outputs.Count == 0)
        {
            return new LogQueryConfiguration(
                [new LogQueryDirectory(ResolveOutputDirectory("logs/", effectiveBase), GlobalRollingInterval)],
                HasMultipleOutputs: false);
        }

        var entries = Outputs
            .Select(output => new LogQueryDirectory(
                ResolveOutputDirectory(output.Path, effectiveBase),
                output.RollingInterval ?? GlobalRollingInterval))
            .ToArray();

        return new LogQueryConfiguration(NormalizeDirectories(entries), HasMultipleOutputs: Outputs.Count > 1);
    }

    internal string[] ResolveCleanupDirectories(string? baseDirectory = null)
    {
        var effectiveBase = string.IsNullOrWhiteSpace(baseDirectory)
            ? ResolveEffectiveBaseDirectory()
            : Path.GetFullPath(baseDirectory);

        var outputPaths = Outputs.Count == 0
            ? ["logs/"]
            : Outputs.Select(static x => x.Path);

        return outputPaths
            .Select(path => ResolveOutputDirectory(path, effectiveBase))
            .Distinct(PathComparer)
            .ToArray();
    }

    /// <summary>
    /// 将配置中的输出路径固化为绝对路径前缀（保留尾部目录分隔符或文件名前缀）
    /// </summary>
    internal static string ResolveOutputPathPrefix(string path, string? baseDirectory = null)
    {
        var effectiveBase = string.IsNullOrWhiteSpace(baseDirectory)
            ? Environment.CurrentDirectory
            : baseDirectory;

        if (string.IsNullOrWhiteSpace(path))
        {
            var defaultDir = ResolveOutputDirectory("logs/", effectiveBase);
            return EnsureTrailingSeparator(defaultDir);
        }

        var trimmedPath = path.Trim();
        var resolvedDir = ResolveOutputDirectory(trimmedPath, effectiveBase);

        if (Path.EndsInDirectorySeparator(trimmedPath))
        {
            return EnsureTrailingSeparator(resolvedDir);
        }

        var filePrefix = Path.GetFileName(trimmedPath);
        return Path.Combine(resolvedDir, filePrefix);
    }

    internal static string ResolveOutputDirectory(string path, string? baseDirectory = null)
    {
        var effectiveBase = string.IsNullOrWhiteSpace(baseDirectory)
            ? Environment.CurrentDirectory
            : baseDirectory;

        if (string.IsNullOrWhiteSpace(path))
        {
            return TrimTrailingDirectorySeparator(Path.GetFullPath("logs", effectiveBase));
        }

        var trimmedPath = path.Trim();
        string directory;
        if (Path.EndsInDirectorySeparator(trimmedPath))
        {
            // 直接交由 Path.GetFullPath 处理，避免 TrimEnd 把 "C:/" 截成 "C:" 导致解析为盘符当前目录
            directory = Path.GetFullPath(trimmedPath, effectiveBase);
        }
        else
        {
            // 不以分隔符结尾时，末段为文件名前缀（如 "logs/workflow/wf-" -> "logs/workflow"）
            var dirPart = Path.GetDirectoryName(trimmedPath);
            directory = string.IsNullOrEmpty(dirPart)
                ? Path.GetFullPath(effectiveBase)
                : Path.GetFullPath(dirPart, effectiveBase);
        }

        return TrimTrailingDirectorySeparator(directory);
    }

    private static string EnsureTrailingSeparator(string directory)
    {
        return Path.EndsInDirectorySeparator(directory)
            ? directory
            : directory + Path.DirectorySeparatorChar;
    }

    private static string TrimTrailingDirectorySeparator(string fullPath)
    {
        var root = Path.GetPathRoot(fullPath);
        if (!string.IsNullOrEmpty(root) && string.Equals(fullPath, root, PathComparison))
        {
            return fullPath;
        }

        return Path.TrimEndingDirectorySeparator(fullPath);
    }

    private static LogQueryDirectory[] NormalizeDirectories(IReadOnlyList<LogQueryDirectory> directories)
    {
        // 先按目录合并同路径的滚动间隔（取覆盖范围更宽的间隔），再按路径长度升序去除子目录重复扫描
        var mergedByPath = new Dictionary<string, RollingInterval>(PathComparer);
        foreach (var entry in directories)
        {
            if (string.IsNullOrWhiteSpace(entry.Path))
            {
                continue;
            }

            var fullPath = TrimTrailingDirectorySeparator(Path.GetFullPath(entry.Path));
            mergedByPath[fullPath] = mergedByPath.TryGetValue(fullPath, out var existing)
                ? GetWiderRollingInterval(existing, entry.RollingInterval)
                : entry.RollingInterval;
        }

        var orderedPaths = mergedByPath.Keys
            .OrderBy(static x => x.Length)
            .ThenBy(static x => x, PathComparer)
            .ToArray();

        var normalized = new List<LogQueryDirectory>(orderedPaths.Length);
        foreach (var path in orderedPaths)
        {
            var interval = mergedByPath[path];
            var parentIndex = normalized.FindIndex(existing => IsSameOrChildPath(existing.Path, path));
            if (parentIndex >= 0)
            {
                // 子目录合并到父目录扫描时，父目录需继承更宽的滚动间隔，避免查询剪枝误跳过子目录文件
                var parent = normalized[parentIndex];
                normalized[parentIndex] = parent with
                {
                    RollingInterval = GetWiderRollingInterval(parent.RollingInterval, interval)
                };
                continue;
            }

            normalized.Add(new LogQueryDirectory(path, interval));
        }

        return [.. normalized];
    }

    private static RollingInterval GetWiderRollingInterval(RollingInterval left, RollingInterval right)
    {
        return GetIntervalSpanRank(left) >= GetIntervalSpanRank(right) ? left : right;
    }

    private static int GetIntervalSpanRank(RollingInterval interval) => interval switch
    {
        RollingInterval.Infinite => 5,
        RollingInterval.Year => 4,
        RollingInterval.Month => 3,
        RollingInterval.Day => 2,
        RollingInterval.Hour => 1,
        _ => 1
    };

    private static bool IsSameOrChildPath(string parentPath, string candidatePath)
    {
        if (string.Equals(parentPath, candidatePath, PathComparison))
        {
            return true;
        }

        var normalizedParent = EnsureTrailingSeparator(parentPath);
        var normalizedCandidate = EnsureTrailingSeparator(candidatePath);

        return normalizedCandidate.StartsWith(normalizedParent, PathComparison);
    }
}
