namespace Scada.Core.Models;

/// <summary>
/// 驱动声明的能力与限制：读取上限、文本能力、即时读取、回读延迟和支持平台。
/// 内置驱动在 <see cref="Scada.Core.Protocols.DriverCapabilityCatalog"/> 声明，
/// 外部插件在 <see cref="Scada.Core.Interfaces.IDeviceDriverProvider.Capabilities"/> 声明。
/// </summary>
public sealed record DriverCapabilities
{
    /// <summary>桌面端两大采集宿主平台。</summary>
    public static IReadOnlyList<string> DesktopPlatforms { get; } = ["windows", "linux"];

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

    /// <summary>当前宿主平台标识，与 <see cref="SupportedPlatforms"/> 中的取值一致。</summary>
    public static string CurrentPlatform =>
        OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsLinux() ? "linux" : OperatingSystem.IsMacOS() ? "macos" : "unknown";

    public bool SupportsPlatform(string platform) =>
        SupportedPlatforms.Any(x => string.Equals(x, platform, StringComparison.OrdinalIgnoreCase));

    public bool SupportsCurrentPlatform => SupportsPlatform(CurrentPlatform);
}