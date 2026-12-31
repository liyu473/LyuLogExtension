using LyuLogExtension.Extensions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace LyuLogExtension.Builder;

/// <summary>
/// ZLoggerBuilder 配置文件加载扩展
/// </summary>
public static partial class ZLoggerBuilderConfigExtensions
{
    /// <summary>
    /// 添加额外的日志配置（脱离控制台独立生效，仅继承全局过滤规则）
    /// </summary>
    public static ZLoggerBuilder WithAdditionalConfiguration(this ZLoggerBuilder builder, Action<ILoggingBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);

        var original = builder.Config.AdditionalConfiguration;
        builder.Config.AdditionalConfiguration = b =>
        {
            original?.Invoke(b);
            configure(b);
        };
        return builder;
    }

    /// <summary>
    /// 从 IConfiguration 加载配置（仅合并配置节中实际存在的配置项，不覆写未配置的全局选项）
    /// </summary>
    public static ZLoggerBuilder FromConfiguration(this ZLoggerBuilder builder, IConfiguration configuration, string sectionName = "ZLogger")
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configuration);

        builder.Config.ApplyFromConfiguration(configuration, sectionName);
        return builder;
    }
}
