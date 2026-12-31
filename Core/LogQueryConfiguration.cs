using ZLogger.Providers;

namespace LyuLogExtension.Core;

internal sealed record LogQueryDirectory(string Path, RollingInterval RollingInterval);

internal sealed record LogQueryConfiguration(IReadOnlyList<LogQueryDirectory> Directories)
{
    public static LogQueryConfiguration CreateDefault() =>
        new([
            new LogQueryDirectory(
                Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "logs")),
                RollingInterval.Hour)
        ]);
}
