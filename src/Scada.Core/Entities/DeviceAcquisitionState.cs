using Scada.Core.Acquisition;

namespace Scada.Core.Entities;

// 设备当前活动采集路径（运行库）。配置描述主路径与有序备路径，不把 Channel 改成冗余语义。
public class DeviceAcquisitionState
{
    public int DeviceId { get; set; }
    public AcquisitionPathKind ActivePath { get; set; }
    /// <summary>0 表示主路径，其余为 DeviceAcquisitionPath.Id（兼容尚未入库的标量备路径 -1）。</summary>
    public int ActivePathId { get; set; }
    public long ChangedTs { get; set; }
    public string? ChangedBy { get; set; }
    public string? Reason { get; set; }
    public long? ActiveUnhealthySince { get; set; }
    public long? PrimaryHealthySince { get; set; }
    /// <summary>人工切到备路径后锁定，自动回切只在解锁或人工切回主机后恢复。</summary>
    public bool ManualLock { get; set; }
}
