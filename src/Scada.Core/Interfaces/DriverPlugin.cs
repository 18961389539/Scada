using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Protocols;

namespace Scada.Core.Interfaces;

/// <summary>
/// 插件可用的日志面。故意不暴露 Microsoft.Extensions 类型，插件只依赖 Scada.Core。
/// </summary>
public interface IDriverLogger
{
    void Debug(string message);
    void Info(string message);
    void Warn(string message, Exception? exception = null);
    void Error(string message, Exception? exception = null);
}

/// <summary>
/// 驱动插件的宿主上下文。只提供凭据、日志和时间，不暴露 IServiceProvider 或配置库。
/// </summary>
public sealed class DriverHostContext
{
    public DriverHostContext(IDeviceCredentials credentials, IDriverLogger logger, TimeProvider? clock = null)
    {
        Credentials = credentials;
        Logger = logger;
        Clock = clock ?? TimeProvider.System;
    }

    public IDeviceCredentials Credentials { get; }
    public IDriverLogger Logger { get; }
    public TimeProvider Clock { get; }
}

/// <summary>
/// 查询某协议当前是否有可用的采集驱动（内置或已按策略加载的插件）。
/// 用于校验层，避免进程级静态开关让测试与宿主互相污染。
/// </summary>
public interface IProtocolDriverAvailability
{
    bool IsDriverAvailable(ProtocolType protocol);

    /// <summary>该协议有效的能力声明（插件已加载则取插件声明，否则取内置声明）。</summary>
    DriverCapabilities Capabilities(ProtocolType protocol) => DriverCapabilityCatalog.For(protocol);
}

/// <summary>
/// 外部驱动插件的入口。实现类必须有公开无参构造器，由宿主在启动时从 <c>Scada:DriverPluginRoot</c> 加载。
///
/// 插件按协议槽位提供驱动。覆盖已有内置协议必须在 <c>Scada:DriverPluginOverrideProtocols</c> 中显式声明；
/// 未在允许列表中的程序集（按 SHA-256）默认不会被加载。
/// 新增协议枚举值不属于插件能力范围——那需要同时改动前端协议表单与校验链。
/// </summary>
public interface IDeviceDriverProvider
{
    ProtocolType Protocol { get; }

    /// <summary>诊断页展示用的驱动名，例如 "Contoso IEC 61850 MMS"。</summary>
    string Name { get; }

    string Version { get; }

    /// <summary>插件唯一标识；旧实现默认使用 Name。</summary>
    string PluginId => Name;

    int SdkVersion => DriverSdkContract.CurrentSdkVersion;
    int ProtocolVersion => DriverSdkContract.CurrentProtocolVersion;
    string MinimumRuntimeVersion => DriverSdkContract.MinimumRuntimeVersion;

    /// <summary>驱动能力声明（批量读写、订阅、时间戳、质量码、重连、模拟、诊断、地址/批量上限、推荐扫描周期，以及读取上限、文本能力、即时读取、回读延迟、支持平台）。未声明时按保守默认处理。</summary>
    DriverCapabilities Capabilities => DriverCapabilities.Default;

    /// <summary>每次为设备创建驱动时调用；实现必须返回新实例，不得缓存复用。</summary>
    IDeviceDriver Create(DriverHostContext context);
}

/// <summary>
/// 第三方驱动插件 SDK v1。插件实例按设备创建，必须提供公开无参构造器；
/// 连接、读取、写入均由宿主适配器按能力声明中的超时、并发与批量上限强制执行。
/// </summary>
public interface IScadaDriverPlugin
{
    string PluginId { get; }
    string Version { get; }

    /// <summary>协议名，取值必须能解析为 <see cref="ProtocolType"/>。</summary>
    string Protocol { get; }

    DriverCapabilities Capabilities { get; }

    /// <summary>插件编译时使用的 SDK 版本；必须与宿主版本一致。</summary>
    int SdkVersion => DriverSdkContract.CurrentSdkVersion;

    /// <summary>插件实现的协议数据契约版本；必须与宿主版本一致。</summary>
    int ProtocolVersion => DriverSdkContract.CurrentProtocolVersion;

    /// <summary>插件要求的最低 SCADA 运行时版本；高于当前产品版本时拒绝加载。</summary>
    string MinimumRuntimeVersion => DriverSdkContract.MinimumRuntimeVersion;

    Task<DriverConnection> ConnectAsync(DriverConnectionOptions options, CancellationToken cancellationToken);
    Task<ReadResult> ReadAsync(IReadOnlyList<ReadRequest> requests, CancellationToken cancellationToken);
    Task<WriteResult> WriteAsync(IReadOnlyList<WriteRequest> requests, CancellationToken cancellationToken);
}
