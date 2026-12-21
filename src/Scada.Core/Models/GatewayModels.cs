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
public sealed record GatewayCommand(Guid Id, int DeviceId, int TagId, double Value, string ConfigurationRevision, long CreatedTs, long ExpiresTs, string? Text = null);
public enum GatewayCommandOutcome { Confirmed, Failed, NotSent, Unknown }
public sealed record GatewayCommandResult(GatewayCommandOutcome Outcome, string Message, double? ReadBack = null, string? ReadBackText = null);
public sealed record GatewayHello(int Version, Guid InstanceId, Guid StreamId, string AgentVersion, IReadOnlyList<string>? Capabilities = null);
public sealed record GatewaySession(int Version, Guid SessionId, long ServerTs, long LeaseUntilTs, long ReceivedThrough, IReadOnlyList<string>? Capabilities = null);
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
    long UpdatedTs);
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
    long CreatedTs, long ExpiresTs, GatewayCommandResult? Result, long? CompletedTs);
