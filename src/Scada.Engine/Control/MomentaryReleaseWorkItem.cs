namespace Scada.Engine.Control;

// 释放通道：正常到期任务与恢复任务分开调度，各自拥有独立并发额度，避免恢复积压拖住到期释放。
public enum MomentaryReleaseLane
{
    Normal = 0,
    Recovery = 1
}

public enum MomentaryReleaseKind
{
    Expiry = 0,
    Retry = 1,
    Manual = 2,
    BeforeChange = 3,
    Shutdown = 4,
    Recovery = 5,
    RecoveryRetry = 6
}

public enum MomentaryReleaseItemState
{
    Pending = 0,
    Queued = 1,
    Running = 2,
    Succeeded = 3,
    Failed = 4
}

// 一次点动释放任务。调度器保证同一测点同一时刻只有一个有效任务（重复请求复用同一个结果），
// 同一设备同一时刻只执行一个任务；不同设备在并发额度内并行执行。
public sealed class MomentaryReleaseWorkItem
{
    public MomentaryReleaseWorkItem(
        int tagId,
        int? deviceId,
        Guid leaseId,
        MomentaryReleaseLane lane,
        MomentaryReleaseKind kind,
        string reason,
        long dueTs,
        Func<CancellationToken, Task<ControlSubmissionResult>> run)
    {
        TagId = tagId;
        DeviceId = deviceId;
        // 设备级串行键：没有记录目标设备的租约按测点各自成键，避免未知设备互相阻塞。
        DeviceKey = deviceId is int id && id > 0 ? id : -(tagId + 1);
        LeaseId = leaseId;
        Lane = lane;
        Kind = kind;
        Reason = reason;
        DueTs = dueTs;
        Run = run ?? throw new ArgumentNullException(nameof(run));
    }

    public Guid Id { get; } = Guid.NewGuid();
    public int TagId { get; }
    public int? DeviceId { get; }
    public int DeviceKey { get; }
    public Guid LeaseId { get; }
    public MomentaryReleaseLane Lane { get; }
    public MomentaryReleaseKind Kind { get; }
    public string Reason { get; }
    // 任务到期时间（租约到期、重试时刻或显式请求时刻），用于统计到期到执行的延迟。
    public long DueTs { get; }
    public long EnqueuedTs { get; internal set; }
    public long StartedTs { get; internal set; }
    public long CompletedTs { get; internal set; }
    public MomentaryReleaseItemState State { get; internal set; } = MomentaryReleaseItemState.Pending;
    public int Attempts { get; internal set; }
    public string? ResultMessage { get; internal set; }
    internal Func<CancellationToken, Task<ControlSubmissionResult>> Run { get; }
    internal TaskCompletionSource<ControlSubmissionResult> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task<ControlSubmissionResult> Result => Completion.Task;
}