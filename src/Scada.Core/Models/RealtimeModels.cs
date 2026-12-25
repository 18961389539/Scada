using Scada.Core.Entities;
using Scada.Core.Enums;

namespace Scada.Core.Models;

/// <summary>
/// 一个测点值的统一快照：值、数据类型、质量码、时间戳、来源、序号与单位，由 <see cref="TagValueFactory"/> 统一产出。
/// 质量码沿用 <see cref="TagQuality"/>。
/// 时间用途约定：
/// <see cref="Ts"/> 是采样时间（系统 UTC Unix 毫秒，ScadaTime.NowMs），用于新鲜度、历史、显示与新旧排序；
/// <see cref="SourceTs"/> 是设备/协议时间戳，只用于溯源和计算源时间，不参与新旧判断；
/// 到达时间由接收侧另行记录（如网关收件箱处理时刻），不写入值本身，避免同一份样本在不同节点身份变化。
/// <see cref="Source"/>＋<see cref="SourceGeneration"/>＋<see cref="TagId"/>＋<see cref="Sequence"/>
/// 共同辨识同一生产者代次内的一份样本；<see cref="SourceGeneration"/> 在采集工作实例/计算运行实例重建后递增，
/// 旧代次的迟到值不会覆盖新值（见 <see cref="TagValueOrdering"/>）。
/// 旧版报文不带可选字段时保持 null，语义与扩展前兼容。
/// </summary>
public sealed record TagValue(
    int TagId,
    double Value,
    TagQuality Quality,
    long Ts,
    long? SourceTs = null,
    string? Error = null,
    long? DefinitionRevision = null,
    string? Text = null,
    bool Simulated = false,
    TagDataType? DataType = null,
    string? Unit = null,
    string? Source = null,
    long? Sequence = null,
    long? SourceGeneration = null)
{
    public bool IsText => Text is not null;
}

public sealed record TagReadItem(int TagId, int Offset, TagDataType DataType, ByteOrder ByteOrder, int BitOffset = 0, int TextLength = 0);

public sealed class ReadBlock
{
    public required TagArea Area { get; init; }
    public required int StartAddress { get; init; }
    public required int Length { get; init; }
    public int DbNumber { get; init; } = 1;
    public required IReadOnlyList<TagReadItem> Tags { get; init; }
}

public sealed class ReadPlan
{
    public int DeviceId { get; init; }
    public IReadOnlyList<ReadBlock> Blocks { get; init; } = Array.Empty<ReadBlock>();
    public IReadOnlyList<Tag> Tags { get; init; } = Array.Empty<Tag>();
}

public sealed record RawTagValue(int TagId, double Value, TagQuality Quality = TagQuality.Good, long? SourceTs = null, string? Error = null, string? Text = null, bool Simulated = false);

public sealed record CommandExecutionResult(bool Success, string Message, double? ReadBack = null, GatewayCommandOutcome? Outcome = null, Guid? CommandId = null, string? ReadBackText = null,
    string? ErrorCode = null, string? CorrelationId = null);
// Priority = true 表示失电优先的点动释放写入：设备命令队列优先处理，排在普通控制写入之前。
// FinalValidation 只在真正写入前的最后一道校验调用；离线/过期检查由采集任务自己再做一次，
// 因此命令即使在队列里等待了一会儿，也会在执行前重新校验用户、权限、设备状态、模式、急停与联锁。
// 释放命令为失电优先，不携带该回调。
public sealed record CollectorCommandContext(
    Guid? RequestId,
    int? UserId,
    string UserName,
    bool Service = false,
    bool Priority = false,
    long? ExpireAt = null,
    string? IdempotencyKey = null,
    string? ExpectedDeviceState = null,
    string? InterlockSnapshot = null,
    Func<CancellationToken, ValueTask<ControlGuardDecision>>? FinalValidation = null);

public sealed record CollectorDeviceStatus(
    int DeviceId,
    string Name,
    bool Online,
    string? Error,
    long LastPollTs,
    double LastCycleMs,
    int TagCount,
    int ReconnectAttempts,
    long CommFailures,
    long? StatusTs = null,
    DeviceErrorCause ErrorCause = DeviceErrorCause.None,
    double ActualCycleMs = 0,
    long TimeoutCount = 0,
    int ThrottleFactor = 1,
    // 统一设备状态（评审项 05）：所有页面只看这一个字段；为 null 时按 online/error 归并（兼容旧快照）。
    DeviceState? State = null,
    string? StateReason = null,
    long? StateChangedTs = null,
    string? RecoveryAction = null,
    string? Operator = null,
    // P1-20：驱动写/读等待队列长度与本实例累计采集失败未得到有效样本的测点数。
    long QueueLength = 0,
    long LostPoints = 0);

public static class ScadaTime
{
    public static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
}
