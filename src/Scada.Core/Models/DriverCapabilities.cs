using Scada.Core.Enums;

namespace Scada.Core.Models;

/// <summary>
/// 驱动声明的能力与限制：批量读写、订阅、时间戳、质量码、重连、模拟、诊断、
/// 地址/批量规模上限、推荐扫描周期，以及读取上限、文本能力、即时读取、回读延迟和支持平台。
/// 内置驱动在 <see cref="Scada.Core.Protocols.DriverCapabilityCatalog"/> 声明，
/// 外部插件在 <see cref="Scada.Core.Interfaces.IDeviceDriverProvider.Capabilities"/> 声明。
/// 前端按同一份声明动态显示配置项，配置校验也以此为唯一依据。
/// </summary>
public sealed record DriverCapabilities
{
    /// <summary>桌面端两大采集宿主平台。</summary>
    public static IReadOnlyList<string> DesktopPlatforms { get; } = ["windows", "linux"];
    public static IReadOnlyList<TagDataType> DefaultDataTypes { get; } =
    [
        TagDataType.Bool, TagDataType.Int16, TagDataType.UInt16,
        TagDataType.Int32, TagDataType.UInt32, TagDataType.Float, TagDataType.Double
    ];
    public static IReadOnlyList<ByteOrder> DefaultByteOrders { get; } =
    [
        ByteOrder.ABCD, ByteOrder.BADC, ByteOrder.CDAB, ByteOrder.DCBA
    ];

    /// <summary>
    /// 未声明时的保守默认：只允许常见读块长度，不开放文本/即时读取，回读只做一次。
    /// </summary>
    public static DriverCapabilities Default { get; } = new();

    /// <summary>单次读块最大寄存器数（Modbus 等寄存器寻址协议）；0 表示该协议不按寄存器分块。</summary>
    public int MaxReadRegisters { get; init; } = 125;

    /// <summary>单次读块最大位点数（线圈/离散输入）；0 表示不适用。</summary>
    public int MaxReadBits { get; init; } = 2000;

    /// <summary>单次读块最大字节数（S7 等字节寻址协议）；0 表示不适用。</summary>
    public int MaxReadBytes { get; init; } = 200;

    /// <summary>单次读取计划最大读块数；0 表示不限制。</summary>
    public int MaxReadBlocks { get; init; }

    /// <summary>
    /// 是否支持按地址块批量读取（一次事务读取连续/近邻寄存器、位或字节）。
    /// 只有真正消费 <see cref="ReadPlan.Blocks"/> 的驱动才能声明为 true；未声明的协议保持逐点读取逻辑，
    /// 读取计划也不会做跨地址空洞的合并优化，避免把“驱动不认读块”的协议误合并成一次读不到全部测点。
    /// </summary>
    public bool SupportsBatchRead { get; init; }

    /// <summary>
    /// 是否支持一次事务批量写入多个测点。当前驱动写入接口按单测点下发，内置协议统一声明为 false；
    /// 插件声明 true 前必须确保命令链路真正按批下发。
    /// </summary>
    public bool SupportsBatchWrite { get; init; }

    /// <summary>是否支持订阅/主动上报（设备或数据源主动推送，而非纯轮询）。</summary>
    public bool SupportsSubscription { get; init; }

    /// <summary>是否解析并透传设备源时间戳（<c>TagValue.SourceTs</c>）。</summary>
    public bool SupportsTimestamp { get; init; }

    /// <summary>是否解析设备质量码/状态字（可区分 Good/Uncertain/Bad，而非仅按通信成败判定）。</summary>
    public bool SupportsQualityCode { get; init; }

    /// <summary>是否支持断线后自动重连（采集循环按退避重建连接，所有内置驱动均由此路径恢复）。</summary>
    public bool SupportsReconnect { get; init; } = true;

    /// <summary>是否支持模拟运行（不连接现场，由仿真运行时产生数据）。</summary>
    public bool SupportsSimulation { get; init; } = true;

    /// <summary>是否支持采集诊断（阶段耗时、事件与当前值快照）。</summary>
    public bool SupportsDiagnostics { get; init; } = true;

    /// <summary>最大可寻址地址（含）；0 表示文本地址或不限。</summary>
    public int MaxAddressRange { get; init; }

    /// <summary>单次批量事务的最大测点数（读写合并上限）；0 表示不适用。</summary>
    public int MaxBatchPoints { get; init; } = 256;

    /// <summary>推荐扫描周期（毫秒）：新设备默认采集周期与界面提示都以它为准。</summary>
    public int RecommendedScanPeriodMs { get; init; } = 1000;

    /// <summary>单次读取（含即时读取）最大测点数。</summary>
    public int MaxReadTags { get; init; } = 256;

    /// <summary>是否支持字符串（文本）测点读写。</summary>
    public bool SupportsText { get; init; }

    /// <summary>是否支持采集周期外的即时读取（追溯与工程读取）。</summary>
    public bool SupportsImmediateRead { get; init; }

    /// <summary>
    /// 写入后等待 PLC 扫描周期反馈的只读复核窗口（毫秒）。0 表示写入后只回读一次；
    /// 大于 0 时回读不匹配会在窗口内只读复核，底层写操作仍只执行一次，命令编号保持不变。
    /// </summary>
    public int ReadBackDelayMs { get; init; }

    /// <summary>支持的操作系统平台（windows / linux / macos）。</summary>
    public IReadOnlyList<string> SupportedPlatforms { get; init; } = DesktopPlatforms;

    /// <summary>驱动原生支持的测点数据类型；字符串是否支持仍由 <see cref="SupportsText"/> 明确声明。</summary>
    public IReadOnlyList<TagDataType> SupportedDataTypes { get; init; } = DefaultDataTypes;

    /// <summary>驱动支持的寄存器字节序；现场设备只支持一种时可缩小范围。</summary>
    public IReadOnlyList<ByteOrder> SupportedByteOrders { get; init; } = DefaultByteOrders;

    /// <summary>建立连接的超时上限（毫秒）。SDK 适配器用该值取消插件连接调用。</summary>
    public int ConnectTimeoutMs { get; init; } = 3000;

    /// <summary>单次读取事务的超时上限（毫秒）。</summary>
    public int ReadTimeoutMs { get; init; } = 3000;

    /// <summary>单次写入事务的超时上限（毫秒）。</summary>
    public int WriteTimeoutMs { get; init; } = 5000;

    /// <summary>同一设备插件实例同时允许的读/写事务数。</summary>
    public int MaxConcurrency { get; init; } = 1;

    /// <summary>单次 SDK 调用允许的最大请求数量；SDK 适配器按此值自动切批。</summary>
    public int MaxBatchSize { get; init; } = 256;

    /// <summary>断线重连策略声明；采集宿主与插件内部重连都应遵守该策略。</summary>
    public DriverReconnectPolicy Reconnect { get; init; } = new();

    /// <summary>当前宿主平台标识，与 <see cref="SupportedPlatforms"/> 中的取值一致。</summary>
    public static string CurrentPlatform =>
        OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsLinux() ? "linux" : OperatingSystem.IsMacOS() ? "macos" : "unknown";

    public bool SupportsPlatform(string platform) =>
        SupportedPlatforms.Any(x => string.Equals(x, platform, StringComparison.OrdinalIgnoreCase));

    public bool SupportsCurrentPlatform => SupportsPlatform(CurrentPlatform);

    public bool SupportsDataType(TagDataType dataType) =>
        (dataType == TagDataType.String && SupportsText) || SupportedDataTypes.Contains(dataType);

    public bool SupportsByteOrder(ByteOrder byteOrder) =>
        byteOrder is ByteOrder.ABCD or ByteOrder.BADC or ByteOrder.CDAB or ByteOrder.DCBA
        && SupportedByteOrders.Contains(byteOrder);
}
