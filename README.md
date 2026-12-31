# LyuLogExtension

[![NuGet](https://img.shields.io/nuget/v/LyuLogExtension.svg)](https://www.nuget.org/packages/LyuLogExtension/)

基于 ZLogger 的日志扩展库。


## 安装

```bash
dotnet add package LyuLogExtension
```

## 使用方式

### 方式一：依赖注入（ASP.NET Core / Host）

```csharp
using LyuLogExtension.Builder;
using LyuLogExtension.Extensions;
using Microsoft.Extensions.Logging;
using ZLogger.Providers;

services.AddZLogger(builder => builder
    // 按日志等级分目录
    .AddFileOutput("logs/trace/", minLevel: LogLevel.Trace, maxLevel: LogLevel.Debug)  // Trace + Debug
    .AddFileOutput("logs/info/", LogLevel.Information)                                 // Info 及以上
    .AddFileOutput("logs/error/", LogLevel.Error)                                      // Error 及以上
    .AddFileOutput("logs/debug/", LogLevel.Debug, null, RollingInterval.Hour, 2048)    // 独立滚动配置

    // 按功能/业务模块分文件
    .AddFeatureOutput("workflow", "LyuMotionFlow", LogLevel.Trace)
    .AddFeatureOutput("operator", ["MyApp.UI", "OperatorAction"], LogLevel.Information, exclusive: true)

    // 日志拦截器（写盘同时推送界面 / 报警联动等）
    // .AddInterceptor<UiLogInterceptor>()

    // 控制台输出
    .WithConsole()              // 带时间戳
    // .WithConsoleDetails()    // 带时间戳和类名

    // 过滤器
    .FilterMicrosoft()          // 过滤 Microsoft 命名空间 (Warning+)
                                // .FilterMicrosoft(LogLevel.Information)
    .FilterSystem()             // 过滤 System 命名空间 (Warning+)
    .WithFilter("MyApp.Verbose", LogLevel.Warning)  // 自定义过滤

    // 滚动配置（全局默认）
    .WithRollingInterval(RollingInterval.Day)  // 按天滚动
    .WithRollingSizeKB(4096)                   // 单文件最大 4MB
);
```

### 方式二：静态方式（控制台应用 / 无 DI 场景）

```csharp
using LyuLogExtension;
using LyuLogExtension.Builder;
using Microsoft.Extensions.Logging;

// 配置
ZLogFactory.Configure(builder => builder
    .AddFileOutput("logs/trace/", LogLevel.Trace, LogLevel.Debug)
    .AddFileOutput("logs/info/", LogLevel.Information)
    .AddFeatureOutput("operator", "OperatorAction", LogLevel.Information, exclusive: true)
    .WithConsole()
    .FilterMicrosoft()
);

// 获取 Logger
var logger = ZLogFactory.Get<Program>();
logger.ZLogInformation($"应用启动");

// 获取命名分类 Logger（写入 logs/operator/）
var operatorLogger = ZLogFactory.Get("OperatorAction");
operatorLogger.ZLogInformation($"员工点击开始生产按钮");
```

### 方式三：从配置文件加载

```csharp
services.AddZLogger(configuration, "ZLogger");

// 配置文件 + 链式覆盖
services.AddZLogger(configuration, builder => builder
    .WithConsole()
    .FilterMicrosoft(),
    "ZLogger"
);
```

**appsettings.json 示例：**

```json
{
  "ZLogger": {
    "GlobalRollingInterval": "Day",
    "GlobalRollingSizeKB": 4096,
    "Outputs": [
      {
        "Path": "logs/trace/",
        "MinLevel": "Trace",
        "MaxLevel": "Debug"
      },
      {
        "Path": "logs/info/",
        "MinLevel": "Information",
        "ExcludeCategories": ["LyuMotionFlow.Heartbeat"]
      },
      {
        "Path": "logs/error/",
        "MinLevel": "Error"
      },
      {
        "Path": "logs/workflow/",
        "MinLevel": "Trace",
        "IncludeCategories": ["LyuMotionFlow"],
        "UseGlobalFilters": true
      },
      {
        "Path": "logs/operator/",
        "MinLevel": "Information",
        "IncludeCategories": ["MyApp.UI", "OperatorAction"],
        "Exclusive": true
      }
    ],
    "LogLevel": {
      "Microsoft": "Warning",
      "System": "Warning"
    }
  }
}
```

## 文件输出配置

### 按等级分目录（快捷方法）

```csharp
.AddTraceOutput()           // logs/trace/ (Trace + Debug)
.AddTraceOutput("custom/")  // 自定义路径

.AddInfoOutput()            // logs/ (Info+)
.AddInfoOutput("custom/")   // 自定义路径

.AddErrorOutput()           // logs/error/ (Error+)
.AddErrorOutput("custom/")  // 自定义路径
```

### 按功能/模块分文件

可直接复用标准 `ILogger<T>`（按命名空间/类型名路由）或命名分类 `ILoggerFactory.CreateLogger("OperatorAction")` / `ZLogFactory.Get("OperatorAction")`，无需新增自定义日志接口：

```csharp
services.AddZLogger(builder => builder
    // 通用主日志（按等级分目录）
    .AddInfoOutput("logs/info/")
        .ExcludeCategory("LyuMotionFlow") // 仅从 info 排除，LyuMotionFlow 的 Error 仍会进入 logs/error/
    .AddErrorOutput("logs/error/")

    // 工作流独立日志：输出到 logs/workflow/，只接收 LyuMotionFlow.* 分类
    .AddFeatureOutput("workflow", "LyuMotionFlow", LogLevel.Trace)
        .ExcludeCategory("LyuMotionFlow.Heartbeat") // 可在白名单内继续排除子分类

    // 员工操作界面独立日志：输出到 logs/operator/，支持多个前缀，exclusive: true 自动从所有通用文件输出中排除
    .AddFeatureOutput("operator", ["MyApp.UI", "OperatorAction"], LogLevel.Information, exclusive: true)

    // 也可以配合 AddFileOutput 自定义滚动策略或同目录文件前缀（如 logs/alarm-）
    .AddFileOutput("logs/alarm-", LogLevel.Warning, LogLevel.Critical, RollingInterval.Day, 4096)
        .OnlyCategory("MyApp.Alarm")
        .Exclusive()
);
```

- **白名单与级别上限协同**：`OnlyCategory` / `OnlyCategories` 与 `MinLevel` / `MaxLevel`、全局/独立 `LogLevel` 过滤统一在单条谓词内校验，不会互相覆盖或破坏 `MaxLevel`。
- **独占分流（`exclusive: true` / `.Exclusive()`）**：自动将该输出的分类白名单从其他未配置白名单的通用文件输出中排除（与声明顺序无关，且不影响控制台调试输出）。注意：`.Exclusive()` 需配合白名单前缀（`OnlyCategory` / `OnlyCategories` / `IncludeCategories`）才会生效。
- **细粒度控制**：如果希望某功能日志不进 `logs/info/`，但异常仍汇总进 `logs/error/`，保持 `exclusive: false` 并在 `AddInfoOutput()` 后链式调用 `.ExcludeCategory(...)` 即可。
- **前缀匹配边界**：分类前缀采用忽略大小写的前缀匹配（`StartsWith`）。若存在相似前缀的兄弟命名空间（如 `MyApp.Order` 与 `MyApp.OrderHistory`），建议以点号结尾（如 `"MyApp.Order."`）避免误匹配。

## 滚动配置

```csharp
// 全局默认配置（对所有未单独配置的输出生效）
.WithRollingInterval(RollingInterval.Day)   // Hour / Day / Month / Year
.WithRollingSizeKB(4096)                    // 单文件最大大小 KB

// 单个输出独立配置（覆盖全局）
.AddFileOutput("logs/error/", LogLevel.Error, null, RollingInterval.Hour, 2048)
```

**默认值：**
- 滚动间隔：`Hour`（每小时）
- 单文件大小：`2048` KB（2MB）

## 控制台配置

```csharp
.WithConsole()          // 时间戳格式：2025-01-01 12:00:00.000 [INF] 消息
.WithConsoleDetails()   // 详细格式：2025-01-01 12:00:00.000 [INF] [MyApp.Service] 消息
```

## 过滤器配置

### 全局过滤器

对所有输出（文件和控制台）生效。

```csharp
// 快捷方法
.FilterMicrosoft()                          // Microsoft 命名空间 Warning+
.FilterMicrosoft(LogLevel.Error)            // Microsoft 命名空间 Error+
.FilterSystem()                             // System 命名空间 Warning+
.FilterSystem(LogLevel.Error)               // System 命名空间 Error+

// 自定义过滤
.WithFilter("MyApp.Verbose", LogLevel.Warning)
.WithFilter("System.Net.Http", LogLevel.Error)

// 批量过滤
.WithFilters(new Dictionary<string, LogLevel>
{
    ["Microsoft"] = LogLevel.Warning,
    ["System"] = LogLevel.Warning,
    ["MyApp.Debug"] = LogLevel.Information
})
```

### 输出独立过滤器

每个输出（文件/控制台）可以有独立的过滤器。

**文件输出独立过滤器：**

```csharp
services.AddZLogger(builder => builder
    .FilterMicrosoft()  // 全局过滤器
    .FilterSystem()
    
    // Info 输出 - 使用全局过滤器（默认）
    .AddInfoOutput("logs/info/")
    
    // Trace 输出 - 不使用全局过滤器，只用独立过滤器
    .AddFileOutput("logs/trace/", LogLevel.Trace, LogLevel.Debug)
        .WithoutGlobalFilters()//移除全局过滤器配置
        .WithOutputFilter("System.Net.Http", LogLevel.Debug)
    
    // Error 输出 - 使用全局 + 额外独立过滤器
    .AddErrorOutput("logs/error/")
        .WithOutputFilter("MyApp.Verbose", LogLevel.Error)
);
```

**控制台独立过滤器：**

```csharp
services.AddZLogger(builder => builder
    .FilterMicrosoft()  // 全局过滤器
    .AddInfoOutput()
    
    // 控制台使用独立过滤器
    .WithConsole()
        .WithConsoleFilter("Microsoft", LogLevel.Error)
        .WithConsoleWithoutGlobalFilters()
);
```

**过滤器优先级：** 独立过滤器 > 全局过滤器

## 日志记录

```csharp
// 注入方式
public class MyService(ILogger<MyService> logger)
{
    public void DoWork()
    {
        logger.ZLogTrace($"跟踪信息");
        logger.ZLogDebug($"调试信息: {value}");
        logger.ZLogInformation($"普通信息");
        logger.ZLogWarning($"警告信息");
        logger.ZLogError($"错误信息");
        logger.ZLogCritical($"严重错误");
        
        // 带异常
        try { ... }
        catch (Exception ex)
        {
            logger.ZLogError(ex, $"操作失败: {operation}");
        }
    }
}

// 静态方式
var logger = ZLogFactory.Get<Program>();
logger.ZLogInformation($"消息");
```

> ⚠️ **注意**：必须使用 `$""` 字符串插值语法，否则会编译报错。

## 日志输出格式

**控制台：**
```
2025-01-01 12:00:00.000 [INF] 应用启动成功
2025-01-01 12:00:00.001 [WRN] 配置缺失
```

**文件：**
```
2025-01-01 12:00:00.000 [INF] [MyApp.Services.UserService:42] 用户登录成功
2025-01-01 12:00:00.001 [ERR] [MyApp.Controllers.ApiController:78] 数据库连接失败
异常: System.InvalidOperationException: Connection timeout
 ---> System.TimeoutException: Socket timed out
   at MyApp.DbClient.Open() in DbClient.cs:line 30
   --- End of inner exception stack trace ---
   at MyApp.Controllers.ApiController.GetData() in ApiController.cs:line 78
```

## 日志查询

通过依赖注入获取 `ILogQueryService`，可跨多个输出子目录统一检索、自动去重并分页，支持按时间范围、日志级别、分类前缀与关键字筛选：

```csharp
public class LogViewerService(ILogQueryService logQueryService)
{
    public async Task<LogQueryPage> QueryWorkflowLogsAsync(CancellationToken ct)
    {
        return await logQueryService.QueryAsync(new LogQueryOptions
        {
            StartTime = DateTime.Today,
            EndTime = DateTime.Now,
            Levels = [LogLevel.Information, LogLevel.Warning, LogLevel.Error],
            CategoryPrefix = "LyuMotionFlow.Flow.Loading",     // 按单个分类/功能前缀筛选（忽略大小写）
            // CategoryPrefixes = ["MyApp.UI", "OperatorAction"], // 或同时筛选多个分类前缀
            Keyword = "超时",                                   // 匹配 Message 与 Category（默认忽略大小写）
            // KeywordComparison = StringComparison.Ordinal,    // 可按需切换为区分大小写
            SortDescending = true,
            PageNumber = 1,
            PageSize = 50
        }, ct);
    }
}
```

## 日志清理

自动清理过期日志文件，防止磁盘空间耗尽。

```csharp
services.AddZLogger(builder => builder
    .WithRetentionDays(7)                           // 保留 7 天（默认值）
    .WithCleanupInterval(TimeSpan.FromHours(1))     // 每小时检查一次（默认值）
    // .DisableBackgroundCleanup()                  // 可选：禁用后台清理，仅启动时清理
    .AddInfoOutput()
);

// 关闭自动清理
services.AddZLogger(builder => builder
    .WithRetentionDays(0)  // 0 表示不清理
    .AddInfoOutput()
);
```

**默认行为：**
- 启动时在后台立即异步清理一次过期日志（不阻塞启动/UI 线程）
- 后台每小时检查一次
- 保留最近 7 天的日志
- 按文件最后修改时间（UTC）判断是否过期

## 日志拦截器（界面实时日志 / 报警联动 / 输出抑制）

支持在日志落盘和控制台输出的同时，联动界面日志列表（WPF / WinForms）、报警推送、指标统计或按条件抑制下游输出。

核心类型位于 `LyuLogExtension` 命名空间：
- `ILogInterceptor`：拦截器契约，默认提供 `MinLevel`、`MaxLevel`、`CategoryPrefix` 与 `ShouldIntercept(category, logLevel)`，最小实现仅需编写 `OnLog(LogInterceptContext context)`。
- `LogInterceptContext`：单条日志上下文，包含 `Timestamp`、`LogLevel`、`Category`、`EventId`、`Message`、`Exception`、`Scopes` 以及下游控制位 `SuppressOutput`。未命中任何拦截器时不会创建上下文或格式化消息；命中时同步固化 `Message` 与 `Scopes` 快照，可安全异步投递至 UI 线程或 `Channel<LogInterceptContext>`。

### 1. 极简 Lambda 写法（同时落盘并推送到界面）

```csharp
using System.Collections.ObjectModel;
using LyuLogExtension;
using LyuLogExtension.Builder;
using Microsoft.Extensions.Logging;

var uiLogs = new ObservableCollection<string>();

ZLogFactory.Configure(builder => builder
    .AddInfoOutput("logs/info/")
    // 仅拦截 Information 及以上日志，避免 Trace/Debug 高频刷爆界面
    .AddInterceptor(ctx =>
    {
        var line = $"{ctx.Timestamp:HH:mm:ss.fff} [{ctx.LogLevel}] {ctx.Message}";
        // WPF 示例：通过 BeginInvoke 异步切回 UI 线程，切勿使用同步 Invoke 阻塞日志调用线程
        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            uiLogs.Add(line);
            if (uiLogs.Count > 500) uiLogs.RemoveAt(0);
        });
    }, minLevel: LogLevel.Information)
);
```

### 2. DI 注入自定义 `ILogInterceptor`（推荐用于上位机 / MVVM）

拦截器支持构造函数注入界面服务、事件总线、ViewModel 等依赖。`AddZLogger(...)` 会在容器构建完成后延迟解析 DI 拦截器，不会在注册阶段提前触发构造，也兼容拦截器或其依赖间接持有 `ILogger<T>` 的场景。

```csharp
using LyuLogExtension;
using LyuLogExtension.Builder;
using LyuLogExtension.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

public sealed class UiLogInterceptor(IUiLogService uiLogService) : ILogInterceptor
{
    public LogLevel MinLevel => LogLevel.Information;
    public string? CategoryPrefix => "MyApp";

    public void OnLog(LogInterceptContext context)
    {
        // 推荐在 OnLog 中投递到 Channel / 队列或异步 Dispatcher，避免同步阻塞
        uiLogService.TryPost(context.Timestamp, context.LogLevel, context.Category, context.Message, context.Exception);
    }
}

// 方式 A：在 AddZLogger 链式配置中注册
services.AddSingleton<IUiLogService, UiLogService>();
services.AddZLogger(builder => builder
    .AddInfoOutput()
    .AddInterceptor<UiLogInterceptor>()
);

// 方式 B：通过 IServiceCollection 独立注册（在 AddZLogger 之前或之后调用均可）
services.AddLogInterceptor<UiLogInterceptor>();
services.AddZLogger(configuration, "ZLogger");
```

### 3. 按日志级别、类别前缀或自定义条件过滤

未命中任何拦截器时，不会调用消息格式化器，也不影响 ZLogger 原生的零分配插值与行号捕获。

```csharp
services.AddZLogger(builder => builder
    .AddInfoOutput()
    // 按级别范围 + 类别前缀过滤（CategoryPrefix 忽略大小写）
    .AddInterceptor(
        ctx => alarmService.Notify(ctx.Message, ctx.Exception),
        minLevel: LogLevel.Warning,
        maxLevel: LogLevel.Critical,
        categoryPrefix: "MyApp.Devices")
    // 自定义过滤谓词
    .AddInterceptor(
        ctx => metricCounter.Add(ctx.Category),
        (category, level) => level >= LogLevel.Error && !category.StartsWith("Microsoft"))
);
```

### 4. 抑制下游输出（仅拦截处理，不落盘不打控制台）

任意拦截器将 `context.SuppressOutput = true` 后，该条日志将跳过后续文件与控制台写入（同批次后续拦截器仍可读取 `context.SuppressOutput` 状态）。

```csharp
builder.AddInterceptor(ctx =>
{
    if (ctx.Category == "MyApp.Heartbeat" && ctx.LogLevel == LogLevel.Information)
    {
        statusBar.UpdateHeartbeat(ctx.Timestamp);
        ctx.SuppressOutput = true; // 仅刷新状态栏，不写入磁盘日志文件
    }
});
```

### 注意事项

- **不要在拦截器内同步阻塞**：`OnLog` 在调用 `logger.ZLog*` 的线程同步执行，切勿在回调里调用 `Dispatcher.Invoke`（同步阻塞）或长耗时 I/O，推荐使用 `Dispatcher.BeginInvoke`、`SynchronizationContext.Post` 或 `System.Threading.Channels.Channel<T>` 异步转发到 UI。
- **异常隔离与防重入**：单个拦截器抛出异常（以及 DI 拦截器延迟解析失败）会被安全隔离，不会影响其他拦截器、磁盘落盘或业务线程；拦截器内部若再次调用 `ILogger`，内置 `AsyncLocal` 重入守卫会自动跳过拦截器，防止递归死循环（仍正常落盘）。**注意**：若在 `OnLog` 内首次懒启动常驻后台消费循环（如 `Task.Run(...)`），该任务会继承重入守卫状态导致其内部日志长期绕过拦截器；请在应用启动阶段提前启动消费循环，或在 `OnLog` 中启动后台任务时使用 `ExecutionContext.SuppressFlow()`。
- **前缀匹配边界**：`CategoryPrefix` 采用忽略大小写的前缀匹配（`StartsWith`），若需避免匹配兄弟命名空间（如 `MyApp.Order` 误匹配 `MyApp.OrderHistory`），建议使用带点号的前缀（如 `"MyApp.Order."`）。
- **资源释放**：直接传入 `builder.AddInterceptor(instance)` 且实现 `IDisposable` 的拦截器会随 `ILoggerFactory.Dispose()` 自动释放；通过 `services.AddLogInterceptor<T>()` 或工厂委托 `services.AddLogInterceptor(sp => ...)` 注册且实现 `IDisposable` 的拦截器由 DI 容器负责释放，不会重复释放；通过 `services.AddLogInterceptor(instance)` 直接传入的外部实例不由 Microsoft DI 容器释放，需由调用方自行管理其生命周期。
- **静态 `ZLogFactory` 模式**：`ZLogFactory.Configure(...)` 支持 Lambda、拦截器实例以及具备无参构造函数的 `AddInterceptor<T>()`；带依赖注入构造参数的拦截器请通过 `services.AddZLogger(...)` 或 `services.AddLogInterceptor<T>()` 注册。

## 默认配置

| 配置项 | 默认值 |
|--------|--------|
| 输出路径 | `logs/` |
| 日志级别 | `Trace` 及以上（全部） |
| 滚动间隔 | 每小时 |
| 单文件大小 | 2MB |
| 控制台 | 关闭 |
| 过滤器 | 无 |
| 日志保留天数 | 7 天 |
| 后台清理间隔 | 1 小时 |

## 链式方法一览

| 方法 | 说明 |
|------|------|
| `AddFileOutput(path, min, max?)` | 添加文件输出 |
| `AddFileOutput(path, min, max, interval, size)` | 添加文件输出（带滚动配置） |
| `AddTraceOutput(path?)` | 快捷：Trace + Debug |
| `AddInfoOutput(path?)` | 快捷：Info 及以上 |
| `AddErrorOutput(path?)` | 快捷：Error 及以上 |
| `AddFeatureOutput(featureName, categoryPrefix(es), min?, max?, path?, exclusive?)` | 按功能/模块添加独立文件输出（白名单 + 可选独占分流） |
| `WithRollingInterval(interval)` | 全局滚动间隔 |
| `WithRollingSizeKB(size)` | 全局单文件大小 |
| `WithConsole()` | 启用控制台（时间戳） |
| `WithConsoleDetails()` | 启用控制台（时间戳+类名） |
| `WithFilter(category, level)` | 添加全局过滤器 |
| `WithFilters(dict)` | 批量添加全局过滤器 |
| `FilterMicrosoft(level?)` | 过滤 Microsoft 命名空间 |
| `FilterSystem(level?)` | 过滤 System 命名空间 |
| `WithOutputFilter(category, level)` | 为最后文件输出添加独立过滤器 |
| `WithOutputFilters(dict)` | 为最后文件输出批量添加独立过滤器 |
| `WithoutGlobalFilters()` | 最后文件输出不使用全局过滤器 |
| `OnlyCategory(prefix)` / `OnlyCategories(prefixes)` | 为最后文件输出添加分类白名单前缀 |
| `ExcludeCategory(prefix)` / `ExcludeCategories(prefixes)` | 为最后文件输出添加分类排除前缀 |
| `Exclusive(enabled?)` | 将最后文件输出设为独占分流（从其他通用文件输出中排除其白名单分类） |
| `WithConsoleFilter(category, level)` | 为控制台添加独立过滤器 |
| `WithConsoleFilters(dict)` | 为控制台批量添加独立过滤器 |
| `WithConsoleWithoutGlobalFilters()` | 控制台不使用全局过滤器 |
| `WithConsoleOnlyCategory(prefix)` / `WithConsoleOnlyCategories(prefixes)` | 为控制台添加分类白名单前缀 |
| `WithConsoleExcludeCategory(prefix)` / `WithConsoleExcludeCategories(prefixes)` | 为控制台添加分类排除前缀 |
| `WithRetentionDays(days)` | 设置日志保留天数（0 禁用清理） |
| `WithCleanupInterval(interval)` | 设置后台清理间隔 |
| `DisableBackgroundCleanup()` | 禁用后台清理（仅启动时清理） |
| `FromConfiguration(config, section?)` | 从配置文件加载 |
| `WithAdditionalConfiguration(action)` | 额外 ILoggingBuilder 配置（脱离控制台独立生效） |
| `AddInterceptor(interceptor)` | 添加自定义 `ILogInterceptor` 实例 |
| `AddInterceptor(onLog, min?, max?, prefix?)` | 添加委托拦截器（支持级别范围与类别前缀过滤） |
| `AddInterceptor(onLog, filter)` | 添加带自定义过滤谓词的委托拦截器 |
| `AddInterceptor<TInterceptor>()` | 按类型注册拦截器（DI 模式延迟解析） |

## 致谢

本项目基于 [ZLogger](https://github.com/Cysharp/ZLogger) 构建。

## License

MIT
