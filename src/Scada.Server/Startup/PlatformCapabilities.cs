namespace Scada.Server.Startup;

public sealed record ProtocolCapability(string Protocol, bool Supported, string? Reason);
public sealed record PlatformCapabilitiesSnapshot(string OperatingSystem, string Runtime, IReadOnlyList<ProtocolCapability> Capabilities);

/// <summary>
/// 服务端启动与 /api/platform/capabilities 暴露的协议能力清单：
/// Windows 专属能力在 Linux 上明确标为不支持并给出原因，避免只用平台异常让前端猜测。
/// </summary>
public static class PlatformCapabilities
{
    public static PlatformCapabilitiesSnapshot Snapshot()
    {
        var windows = OperatingSystem.IsWindows();
        return new PlatformCapabilitiesSnapshot(
            Environment.OSVersion.Platform.ToString(),
            System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            [
                new("OpcDa", windows, windows ? null : "OPC DA 依赖 Windows COM 自动化，Linux 不支持"),
                new("DesktopWpf", windows, windows ? null : "WPF / WebView2 桌面客户端仅支持 Windows；Linux 使用浏览器 HMI"),
                new("SerialPortWindowsCom", windows, windows ? null : "Windows COM 串口能力不可用；Linux 请使用 /dev/tty* 设备路径"),
                new("ModbusTcp", true, null),
                new("ModbusRtu", true, null),
                new("ModbusAscii", true, null),
                new("OpcUa", true, null),
                new("S7", true, null),
                new("Dnp3", true, null),
                new("Iec104", true, null),
                new("EtherNetIp", true, null),
                new("Iec61850", true, null)
            ]);
    }
}
