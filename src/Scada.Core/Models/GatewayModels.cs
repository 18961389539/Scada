using System.Text.Json;
using System.Text.Json.Serialization;
using Scada.Core.Entities;
using Scada.Core.Security;

namespace Scada.Core.Models;

public static class GatewayProtocol
{
    public const int Version = 1;
    public const string EngineeringCapability = "engineering-v1";
    public const string ImmediateReadCapability = "immediate-v1";
    public const string TextWriteCapability = "text-write-v1";
    public static readonly string[] AgentCapabilities = [EngineeringCapability, ImmediateReadCapability, TextWriteCapability];
    public const int MaxValuesPerBatch = 5000;
    public static JsonSerializerOptions Json { get; } = CreateJson();
    private static JsonSerializerOptions CreateJson()
    {
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        json.Converters.Add(new JsonStringEnumConverter()); return json;
    }
    public static bool IsRevision(string? value) => value?.Length == 64 && value.All(Uri.IsHexDigit);
    public static bool ValidCapabilities(IReadOnlyList<string>? values) => values is null || values.Count <= 8 && values.All(x => !string.IsNullOrEmpty(x) && x.Length <= 32 && x.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'));
}

public sealed record GatewayDeviceConfiguration(Device Device, [property: Sensitive] string? OpcPassword)
{
    public override string ToString() => $"GatewayDeviceConfiguration {{ DeviceId = {Device.Id}, HasOpcPassword = {OpcPassword is not null} }}";
}
public sealed record GatewayConfiguration(string Revision, IReadOnlyList<GatewayDeviceConfiguration> Devices, IReadOnlyList<Tag> Tags);
public sealed record GatewayTelemetry(int Version, Guid StreamId, long Sequence, int DeviceId, string ConfigurationRevision,
    long CreatedTs, IReadOnlyList<TagValue> Values);
public sealed record GatewayAcknowledgement(Guid StreamId, long Sequence);
public sealed record GatewayCommand(Guid Id, int DeviceId, int TagId, double Value, string ConfigurationRevision, long CreatedTs, long ExpiresTs,
    string? Text = null, string? CorrelationId = null);
public enum GatewayCommandOutcome { Confirmed, Failed, NotSent, Unknown }
public sealed record GatewayCommandResult(GatewayCommandOutcome Outcome, string Message, double? ReadBack = null, string? ReadBackText = null);
public sealed record GatewayHello(int Version, Guid InstanceId, Guid StreamId, string AgentVersion, IReadOnlyList<string>? Capabilities = null);
public static class GatewayServerLoadLevels
{
    public const string Normal = "Normal";
    public const string Busy = "Busy";
    public const string Overloaded = "Overloaded";
    public static bool IsValid(string? level) => level is Normal or Busy or Overloaded;
}
// 中心负载回执：网关据此放慢历史补传（间隔×倍率、字节预算×系数），实时上传仍保持独立预算与优先权。
public sealed record GatewayServerLoad(string Level, double Score, int RecommendedBackfillIntervalMs, double RealtimeReservedRatio, long ComputedTs)
{
    public static GatewayServerLoad NormalDefault(long computedTs = 0) => new(GatewayServerLoadLevels.Normal, 0, 0, 0.5, computedTs);
    public static bool IsValid(GatewayServerLoad? load, long nowMs = 0) =>
        load is not null && GatewayServerLoadLevels.IsValid(load.Level) && double.IsFinite(load.Score) && load.Score is >= 0 and <= 1
        && load.RecommendedBackfillIntervalMs is >= 0 and <= 600000 && double.IsFinite(load.RealtimeReservedRatio) && load.RealtimeReservedRatio is >= 0 and <= 1
        && load.ComputedTs >= 0 && (nowMs == 0 || load.ComputedTs <= nowMs + 3_600_000);
}
public sealed record GatewaySession(int Version, Guid SessionId, long ServerTs, long LeaseUntilTs, long ReceivedThrough,
    IReadOnlyList<string>? Capabilities = null, GatewayServerLoad? ServerLoad = null);
public static class GatewayRecoveryStates
{
    public const string Idle = "Idle";
    public const string Waiting = "Waiting";
    public const string Recovering = "Recovering";
    public const string Completed = "Completed";
    public static bool IsValid(string? state) => state is Idle or Waiting or Recovering or Completed;
}
// 实时上传与历史补传分开配置的资源预算：补传限速不占用实时上传的间隔预算。
public sealed record GatewayUploadBudgetOptions(int RealtimeIntervalMs = 100, int BackfillIntervalMs = 250, long BackfillBytesPerSecond = 1024 * 1024, int BackfillThresholdMs = 15000)
{
    public void Validate()
    {
        if (RealtimeIntervalMs is < 0 or > 60000) throw new ArgumentException("实时上传间隔须在 0～60000 毫秒之间");
        if (BackfillIntervalMs is < 0 or > 600000) throw new ArgumentException("历史补传间隔须在 0～600000 毫秒之间");
        if (BackfillBytesPerSecond is < 0 or > (1L << 40)) throw new ArgumentException("历史补传字节预算无效");
        if (BackfillThresholdMs is < 1000 or > 86_400_000) throw new ArgumentException("历史补传判定阈值须在 1000～86400000 毫秒之间");
    }
}
public sealed record GatewayUploadBudgetStatus(
    int RealtimeIntervalMs, int BackfillIntervalMs, long BackfillBytesPerSecond,
    int EffectiveBackfillIntervalMs, long EffectiveBackfillBytesPerSecond,
    string CenterLoadLevel, double CenterLoadScore, double BackfillThrottleFactor,
    bool BackfillThrottled, int RealtimeReservedSharePercent,
    long ThrottledWaitMs, long CenterLoadUpdatedTs);
public sealed record GatewayUploadLaneStats(long WindowSeconds, long RealtimeBatches, long RealtimeBytes,
    long BackfillBatches, long BackfillBytes, long? FirstBucketTs);
public sealed record GatewayBackfillProgress(
    string State,
    long InitialPendingBatches, long InitialPendingBytes,
    long TotalBatches, long TotalBytes,
    long RecoveredBatches, long RecoveredBytes,
    long PendingBatches, long PendingBytes,
    double ProgressRatio,
    double ThroughputBytesPerSecond, double ThroughputBatchesPerSecond,
    long? RemainingSeconds, long? EstimatedCompletionTs,
    string ThroughputSource,
    long? StartedTs, long? CompletedTs, long? LastAckTs);
public sealed record GatewayQuarantineStatus(int OpenCount, int TotalCount, long? OldestOpenTs);
public sealed record GatewayQuarantineItem(long Id, long Sequence, string Payload, string Sha256, string Error,
    long QuarantinedTs, long? ResolvedTs, string? Resolution);
// 存储暂停区间：StartTs 起采集批次无法落盘（未采集、未落盘）；ResumedFirstSampleTs 为恢复后首条成功落盘样本的时间。
// 该区间与设备通信离线分开统计，窗口内没有样本进入队列，不计入已保存待传数据。
public sealed record GatewayPauseInterval(long Id, long StartTs, long? ResumedFirstSampleTs, string Reason, long PendingBytesAtStart, long PendingBatchesAtStart);
public sealed record GatewayCommandJournalStatus(int Total, int Unreported, int Limit);
public static class GatewayCapacityLevels
{
    public const string Normal = "Normal";
    public const string Warning = "Warning";
    public const string Full = "Full";
}
public sealed record GatewayStorageReport(
    string Level,
    long PendingBatches, long PendingBytes, long MaxPendingBytes, double QueueUsageRatio,
    long? OldestPendingTs, long? OldestPendingAgeMs,
    long DiskFreeBytes, long DiskTotalBytes, long DiskReserveBytes,
    double NetBytesPerSecond, long? EstimatedOfflineSeconds, string? LimitSource,
    long WindowSeconds, long WindowAddedBytes, long WindowAcknowledgedBytes,
    IReadOnlyList<string> Reasons,
    GatewayPauseInterval? ActivePause,
    IReadOnlyList<GatewayPauseInterval> RecentPauses,
    int PauseCount, long PausedTotalMs,
    GatewayCommandJournalStatus CommandJournal,
    long UpdatedTs,
    long RemainingQueueBytes = 0, long RemainingDiskBytes = 0, long RemainingCapacityBytes = 0,
    GatewayBackfillProgress? Backfill = null, GatewayUploadLaneStats? UploadFlow = null,
    GatewayUploadBudgetStatus? UploadBudget = null, GatewayQuarantineStatus? Quarantine = null);
public sealed record GatewayRecoveryReport(
    int GatewayId, string Name, bool Enabled, bool Connected, Guid? StreamId,
    string State,
    long PendingBatches, long PendingBytes,
    long InitialPendingBatches, long InitialPendingBytes,
    long TotalBatches, long TotalBytes,
    long RecoveredBatches, long RecoveredBytes,
    double ProgressRatio,
    double ThroughputBytesPerSecond, double ThroughputBatchesPerSecond,
    long? EstimatedRecoverySeconds, long? EstimatedCompletionTs,
    long RemainingQueueBytes, long RemainingDiskBytes, long RemainingCapacityBytes,
    long? RemainingCapacitySeconds, string? CapacityLimitSource,
    bool StoragePaused, int? PauseCount, long? PausedTotalMs,
    int GatewayQuarantineOpen, int GatewayQuarantineTotal, long? OldestQuarantineTs,
    int CenterPendingBatches, long CenterPendingBytes,
    int CenterDeadLetterBatches, long CenterDeadLetterBytes,
    long RecentReceivedBatches, long RecentCompletedBatches, long RecentDeadLetteredBatches,
    GatewayUploadBudgetStatus? UploadBudget, GatewayUploadLaneStats? UploadFlow,
    GatewayBackfillProgress? Backfill, GatewayStorageReport? Storage,
    long GeneratedTs, IReadOnlyList<string> Notes);
public sealed record GatewayHeartbeat(string? AppliedRevision, long PendingBatches, long PendingBytes, long? OldestPendingTs,
    string? Error, IReadOnlyList<CollectorDeviceStatus>? Devices = null, IReadOnlyList<string>? Capabilities = null,
    GatewayStorageReport? Storage = null, GatewayHostHealth? Health = null);
public sealed record GatewayCommandOffers(long ServerTs, IReadOnlyList<GatewayCommand> Commands);
public sealed record GatewayCommandGrant(Guid CommandId, Guid SessionId, string ConfigurationRevision, [property: Sensitive] string ExecutionToken, long ServerTs, long ExpiresTs)
{ public override string ToString() => $"GatewayCommandGrant {{ CommandId = {CommandId}, ExpiresTs = {ExpiresTs} }}"; }
public sealed record GatewayCommandReceipt(Guid CommandId, Guid StreamId, [property: Sensitive] string? ExecutionToken, GatewayCommandResult Result)
{ public override string ToString() => $"GatewayCommandReceipt {{ CommandId = {CommandId}, Outcome = {Result.Outcome} }}"; }
public sealed record GatewayCommandReceiptAcknowledgement(Guid CommandId);
public sealed record GatewayCommandStatus(Guid Id, int GatewayId, int DeviceId, int TagId, double Value, string State,
    long CreatedTs, long ExpiresTs, GatewayCommandResult? Result, long? CompletedTs,
    string? ErrorCode = null, string? CorrelationId = null);
