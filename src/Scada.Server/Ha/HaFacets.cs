namespace Scada.Server.Ha;

// 主备状态分面：主机资格、控制许可、复制延迟、未决命令、未回放历史各自独立，
// 不再用一个布尔或一段文案混合表达“能不能写、为什么不能写、还差多少数据”。
public sealed record HaHostQualification(
    bool Qualified,
    string State,
    string Reason,
    bool LeaseHeld,
    long LeaseExpiresTs,
    long Term,
    bool? WitnessAvailable,
    string? WitnessError);

public sealed record HaControlPermissionFacet(
    bool Allowed,
    string Reason,
    bool Primary,
    bool RuntimeSessionsTrusted,
    bool RuntimeCaughtUp,
    bool HistoryCaughtUp,
    long Generation);

public sealed record HaReplicationLagFacet(
    long ConfigSyncTs,
    long HistorySyncTs,
    long RuntimeSyncTs,
    long? ConfigAgeMs,
    long? HistoryAgeMs,
    long? RuntimeAgeMs,
    long HistoryRowsBehind,
    long RuntimeRowsBehind,
    int HistoryLagStreak,
    int RuntimeLagStreak,
    IReadOnlyList<string> RuntimeLagTables,
    long ConfigApplied,
    long HistoryRowsApplied,
    long RuntimeRowsApplied,
    long PeerSpoolApproxCount,
    long PeerSpoolBytes,
    string? LastError);

public sealed record HaPendingFacet(
    int UnknownCommands,
    int VerifiedCommands,
    int InterruptedSequences,
    int InterruptedRecipes,
    int InterruptedBatches,
    int UnreleasedMomentary);

public sealed record HaUnreplayedHistoryFacet(
    long SpoolApproxCount,
    long SpoolBytes,
    int SpoolSegments,
    long? SpoolFrom,
    long? SpoolTo,
    int LossWindows,
    long? LossOldestFrom);