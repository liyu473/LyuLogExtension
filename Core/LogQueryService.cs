using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using ZLogger.Providers;

namespace LyuLogExtension.Core;

internal sealed class LogQueryService(LogQueryConfiguration configuration) : ILogQueryService
{
    private static readonly Regex LogEntryRegex = new(
        @"^(?<timestamp>\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3}) \[(?<level>[A-Z]{3})\] \[(?<category>.*?):(?<lineNumber>\d+)\] (?<message>.*)$",
        RegexOptions.Compiled
    );

    private static readonly Regex LogFileNameRegex = new(
        @"(?<timestamp>\d{4}-\d{2}-\d{2}-\d{2})_\d{3,}\.log$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase
    );

    private static readonly EnumerationOptions FileEnumerationOptions = new()
    {
        IgnoreInaccessible = true,
        RecurseSubdirectories = true
    };

    public Task<LogQueryPage> QueryAsync(
        LogQueryOptions options,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(options);

        if (options.StartTime.HasValue && options.EndTime.HasValue && options.StartTime > options.EndTime)
        {
            throw new ArgumentException("StartTime cannot be greater than EndTime.", nameof(options));
        }

        if (options.PageNumber <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "PageNumber must be greater than 0.");
        }

        if (options.PageSize <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "PageSize must be greater than 0.");
        }

        return Task.Run(() => QueryCore(options, cancellationToken), cancellationToken);
    }

    private LogQueryPage QueryCore(LogQueryOptions options, CancellationToken cancellationToken)
    {
        var filterState = QueryFilterState.Create(options);
        var candidates = EnumerateCandidateFiles(options, cancellationToken);
        var pageItems = new List<LogQueryEntry>(options.PageSize);
        var skipCount = (long)(options.PageNumber - 1) * options.PageSize;
        var matchedUniqueCount = 0L;
        var hasMore = false;

        if (candidates.Count == 0)
        {
            return new LogQueryPage
            {
                Items = pageItems,
                PageNumber = options.PageNumber,
                PageSize = options.PageSize,
                HasMore = false
            };
        }

        // 仅当存在多输出配置（或默认递归扫描目录）且命中多个候选文件时才需跨文件去重
        var dedupWindow = configuration.HasMultipleOutputs && candidates.Count > 1
            ? new TimestampDedupWindow()
            : null;

        foreach (var stamped in EnumerateMergedEntries(candidates, options, filterState, cancellationToken))
        {
            if (dedupWindow is not null && !dedupWindow.TryAccept(stamped.FileId, stamped.Entry))
            {
                continue;
            }

            if (matchedUniqueCount < skipCount)
            {
                matchedUniqueCount++;
                continue;
            }

            if (pageItems.Count < options.PageSize)
            {
                pageItems.Add(stamped.Entry);
                matchedUniqueCount++;
                continue;
            }

            hasMore = true;
            break;
        }

        return new LogQueryPage
        {
            Items = pageItems,
            PageNumber = options.PageNumber,
            PageSize = options.PageSize,
            HasMore = hasMore
        };
    }

    private List<LogFileCandidate> EnumerateCandidateFiles(
        LogQueryOptions options,
        CancellationToken cancellationToken
    )
    {
        var files = new List<LogFileCandidate>();
        var seenFiles = new HashSet<string>(ZLoggerConfig.PathComparer);

        foreach (var directory in configuration.Directories)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!Directory.Exists(directory.Path))
            {
                continue;
            }

            IEnumerable<string> enumeratedFiles;
            try
            {
                enumeratedFiles = Directory.EnumerateFiles(directory.Path, "*.log", FileEnumerationOptions);
            }
            catch (IOException)
            {
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }

            using var enumerator = enumeratedFiles.GetEnumerator();
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                string filePath;
                try
                {
                    if (!enumerator.MoveNext())
                    {
                        break;
                    }

                    filePath = enumerator.Current;
                }
                catch (IOException)
                {
                    break;
                }
                catch (UnauthorizedAccessException)
                {
                    break;
                }

                if (!seenFiles.Add(filePath))
                {
                    continue;
                }

                if (!TryCreateCandidate(filePath, directory.RollingInterval, options, out var candidate))
                {
                    continue;
                }

                files.Add(candidate);
            }
        }

        return files;
    }

    private static bool TryCreateCandidate(
        string filePath,
        RollingInterval rollingInterval,
        LogQueryOptions options,
        out LogFileCandidate candidate
    )
    {
        candidate = default!;

        DateTime lastWriteTime;
        try
        {
            lastWriteTime = File.GetLastWriteTime(filePath);
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }

        var parsedStart = TryParseFileStartTime(filePath);
        DateTime estimatedStart;
        DateTime estimatedEnd;

        if (parsedStart.HasValue)
        {
            estimatedStart = parsedStart.Value;
            // 使用闭区间上界并结合文件实际最后写入时间，既避免相邻滚动周期端点相接，
            // 又兼容跨周期异步刷盘延迟、历史滚动策略变更与 Windows 打开句柄延迟更新元数据
            var intervalEnd = GetIntervalEnd(estimatedStart, rollingInterval);
            estimatedEnd = lastWriteTime > intervalEnd ? lastWriteTime : intervalEnd;

            if (options.StartTime.HasValue && estimatedEnd < options.StartTime.Value)
            {
                return false;
            }

            if (options.EndTime.HasValue && estimatedStart > options.EndTime.Value)
            {
                return false;
            }
        }
        else
        {
            // 无法从文件名解析起始时间时，仅能以最后写入时间作为上界剪枝，避免误跳过早期日志
            estimatedStart = DateTime.MinValue;
            estimatedEnd = lastWriteTime;

            if (options.StartTime.HasValue && estimatedEnd < options.StartTime.Value)
            {
                return false;
            }
        }

        candidate = new LogFileCandidate(filePath, estimatedStart, estimatedEnd);
        return true;
    }

    /// <summary>
    /// 懒加载扫描线 K 路归并：
    /// 仅当待打开文件的时间边界可能先于或并列于当前堆顶时间戳时才按需加载，
    /// 既保证跨多目录与混合滚动周期的全局时间戳严格有序，又能在分页凑齐后立即短路避免打开无关历史文件。
    /// </summary>
    private static IEnumerable<StampedLogEntry> EnumerateMergedEntries(
        List<LogFileCandidate> candidates,
        LogQueryOptions options,
        QueryFilterState filterState,
        CancellationToken cancellationToken
    )
    {
        var descending = options.SortDescending;
        var ordered = descending
            ? candidates
                .OrderByDescending(static x => x.EstimatedEnd)
                .ThenByDescending(static x => x.EstimatedStart)
                .ThenByDescending(static x => x.Path, ZLoggerConfig.PathComparer)
                .ToArray()
            : candidates
                .OrderBy(static x => x.EstimatedStart)
                .ThenBy(static x => x.EstimatedEnd)
                .ThenBy(static x => x.Path, ZLoggerConfig.PathComparer)
                .ToArray();

        var comparer = descending ? MergeKeyComparer.Descending : MergeKeyComparer.Ascending;
        var queue = new PriorityQueue<BufferedCursor, MergeKey>(Math.Min(ordered.Length, 16), comparer);
        var nextCandidateIndex = 0;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // 堆为空时按序拉取候选文件，自动跳过过滤后为空的文件直到堆非空或文件耗尽
            while (queue.Count == 0 && nextCandidateIndex < ordered.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                EnqueueCandidateIfNotEmpty(
                    ordered[nextCandidateIndex],
                    nextCandidateIndex,
                    descending,
                    options,
                    filterState,
                    cancellationToken,
                    queue);
                nextCandidateIndex++;
            }

            if (!queue.TryPeek(out _, out var topKey))
            {
                yield break;
            }

            // 推进扫描线：仅加载时间边界可能覆盖当前堆顶时间戳的候选文件
            while (nextCandidateIndex < ordered.Length &&
                   CanCandidatePrecedeOrTie(ordered[nextCandidateIndex], topKey.Timestamp, descending))
            {
                cancellationToken.ThrowIfCancellationRequested();
                EnqueueCandidateIfNotEmpty(
                    ordered[nextCandidateIndex],
                    nextCandidateIndex,
                    descending,
                    options,
                    filterState,
                    cancellationToken,
                    queue);
                nextCandidateIndex++;
                queue.TryPeek(out _, out topKey);
            }

            var cursor = queue.Dequeue();
            yield return new StampedLogEntry(cursor.FileId, cursor.Entries[cursor.EntryIndex]);

            var nextIndex = descending ? cursor.EntryIndex - 1 : cursor.EntryIndex + 1;
            if (nextIndex >= 0 && nextIndex < cursor.Entries.Count)
            {
                queue.Enqueue(
                    new BufferedCursor(cursor.FileId, cursor.Entries, nextIndex),
                    new MergeKey(cursor.Entries[nextIndex].Timestamp, cursor.FileId, nextIndex));
            }
        }
    }

    private static bool CanCandidatePrecedeOrTie(
        LogFileCandidate candidate,
        DateTime currentTopTimestamp,
        bool descending)
    {
        return descending
            ? candidate.EstimatedEnd >= currentTopTimestamp
            : candidate.EstimatedStart <= currentTopTimestamp;
    }

    private static void EnqueueCandidateIfNotEmpty(
        LogFileCandidate candidate,
        int fileId,
        bool descending,
        LogQueryOptions options,
        QueryFilterState filterState,
        CancellationToken cancellationToken,
        PriorityQueue<BufferedCursor, MergeKey> queue)
    {
        var entries = ReadEntriesToSortedListSafe(candidate.Path, options, filterState, cancellationToken);
        if (entries.Count == 0)
        {
            return;
        }

        var startIndex = descending ? entries.Count - 1 : 0;
        queue.Enqueue(
            new BufferedCursor(fileId, entries, startIndex),
            new MergeKey(entries[startIndex].Timestamp, fileId, startIndex));
    }

    private static DateTime? TryParseFileStartTime(string filePath)
    {
        var fileName = Path.GetFileName(filePath);
        var match = LogFileNameRegex.Match(fileName);

        if (
            match.Success &&
            DateTime.TryParseExact(
                match.Groups["timestamp"].Value,
                "yyyy-MM-dd-HH",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var fileStart
            )
        )
        {
            return fileStart;
        }

        return null;
    }

    private static DateTime GetIntervalEnd(DateTime fileStart, RollingInterval rollingInterval)
    {
        if (rollingInterval == RollingInterval.Infinite)
        {
            return DateTime.MaxValue;
        }

        try
        {
            var exclusiveEnd = rollingInterval switch
            {
                RollingInterval.Hour => fileStart.AddHours(1),
                RollingInterval.Day => fileStart.AddDays(1),
                RollingInterval.Month => fileStart.AddMonths(1),
                RollingInterval.Year => fileStart.AddYears(1),
                _ => fileStart.AddHours(1),
            };

            return exclusiveEnd == DateTime.MaxValue ? DateTime.MaxValue : exclusiveEnd.AddTicks(-1);
        }
        catch (ArgumentOutOfRangeException)
        {
            return DateTime.MaxValue;
        }
    }

    private static IEnumerable<LogQueryEntry> ReadEntriesAscendingSafe(
        string filePath,
        LogQueryOptions options,
        QueryFilterState filterState,
        CancellationToken cancellationToken
    )
    {
        FileStream? stream;
        try
        {
            stream = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete
            );
        }
        catch (IOException)
        {
            yield break;
        }
        catch (UnauthorizedAccessException)
        {
            yield break;
        }

        using (stream)
        using (var reader = new StreamReader(stream, detectEncodingFromByteOrderMarks: true))
        {
            ParsedLogEntry? currentEntry = null;
            StringBuilder? messageBuilder = null;

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                string? line;
                try
                {
                    line = reader.ReadLine();
                }
                catch (IOException)
                {
                    break;
                }
                catch (UnauthorizedAccessException)
                {
                    break;
                }

                if (line is null)
                {
                    break;
                }

                var parsed = TryParseEntryLine(line);
                if (parsed is not null)
                {
                    if (TryBuildMatchedEntry(currentEntry, messageBuilder, filterState, out var completed))
                    {
                        yield return completed;
                    }

                    // 头部元数据先行过滤，不匹配时直接丢弃后续异常堆栈续行，避免无用 StringBuilder 拼接
                    currentEntry = MatchesHeaderFilter(parsed, options, filterState) ? parsed : null;
                    messageBuilder = null;
                    continue;
                }

                if (currentEntry is null)
                {
                    continue;
                }

                messageBuilder ??= new StringBuilder(currentEntry.Message);
                if (messageBuilder.Length > 0)
                {
                    messageBuilder.AppendLine();
                }

                messageBuilder.Append(line);
            }

            if (TryBuildMatchedEntry(currentEntry, messageBuilder, filterState, out var lastEntry))
            {
                yield return lastEntry;
            }
        }
    }

    private static List<LogQueryEntry> ReadEntriesToSortedListSafe(
        string filePath,
        LogQueryOptions options,
        QueryFilterState filterState,
        CancellationToken cancellationToken
    )
    {
        var entries = new List<LogQueryEntry>();
        var isMonotonic = true;
        var previousTimestamp = DateTime.MinValue;

        foreach (var entry in ReadEntriesAscendingSafe(filePath, options, filterState, cancellationToken))
        {
            if (entries.Count > 0 && entry.Timestamp < previousTimestamp)
            {
                isMonotonic = false;
            }

            previousTimestamp = entry.Timestamp;
            entries.Add(entry);
        }

        // 绝大多数日志文件天然按时间戳升序，仅在极少数时钟微调或并发毫秒倒挂时才执行稳定排序，
        // 保证升序与降序归并流严格单调，防止击穿 TimestampDedupWindow
        if (!isMonotonic)
        {
            entries = [.. entries.OrderBy(static x => x.Timestamp)];
        }

        return entries;
    }

    private static bool MatchesHeaderFilter(
        ParsedLogEntry entry,
        LogQueryOptions options,
        QueryFilterState filterState
    )
    {
        if (options.StartTime.HasValue && entry.Timestamp < options.StartTime.Value)
        {
            return false;
        }

        if (options.EndTime.HasValue && entry.Timestamp > options.EndTime.Value)
        {
            return false;
        }

        if (filterState.Levels is not null && !filterState.Levels.Contains(entry.Level))
        {
            return false;
        }

        if (filterState.CategoryPrefixes is not null && !CategoryPrefixMatcher.MatchesAny(entry.Category, filterState.CategoryPrefixes))
        {
            return false;
        }

        return true;
    }

    private static bool TryBuildMatchedEntry(
        ParsedLogEntry? currentEntry,
        StringBuilder? messageBuilder,
        QueryFilterState filterState,
        out LogQueryEntry entry
    )
    {
        entry = default!;
        if (currentEntry is null)
        {
            return false;
        }

        var message = messageBuilder is null ? currentEntry.Message : messageBuilder.ToString();

        if (
            filterState.Keyword is not null &&
            !message.Contains(filterState.Keyword, filterState.KeywordComparison) &&
            !currentEntry.Category.Contains(filterState.Keyword, filterState.KeywordComparison)
        )
        {
            return false;
        }

        entry = new LogQueryEntry(
            currentEntry.Timestamp,
            currentEntry.Level,
            currentEntry.Category,
            currentEntry.LineNumber,
            message
        );
        return true;
    }

    private static ParsedLogEntry? TryParseEntryLine(string line)
    {
        var match = LogEntryRegex.Match(line);
        if (!match.Success)
        {
            return null;
        }

        if (
            !DateTime.TryParseExact(
                match.Groups["timestamp"].Value,
                "yyyy-MM-dd HH:mm:ss.fff",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var timestamp
            )
        )
        {
            return null;
        }

        if (!TryMapLogLevel(match.Groups["level"].Value, out var level))
        {
            return null;
        }

        if (!int.TryParse(match.Groups["lineNumber"].Value, out var lineNumber))
        {
            lineNumber = 0;
        }

        return new ParsedLogEntry(
            timestamp,
            level,
            match.Groups["category"].Value,
            lineNumber,
            match.Groups["message"].Value
        );
    }

    private static bool TryMapLogLevel(string levelText, out LogLevel level)
    {
        level = levelText switch
        {
            "TRC" => LogLevel.Trace,
            "DBG" => LogLevel.Debug,
            "INF" => LogLevel.Information,
            "WRN" => LogLevel.Warning,
            "ERR" => LogLevel.Error,
            "CRT" => LogLevel.Critical,
            _ => LogLevel.None,
        };

        return level != LogLevel.None;
    }

    /// <summary>
    /// 基于有序时间戳窗口的跨文件去重器：
    /// 内存恒为当前毫秒内的条目数 O(1)，同时保留同一文件内同毫秒同代码行的真实重复日志。
    /// </summary>
    private sealed class TimestampDedupWindow
    {
        private DateTime? _currentTimestamp;
        private readonly HashSet<(LogQueryEntry Entry, int Occurrence)> _emittedInTimestamp = [];
        private readonly Dictionary<(int FileId, LogQueryEntry Entry), int> _perFileCounts = [];

        public bool TryAccept(int fileId, LogQueryEntry entry)
        {
            if (!_currentTimestamp.HasValue || _currentTimestamp.Value != entry.Timestamp)
            {
                _currentTimestamp = entry.Timestamp;
                _emittedInTimestamp.Clear();
                _perFileCounts.Clear();
            }

            var fileKey = (fileId, entry);
            var occurrence = _perFileCounts.TryGetValue(fileKey, out var count) ? count + 1 : 1;
            _perFileCounts[fileKey] = occurrence;

            return _emittedInTimestamp.Add((entry, occurrence));
        }
    }

    private sealed class QueryFilterState
    {
        public HashSet<LogLevel>? Levels { get; init; }
        public string[]? CategoryPrefixes { get; init; }
        public string? Keyword { get; init; }
        public StringComparison KeywordComparison { get; init; }

        public static QueryFilterState Create(LogQueryOptions options)
        {
            var levels = options.Levels is null || options.Levels.Count == 0
                ? null
                : options.Levels.ToHashSet();

            var prefixList = new List<string>();
            if (!string.IsNullOrWhiteSpace(options.CategoryPrefix))
            {
                CategoryPrefixMatcher.AddDistinct(prefixList, [options.CategoryPrefix]);
            }

            if (options.CategoryPrefixes is not null)
            {
                CategoryPrefixMatcher.AddDistinct(prefixList, options.CategoryPrefixes);
            }

            return new QueryFilterState
            {
                Levels = levels,
                CategoryPrefixes = prefixList.Count == 0 ? null : [.. prefixList],
                Keyword = string.IsNullOrWhiteSpace(options.Keyword) ? null : options.Keyword,
                KeywordComparison = options.KeywordComparison
            };
        }
    }

    private readonly record struct StampedLogEntry(int FileId, LogQueryEntry Entry);

    private readonly record struct BufferedCursor(
        int FileId,
        List<LogQueryEntry> Entries,
        int EntryIndex);

    private readonly record struct MergeKey(DateTime Timestamp, int FileId, int EntryIndex);

    private sealed class MergeKeyComparer(bool descending) : IComparer<MergeKey>
    {
        public static readonly MergeKeyComparer Ascending = new(false);
        public static readonly MergeKeyComparer Descending = new(true);

        public int Compare(MergeKey x, MergeKey y)
        {
            var cmp = x.Timestamp.CompareTo(y.Timestamp);
            if (cmp == 0)
            {
                cmp = x.FileId.CompareTo(y.FileId);
            }

            if (cmp == 0)
            {
                cmp = x.EntryIndex.CompareTo(y.EntryIndex);
            }

            return descending ? -cmp : cmp;
        }
    }

    private sealed record ParsedLogEntry(
        DateTime Timestamp,
        LogLevel Level,
        string Category,
        int LineNumber,
        string Message
    );

    private sealed record LogFileCandidate(string Path, DateTime EstimatedStart, DateTime EstimatedEnd);
}
