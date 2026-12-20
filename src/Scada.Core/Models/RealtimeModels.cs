using Scada.Core.Entities;
using Scada.Core.Enums;

namespace Scada.Core.Models;

/// <summary>
/// 一个测点值的统一快照：值、数据类型、质量码、时间戳、来源、序号与单位。
/// 质量码沿用 <see cref="TagQuality"/>；<see cref="Ts"/> 为 UTC Unix 毫秒（ScadaTime.NowMs）。
/// 可选字段（DataType/Unit/Source/Sequence）使消费方不必回查测点表也能解释这个值；
/// 旧调用方不传时保持 null，语义与扩展前一致。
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
    long? Sequence = null)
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

public sealed record CommandExecutionResult(bool Success, string Message, double? ReadBack = null, GatewayCommandOutcome? Outcome = null, Guid? CommandId = null, string? ReadBackText = null);
public sealed record CollectorCommandContext(Guid? RequestId, int? UserId, string UserName, bool Service = false);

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
    long? StatusTs = null);

public static class ScadaTime
{
    public static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
}
