namespace LyuLogExtension.Core;

/// <summary>
/// 日志文件清理服务
/// </summary>
internal sealed class LogCleanupService : IDisposable
{
    private const int MaxSafeRetentionDays = 36500;
    private static readonly TimeSpan MaxTimerInterval = TimeSpan.FromMilliseconds(int.MaxValue);

    private readonly int _retentionDays;
    private readonly string[] _directories;
    private readonly Timer? _timer;
    private int _isCleaning;
    private int _disposed;

    public LogCleanupService(ZLoggerConfig config, string[] directories)
    {
        _retentionDays = config.RetentionDays;
        _directories = directories;

        if (_retentionDays <= 0 || _directories.Length == 0)
            return;

        // 首次清理通过 Timer 异步触发（dueTime = Zero），避免在工厂构造阶段同步扫描磁盘阻塞启动/UI 线程
        var period = config.EnableBackgroundCleanup
            ? ClampInterval(config.CleanupInterval)
            : Timeout.InfiniteTimeSpan;

        _timer = new Timer(
            static state => ((LogCleanupService)state!).CleanupOldLogs(),
            this,
            TimeSpan.Zero,
            period);
    }

    /// <summary>
    /// 清理过期日志文件
    /// </summary>
    public void CleanupOldLogs()
    {
        if (Volatile.Read(ref _disposed) == 1 || _retentionDays <= 0)
            return;

        // 防重入：单次清理耗时超过清理周期时不并发叠加扫描
        if (Interlocked.Exchange(ref _isCleaning, 1) == 1)
            return;

        try
        {
            var effectiveDays = Math.Min(_retentionDays, MaxSafeRetentionDays);
            var cutoffUtc = DateTime.UtcNow.AddDays(-effectiveDays);

            foreach (var directory in _directories)
            {
                if (Volatile.Read(ref _disposed) == 1)
                    break;

                CleanupDirectory(directory, cutoffUtc);
            }
        }
        finally
        {
            Volatile.Write(ref _isCleaning, 0);
        }
    }

    private void CleanupDirectory(string directory, DateTime cutoffUtc)
    {
        try
        {
            if (!Directory.Exists(directory))
                return;

            foreach (var file in Directory.EnumerateFiles(directory, "*.log", SearchOption.TopDirectoryOnly))
            {
                if (Volatile.Read(ref _disposed) == 1)
                    break;

                try
                {
                    if (File.GetLastWriteTimeUtc(file) < cutoffUtc)
                    {
                        File.Delete(file);
                    }
                }
                catch
                {
                    // 忽略单个文件被占用或并发删除引发的失败
                }
            }
        }
        catch
        {
            // 忽略目录无权限或并发移除导致的访问失败
        }
    }

    private static TimeSpan ClampInterval(TimeSpan interval)
    {
        if (interval <= TimeSpan.Zero)
            return TimeSpan.FromHours(1);

        return interval > MaxTimerInterval ? MaxTimerInterval : interval;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return;

        _timer?.Dispose();
    }
}
