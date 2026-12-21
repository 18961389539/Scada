using Scada.Core.Models;

namespace Scada.Engine.Alarms;

/// <summary>
/// 报警引擎诊断快照：把"认得出的拒收量、边沿回放进度、监控缺口、主备切换"一次给全。
/// 字段独立读取（Interlocked/Volatile），不阻塞判定循环，可供 /health、/metrics、诊断包与 API 复用。
/// </summary>
public sealed record AlarmEngineDiagnostics(
    bool Active,
    long Generation,
    bool EdgeJournalEnabled,
    string SubscriptionName,
    int SubscriptionCapacity,
    int SubscriptionBacklog,
    long SubscriptionDropped,
    long SubscriptionDroppedCurrent,
    long LastSubscriptionDropTs,
    long EdgeCursor,
    long EdgeLatest,
    long EdgeEvictedThrough,
    long EdgeLag,
    long EdgesProcessed,
    long EdgesReplayedAfterDrop,
    long EdgesLost,
    long MissedEdgeIntervals,
    long Ticks,
    long LastTickTs,
    long LastEdgeTs,
    bool OpenGap,
    long OpenGapId,
    long OpenGapStartTs,
    long OpenGapFromEdge,
    long OpenGapToEdge,
    long OpenGapLostEdges,
    long GapsRecorded,
    long LastGapTs,
    long RoleTransitions,
    string? LastRoleTransition,
    long LastRoleTransitionTs,
    IReadOnlyList<RealtimeMissedEdge> RecentMissedEdges);