using System.Text.Json.Serialization;
using Scada.Core.Enums;

namespace Scada.Core.Entities;

// 设备采集备路径（有序、最多 3 条）。主路径仍在 Device 的 GatewayId/ChannelId/Host/Port 上，不改其含义。
public class DeviceAcquisitionPath
{
    public int Id { get; set; }
    public int DeviceId { get; set; }
    /// <summary>从 1 起的顺序，数字越小越先作为故障切源的候选。</summary>
    public int SortOrder { get; set; } = 1;
    public bool Enabled { get; set; } = true;
    public int? GatewayId { get; set; }
    public int? ChannelId { get; set; }
    public string? Host { get; set; }
    public int? Port { get; set; }
    public string? SerialPort { get; set; }
    public int? BaudRate { get; set; }
    public int? DataBits { get; set; }
    public SerialParity? Parity { get; set; }
    public SerialStopBits? StopBits { get; set; }
    public int? TimeoutMs { get; set; }

    [JsonIgnore]
    public Device? Device { get; set; }
}
