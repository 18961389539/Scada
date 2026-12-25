using Scada.Core.Enums;
using Scada.Core.Models;

namespace Scada.Server.Hubs;

/// <summary>
/// 实时推送的单条测点事件（SignalR <c>values</c> 事件体）。在既有 TagValue 字段之外增加
/// 服务端事件序号、服务端发送时间与订阅版本，供客户端去重、识别过期数据与断线补发；
/// 同时保留 <c>ts</c> 与 <c>sampleSequence</c> 兼容既有客户端和每测点样本排序。
/// </summary>
public sealed record RealtimeValueEvent(
    long Sequence,
    int TagId,
    double Value,
    TagQuality Quality,
    long Timestamp,
    long ServerTimestamp,
    long SubscriptionVersion,
    long? SourceTs = null,
    string? Error = null,
    long? DefinitionRevision = null,
    string? Text = null,
    bool Simulated = false,
    TagDataType? DataType = null,
    string? Unit = null,
    string? Source = null,
    long? SampleSequence = null,
    long? SourceGeneration = null)
{
    /// <summary>既有客户端读取的采样时间戳别名，与 <see cref="Timestamp"/> 相同。</summary>
    public long Ts => Timestamp;

    public bool IsText => Text is not null;

    public static RealtimeValueEvent FromTagValue(TagValue value, long sequence, long serverTimestamp, long subscriptionVersion) =>
        new(
            Sequence: sequence,
            TagId: value.TagId,
            Value: value.Value,
            Quality: value.Quality,
            Timestamp: value.Ts,
            ServerTimestamp: serverTimestamp,
            SubscriptionVersion: subscriptionVersion,
            SourceTs: value.SourceTs,
            Error: value.Error,
            DefinitionRevision: value.DefinitionRevision,
            Text: value.Text,
            Simulated: value.Simulated,
            DataType: value.DataType,
            Unit: value.Unit,
            Source: value.Source,
            SampleSequence: value.Sequence,
            SourceGeneration: value.SourceGeneration);
}

/// <summary>
/// 会话状态通知（SignalR <c>session</c> 事件）：连接建立、订阅版本变化、无权限清理或空闲回收时下发。
/// 客户端据此获知服务端连续性能力、当前订阅版本与心跳参数。
/// </summary>
public sealed record RealtimeSessionEvent(
    string? ClientId,
    long SubscriptionVersion,
    long LastSequence,
    long LastAcknowledgedSequence,
    int ActiveSubscriptions,
    long ServerTimestamp,
    long HeartbeatIntervalMs,
    long HeartbeatTimeoutMs,
    long SubscriptionIdleTimeoutMs,
    int MaxSubscriptions,
    int MaxClientRequestsPerSecond,
    string Reason);

/// <summary>服务端周期心跳（SignalR <c>heartbeat</c> 事件）。</summary>
public sealed record RealtimeHeartbeatEvent(
    long ServerTimestamp,
    long LastSequence,
    long SubscriptionVersion,
    int ActiveSubscriptions);

/// <summary>客户端主动心跳的返回值，同时刷新服务端最后活跃时间与最后确认序号。</summary>
public sealed record RealtimeHeartbeatInfo(
    long ServerTimestamp,
    long LastSequence,
    long SubscriptionVersion,
    long LastAcknowledgedSequence,
    int ActiveSubscriptions,
    long HeartbeatIntervalMs,
    long HeartbeatTimeoutMs,
    long SubscriptionIdleTimeoutMs,
    int MaxSubscriptions,
    int MaxClientRequestsPerSecond);

/// <summary>
/// 重连补发结果：按客户端最后确认序号返回环形缓冲区中仍保留、且当前仍有权订阅的测点事件。
/// <see cref="ReplayTruncated"/> 为真表示缓冲已淘汰或订阅版本不一致，客户端必须以 Snapshot 对齐最新状态。
/// </summary>
public sealed record RealtimeResumeResult(
    long SubscriptionVersion,
    long LastAcknowledgedSequence,
    long LastSequence,
    long ServerTimestamp,
    bool ReplayAvailable,
    bool ReplayTruncated,
    long OldestAvailableSequence,
    RealtimeValueEvent[] Replay,
    long HeartbeatIntervalMs,
    long HeartbeatTimeoutMs,
    long SubscriptionIdleTimeoutMs,
    int MaxSubscriptions,
    int MaxClientRequestsPerSecond);
