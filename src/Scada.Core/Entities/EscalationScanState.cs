namespace Scada.Core.Entities;

// 报警升级扫描的跨轮次游标与最近一轮统计（单行表，Id = 1）。
// 游标落运行库：服务重启后从上次扫描结束位置继续，到达末尾后清空从头再扫。
public class EscalationScanState
{
    public const int SingletonId = 1;

    public int Id { get; set; } = SingletonId;
    // 主扫描游标：最后已扫描的 (StartTs, AlarmId)；两者为空表示从头开始。
    public long? LastStartTs { get; set; }
    public int? LastAlarmId { get; set; }
    public long UpdatedTs { get; set; }
    // 高优先级报警独立游标，避免被普通报警的游标进度拖慢。
    public long? PriorityLastStartTs { get; set; }
    public int? PriorityLastAlarmId { get; set; }
    public long PriorityUpdatedTs { get; set; }
    // 最近一轮扫描统计。
    public int LastRoundScanned { get; set; }
    public int LastRoundPriorityScanned { get; set; }
    public long LastRoundElapsedMs { get; set; }
    public long LastRoundLongestUnscannedMs { get; set; }
    public long LastRoundCompletedTs { get; set; }
}