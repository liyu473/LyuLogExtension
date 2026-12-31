using ZLogger.Providers;

namespace LyuLogExtension.Core;

internal sealed record LogQueryDirectory(string Path, RollingInterval RollingInterval);

internal sealed record LogQueryConfiguration(
    IReadOnlyList<LogQueryDirectory> Directories,
    bool HasMultipleOutputs = true)
{
    public static LogQueryConfiguration CreateDefault(string? baseDirectory = null) =>
        new(
            [
                new LogQueryDirectory(
                    ZLoggerConfig.ResolveOutputDirectory("logs/", baseDirectory),
                    RollingInterval.Hour)
            ],
            HasMultipleOutputs: true);
}
