using LyuLogExtension.Core;
using Microsoft.Extensions.Logging;

namespace LyuLogExtension.Builder;

/// <summary>
/// ZLogger 配置构建器
/// </summary>
public class ZLoggerBuilder
{
    internal ZLoggerConfig Config { get; } = new();

    /// <summary>
    /// 构建 LoggerFactory
    /// </summary>
    public ILoggerFactory Build()
    {
        return ZLogFactory.CreateFactoryWithConfig(Config, enableCleanup: true, deferDiResolution: false);
    }

    /// <summary>
    /// 构建供 DI 容器托管的 LoggerFactory，支持从容器延迟解析拦截器
    /// </summary>
    internal CompositeLoggerFactory BuildForDi()
    {
        return ZLogFactory.CreateFactoryWithConfig(Config, enableCleanup: true, deferDiResolution: true);
    }
}
