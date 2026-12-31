namespace LyuLogExtension.Builder;

/// <summary>
/// ZLoggerBuilder 日志清理配置扩展
/// </summary>
public static partial class ZLoggerBuilderConfigExtensions
{
    private static readonly TimeSpan MaxCleanupInterval = TimeSpan.FromMilliseconds(int.MaxValue);

    /// <summary>
    /// 设置日志文件保留天数
    /// </summary>
    /// <param name="builder">构建器</param>
    /// <param name="days">保留天数（0 表示不清理，必须大于等于 0）</param>
    public static ZLoggerBuilder WithRetentionDays(this ZLoggerBuilder builder, int days)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentOutOfRangeException.ThrowIfNegative(days);

        builder.Config.RetentionDays = days;
        return builder;
    }

    /// <summary>
    /// 禁用后台定时清理（仅启动时异步清理一次）
    /// </summary>
    public static ZLoggerBuilder DisableBackgroundCleanup(this ZLoggerBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Config.EnableBackgroundCleanup = false;
        return builder;
    }

    /// <summary>
    /// 设置后台清理间隔
    /// </summary>
    /// <param name="builder">构建器</param>
    /// <param name="interval">清理间隔（必须大于 0 且不超过 int.MaxValue 毫秒）</param>
    public static ZLoggerBuilder WithCleanupInterval(this ZLoggerBuilder builder, TimeSpan interval)
    {
        ArgumentNullException.ThrowIfNull(builder);

        if (interval <= TimeSpan.Zero || interval > MaxCleanupInterval)
        {
            throw new ArgumentOutOfRangeException(
                nameof(interval),
                interval,
                $"清理间隔必须大于 0 且不超过 {MaxCleanupInterval.TotalDays:F2} 天。");
        }

        builder.Config.CleanupInterval = interval;
        return builder;
    }
}
