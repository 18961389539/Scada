using System.Text.Json.Serialization;

namespace Scada.Server.Commissioning;

/// <summary>调试助手检查大类：与需求表中的八类检查一一对应，键值稳定用于接口与持久化。</summary>
public static class CommissioningCategories
{
    public const string Io = "io";
    public const string Cylinder = "cylinder";
    public const string Servo = "servo";
    public const string Robot = "robot";
    public const string Vacuum = "vacuum";
    public const string Sequence = "sequence";
    public const string Takt = "takt";
    public const string Alarm = "alarm";

    public static readonly IReadOnlyList<string> All =
        [Io, Cylinder, Servo, Robot, Vacuum, Sequence, Takt, Alarm];

    public static bool IsKnown(string? category) => category is not null && All.Contains(category);
}

public static class CommissioningTaskStatus
{
    public const string Pending = "pending";
    public const string Unverified = "unverified";
    public const string Passed = "passed";
    public const string Warning = "warning";
    public const string Failed = "failed";
    public const string Blocked = "blocked";
    public const string Waived = "waived";

    public static readonly IReadOnlyList<string> All =
        [Pending, Unverified, Passed, Warning, Failed, Blocked, Waived];
}

public static class CommissioningPointVerification
{
    public const string Unverified = "unverified";
    public const string Verified = "verified";
    public const string ManuallyConfirmed = "manually-confirmed";
    public const string Unmapped = "unmapped";
}

public static class CommissioningIssueStatus
{
    public const string Open = "open";
    public const string Rectified = "rectified";
    public const string Verified = "verified";
    public const string Reopened = "reopened";
    public const string Closed = "closed";

    public static readonly IReadOnlyList<string> All = [Open, Rectified, Verified, Reopened, Closed];
    public static bool IsActive(string? status) => status is Open or Rectified or Reopened;
}

public static class CommissioningImportKinds
{
    public const string Plc = "plc";
    public const string Io = "io";
    public const string Actions = "actions";
    public const string Takt = "takt";

    public static readonly IReadOnlyList<string> All = [Plc, Io, Actions, Takt];
    public static bool IsKnown(string? kind) => kind is not null && All.Contains(kind);
}

public static class CommissioningSeverity
{
    public const string Error = "error";
    public const string Warning = "warning";
    public const string Info = "info";
}

public static class CommissioningActionKinds
{
    public const string Cylinder = "cylinder";
    public const string Servo = "servo";
    public const string Robot = "robot";
    public const string Vacuum = "vacuum";
    public const string Generic = "generic";
}

/// <summary>会话语义阈值：随会话保存，测试与不同现场可各自收紧/放宽。</summary>
public sealed class CommissioningThresholds
{
    /// <summary>判定“已验证”的最少有效变化次数。</summary>
    public int MinValidChanges { get; set; } = 1;
    /// <summary>有采样但连续多久没有有效变化算“长时间不变化”。</summary>
    public long StuckAfterMs { get; set; } = 300_000;
    /// <summary>完全没有任何采样多久算“长时间不变化/无采样”。</summary>
    public long NoDataAfterMs { get; set; } = 60_000;
    /// <summary>坏质量样本占比上限（与最少条数同时满足才判异常）。</summary>
    public double BadQualityRatio { get; set; } = 0.2;
    public int BadQualityMinSamples { get; set; } = 3;
    /// <summary>报警活动超过多久未恢复/未确认判为问题。</summary>
    public long AlarmTimeoutMs { get; set; } = 60_000;
    /// <summary>动作清单未填超时时的默认动作超时。</summary>
    public long DefaultActionTimeoutMs { get; set; } = 5_000;
    /// <summary>动作间等待时间上限的默认值。</summary>
    public long DefaultWaitMs { get; set; } = 2_000;

    public CommissioningThresholds Clone() => (CommissioningThresholds)MemberwiseClone();

    public void Normalize()
    {
        if (MinValidChanges < 1) MinValidChanges = 1;
        if (StuckAfterMs < 100) StuckAfterMs = 100;
        if (NoDataAfterMs < 100) NoDataAfterMs = 100;
        if (BadQualityRatio <= 0 || BadQualityRatio > 1) BadQualityRatio = 0.2;
        if (BadQualityMinSamples < 1) BadQualityMinSamples = 1;
        if (AlarmTimeoutMs < 100) AlarmTimeoutMs = 100;
        if (DefaultActionTimeoutMs < 100) DefaultActionTimeoutMs = 100;
        if (DefaultWaitMs < 0) DefaultWaitMs = 0;
    }
}

public sealed class CommissioningSignalSnapshot
{
    public double Value { get; set; }
    public string? Text { get; set; }
    public long Ts { get; set; }
}

public sealed class CommissioningEdgeRecord
{
    public long Ts { get; set; }
    public bool On { get; set; }
}

/// <summary>单个 IO/变量点位：导入定义 + 只读采集计数 + 验证状态。</summary>
public sealed class CommissioningPointRecord
{
    public string Key { get; set; } = "";
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string Source { get; set; } = CommissioningImportKinds.Io;
    public string Device { get; set; } = "";
    public string Station { get; set; } = "";
    public string Address { get; set; } = "";
    public string Direction { get; set; } = "DI";
    public string SignalType { get; set; } = "bool";
    public string Unit { get; set; } = "";
    public string? Expected { get; set; }
    public string? Description { get; set; }
    public int? TagId { get; set; }
    public string TagName { get; set; } = "";
    public string MappingStatus { get; set; } = "unmapped";
    public string? MappingMessage { get; set; }

    // 只读采集统计（可重置后进入新一轮复验窗口）
    public bool HasBaseline { get; set; }
    public int TotalSamples { get; set; }
    public int ValidChangeCount { get; set; }
    public int RisingCount { get; set; }
    public int FallingCount { get; set; }
    public int BadQualitySamples { get; set; }
    public int SimulatedSamples { get; set; }
    public int AbnormalSamples { get; set; }
    public int OutOfOrderSamples { get; set; }
    public double? LastValue { get; set; }
    public string? LastText { get; set; }
    public string? LastQuality { get; set; }
    public long? LastValueTs { get; set; }
    public long? FirstSampleTs { get; set; }
    public long? LastSampleTs { get; set; }
    public long? FirstChangeTs { get; set; }
    public long? LastChangeTs { get; set; }
    public List<CommissioningEdgeRecord> RecentEdges { get; set; } = [];
    public string Verification { get; set; } = CommissioningPointVerification.Unverified;

    public void ResetObservation(long? baselineTs = null)
    {
        HasBaseline = false;
        TotalSamples = 0;
        ValidChangeCount = 0;
        RisingCount = 0;
        FallingCount = 0;
        BadQualitySamples = 0;
        SimulatedSamples = 0;
        AbnormalSamples = 0;
        OutOfOrderSamples = 0;
        LastValue = null;
        LastText = null;
        LastQuality = null;
        FirstSampleTs = null;
        LastSampleTs = null;
        FirstChangeTs = null;
        LastChangeTs = null;
        LastValueTs = baselineTs;
        RecentEdges.Clear();
        Verification = CommissioningPointVerification.Unverified;
    }
}

/// <summary>动作清单定义（气缸/伺服/机器人/真空/通用），信号都解析为现有测点号。</summary>
public sealed class CommissioningActionRecord
{
    public string Key { get; set; } = "";
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string Kind { get; set; } = CommissioningActionKinds.Generic;
    public string Station { get; set; } = "";
    /// <summary>工序顺序（0 表示未指定，不参与工序/顺序检查）。</summary>
    public int Order { get; set; }
    public string StartSignal { get; set; } = "";
    public string DoneSignal { get; set; } = "";
    public string Done2Signal { get; set; } = "";
    public string TargetSignal { get; set; } = "";
    public string ActualSignal { get; set; } = "";
    public string BusySignal { get; set; } = "";
    public string FaultSignal { get; set; } = "";
    public string PressureSignal { get; set; } = "";
    public int? StartTagId { get; set; }
    public int? DoneTagId { get; set; }
    public int? Done2TagId { get; set; }
    public int? TargetTagId { get; set; }
    public int? ActualTagId { get; set; }
    public int? BusyTagId { get; set; }
    public int? FaultTagId { get; set; }
    public int? PressureTagId { get; set; }
    public long TimeoutMs { get; set; }
    public long TaktMs { get; set; }
    public double? Tolerance { get; set; }
    public double? TargetValue { get; set; }
    public double? PressureMin { get; set; }
    public double? PressureMax { get; set; }
    public double? StabilityBand { get; set; }
    public long EstablishMs { get; set; }
    public List<string> UnresolvedSignals { get; set; } = [];
    /// <summary>缺少的必要参数（如真空压力上限、伺服允许偏差）。</summary>
    public List<string> MissingParams { get; set; } = [];

    public IEnumerable<int> AllTagIds()
    {
        foreach (var id in new[] { StartTagId, DoneTagId, Done2TagId, TargetTagId, ActualTagId, BusyTagId, FaultTagId, PressureTagId })
            if (id is int value) yield return value;
    }
}

/// <summary>工站节拍要求（来自节拍导入或动作清单中的工站）。</summary>
public sealed class CommissioningStationRecord
{
    public string Name { get; set; } = "";
    public long TaktTargetMs { get; set; }
    public long? MaxWaitMs { get; set; }
    public string Source { get; set; } = "takt";
    public string? Note { get; set; }
}

public sealed class CommissioningManualRecord
{
    /// <summary>pass | fail | waive</summary>
    public string Result { get; set; } = "";
    public string Note { get; set; } = "";
    public string By { get; set; } = "";
    public long Ts { get; set; }
}

public sealed class CommissioningFindingRecord
{
    public string Code { get; set; } = "";
    public string Severity { get; set; } = CommissioningSeverity.Warning;
    public string Message { get; set; } = "";
    public Dictionary<string, string> Params { get; set; } = new();
    public long FirstTs { get; set; }
    public long LastTs { get; set; }
    public int SeenCount { get; set; }
}

public sealed class CommissioningTaskRecord
{
    public string Key { get; set; } = "";
    public string Category { get; set; } = "";
    public string Title { get; set; } = "";
    public string TargetType { get; set; } = "";
    public string TargetId { get; set; } = "";
    public string TargetName { get; set; } = "";
    public string Requirement { get; set; } = "";
    public string AutoStatus { get; set; } = CommissioningTaskStatus.Pending;
    public string Status { get; set; } = CommissioningTaskStatus.Pending;
    public string AutoSummary { get; set; } = "";
    public Dictionary<string, double> Metrics { get; set; } = new();
    public Dictionary<string, string> Details { get; set; } = new();
    public List<CommissioningFindingRecord> Findings { get; set; } = [];
    public CommissioningManualRecord? Manual { get; set; }
    /// <summary>复验重置后的证据起始时间：报警类检查据此只统计重置之后的报警事件。</summary>
    public long? EvidenceSinceTs { get; set; }
    public long? LastEvaluatedTs { get; set; }
    public string? LinkPath { get; set; }
    public bool ReadOnly { get; set; } = true;
}

public sealed class CommissioningVerificationRecord
{
    public int AttemptNo { get; set; }
    public long Ts { get; set; }
    public string By { get; set; } = "";
    /// <summary>passed | failed | pending</summary>
    public string Result { get; set; } = "";
    public string Note { get; set; } = "";
    public string TaskStatus { get; set; } = "";
    public bool ResetObservation { get; set; }
    public int RemainingFindings { get; set; }
}

public sealed class CommissioningIssueRecord
{
    public string Id { get; set; } = "";
    public string TaskKey { get; set; } = "";
    public string Category { get; set; } = "";
    public string Code { get; set; } = "";
    public string Severity { get; set; } = CommissioningSeverity.Error;
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string TargetType { get; set; } = "";
    public string TargetId { get; set; } = "";
    public string TargetName { get; set; } = "";
    public string Status { get; set; } = CommissioningIssueStatus.Open;
    public long FoundTs { get; set; }
    public long LastSeenTs { get; set; }
    public long? RectifiedTs { get; set; }
    public string? RectifiedBy { get; set; }
    public string? RectificationNote { get; set; }
    public long? VerifiedTs { get; set; }
    public string? VerifiedBy { get; set; }
    public string? VerificationNote { get; set; }
    public long? ClosedTs { get; set; }
    public string? ClosedBy { get; set; }
    public long? ReopenedTs { get; set; }
    public int RecheckAttempts { get; set; }
    public long UpdatedTs { get; set; }
    public List<CommissioningVerificationRecord> Verifications { get; set; } = [];
}

public sealed class CommissioningImportRowError
{
    public int Row { get; set; }
    public string Field { get; set; } = "";
    public string Message { get; set; } = "";
}

public sealed class CommissioningImportBatch
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "";
    public string FileName { get; set; } = "";
    public string ImportedBy { get; set; } = "";
    public long ImportedTs { get; set; }
    public int RowCount { get; set; }
    public int AcceptedCount { get; set; }
    public int RejectedCount { get; set; }
    public string Sha256 { get; set; } = "";
    public List<CommissioningImportRowError> Errors { get; set; } = [];
}

public sealed class CommissioningAcceptanceLink
{
    /// <summary>fat | sat</summary>
    public string Phase { get; set; } = "";
    public string AcceptanceReportId { get; set; } = "";
    public string AcceptanceStatus { get; set; } = "";
    public string AcceptanceResultText { get; set; } = "";
    public long AcceptanceCheckedTs { get; set; }
    public string AcceptanceSnapshotHash { get; set; } = "";
    public long LinkedTs { get; set; }
    public string LinkedBy { get; set; } = "";
    public string? Note { get; set; }
    public int OpenIssuesAtLink { get; set; }
}

// ---------------------------------------------------------------------------
// 运行态（随会话持久化，重启后可继续累计）
// ---------------------------------------------------------------------------

public sealed class CommissioningActionState
{
    public Dictionary<int, CommissioningSignalSnapshot> Signals { get; set; } = new();
    // 气缸 / 通用
    public bool StartOn { get; set; }
    public bool DoneOn { get; set; }
    public bool Done2On { get; set; }
    public long? StartTs { get; set; }
    public long? PendingDoneSinceTs { get; set; }
    public bool PendingDoneTimedOut { get; set; }
    public long? PendingRetractSinceTs { get; set; }
    public int CompletionCount { get; set; }
    public long? LastCompleteTs { get; set; }
    public long? LastDurationMs { get; set; }
    public long? MaxDurationMs { get; set; }
    public double DurationSumMs { get; set; }
    public int DoneTimeoutCount { get; set; }
    public long? LastDoneTimeoutTs { get; set; }
    public int RetractTimeoutCount { get; set; }
    public long? LastRetractTimeoutTs { get; set; }
    public int SensorConflictCount { get; set; }
    public long? LastSensorConflictTs { get; set; }
    // 伺服
    public double? LastTarget { get; set; }
    public double? LastActual { get; set; }
    public double? LastDeviation { get; set; }
    public double? MaxDeviation { get; set; }
    public long? MoveStartTs { get; set; }
    public double? MoveTarget { get; set; }
    public bool MoveTimedOut { get; set; }
    public int MoveCount { get; set; }
    public int SettleCount { get; set; }
    public int DeviationCount { get; set; }
    public long? LastDeviationTs { get; set; }
    public long? LastSettleMs { get; set; }
    public long? MaxSettleMs { get; set; }
    public int SettleTimeoutCount { get; set; }
    public long? LastSettleTimeoutTs { get; set; }
    public bool IdleDeviationActive { get; set; }
    // 机器人
    /// <summary>idle | waiting-busy | busy | done | fault | timeout</summary>
    public string RobotPhase { get; set; } = "idle";
    public bool RobotFaultThisCycle { get; set; }
    public long? RobotStartTs { get; set; }
    public bool RobotBusySeen { get; set; }
    public bool RobotDoneSeen { get; set; }
    public int RobotHandshakeCount { get; set; }
    public int FaultCount { get; set; }
    public long? LastFaultTs { get; set; }
    public int MissingBusyCount { get; set; }
    public long? LastMissingBusyTs { get; set; }
    public int MissingDoneCount { get; set; }
    public long? LastMissingDoneTs { get; set; }
    public int HandshakeTimeoutCount { get; set; }
    public long? LastHandshakeTimeoutTs { get; set; }
    public int HandshakeConflictCount { get; set; }
    public long? LastHandshakeConflictTs { get; set; }
    public long? LastHandshakeMs { get; set; }
    public long? MaxHandshakeMs { get; set; }
    // 真空
    /// <summary>idle | establishing | established | timeout</summary>
    public string VacuumPhase { get; set; } = "idle";
    public bool VacuumOn { get; set; }
    public long? VacuumStartTs { get; set; }
    public int VacuumCycleCount { get; set; }
    public long? LastEstablishMs { get; set; }
    public long? MaxEstablishMs { get; set; }
    public int EstablishTimeoutCount { get; set; }
    public long? LastEstablishTimeoutTs { get; set; }
    public double? PressureLast { get; set; }
    public double? PressureMinSeen { get; set; }
    public double? PressureMaxSeen { get; set; }
    public double PressureSum { get; set; }
    public double PressureSumSquares { get; set; }
    public int PressureSamples { get; set; }
    public int InstabilityCount { get; set; }
    public long? LastInstabilityTs { get; set; }
    public bool VacuumBandExceeded { get; set; }
    public int VacuumLossCount { get; set; }
    public long? LastVacuumLossTs { get; set; }
}

public sealed class CommissioningStationState
{
    public int ExpectedOrder { get; set; }
    public int FirstOrder { get; set; }
    public int LastOrder { get; set; }
    public bool CycleActive { get; set; }
    public long? CycleStartTs { get; set; }
    public long? LastCycleEndTs { get; set; }
    public int CompletedCycles { get; set; }
    public long? LastCycleMs { get; set; }
    public long? MaxCycleMs { get; set; }
    public double CycleSumMs { get; set; }
    public int OverTaktCount { get; set; }
    public long? LastOverTaktTs { get; set; }
    public long? MaxWaitMs { get; set; }
    public int WaitExceededCount { get; set; }
    public long? LastWaitExceededTs { get; set; }
    public int SkippedCount { get; set; }
    public int RepeatedCount { get; set; }
    public int OutOfOrderCount { get; set; }
    public long? LastSequenceIssueTs { get; set; }
    public string? LastSequenceDetail { get; set; }
    public long? LastActionStartTs { get; set; }
    public long? LastActionDoneTs { get; set; }
    public string? LastActionKey { get; set; }
    public int LastActionOrder { get; set; }
    // 气缸到位顺序（按工站内气缸动作的“顺序”号检查）
    public int CylinderLastOrder { get; set; }
    public int CylinderFirstOrder { get; set; }
    public int CylinderCompletions { get; set; }
    public int CylinderOrderViolationCount { get; set; }
    public long? LastCylinderOrderViolationTs { get; set; }
    public int LastCylinderOrderViolationOrder { get; set; }
    public int LastCylinderOrderViolationPrevious { get; set; }
    public string? LastCylinderOrderViolationDetail { get; set; }
}

public sealed class CommissioningRuntimeRecord
{
    public Dictionary<string, CommissioningActionState> Actions { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, CommissioningStationState> Stations { get; set; } = new(StringComparer.Ordinal);
}

public sealed class CommissioningSessionDocument
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Note { get; set; }
    /// <summary>draft | monitoring | stopped</summary>
    public string Status { get; set; } = "draft";
    public string CreatedBy { get; set; } = "";
    public long CreatedTs { get; set; }
    public string UpdatedBy { get; set; } = "";
    public long UpdatedTs { get; set; }
    public long? MonitoringStartedTs { get; set; }
    public long? MonitoringStoppedTs { get; set; }
    public long? LastEvaluatedTs { get; set; }
    public long? LastSampleTs { get; set; }
    public string ConfigVersion { get; set; } = "";
    public string ProductVersion { get; set; } = "";
    public long Revision { get; set; } = 1;
    public bool ReadOnlyCollection { get; set; } = true;
    public CommissioningThresholds Thresholds { get; set; } = new();
    public List<CommissioningImportBatch> Imports { get; set; } = [];
    public List<CommissioningPointRecord> Points { get; set; } = [];
    public List<CommissioningActionRecord> Actions { get; set; } = [];
    public List<CommissioningStationRecord> Stations { get; set; } = [];
    public List<CommissioningTaskRecord> Tasks { get; set; } = [];
    public List<CommissioningIssueRecord> Issues { get; set; } = [];
    public CommissioningAcceptanceLink? Acceptance { get; set; }
    public CommissioningRuntimeRecord Runtime { get; set; } = new();
    public string? LastReportId { get; set; }
    public int IssueSeq { get; set; }
}

// ---------------------------------------------------------------------------
// 请求 / 响应 DTO
// ---------------------------------------------------------------------------

public sealed class CommissioningSessionCreateRequest
{
    public string? Name { get; set; }
    public string? Note { get; set; }
    public CommissioningThresholds? Thresholds { get; set; }
}

public sealed class CommissioningImportRequest
{
    public string? Kind { get; set; }
    public string? FileName { get; set; }
    /// <summary>CSV/TSV 文本内容（与 ContentBase64 二选一）。</summary>
    public string? Text { get; set; }
    /// <summary>文件内容的 Base64（xlsx 或 csv 均可）。</summary>
    public string? ContentBase64 { get; set; }
}

public sealed class CommissioningImportResult
{
    public CommissioningImportBatch Batch { get; set; } = new();
    public int TasksGenerated { get; set; }
    public int PointsTotal { get; set; }
    public int PointsMapped { get; set; }
    public int PointsUnmapped { get; set; }
    public int ActionsTotal { get; set; }
    public int ActionsBlocked { get; set; }
    public int StationsTotal { get; set; }
    public int IssuesOpen { get; set; }
    public int IssuesTotal { get; set; }
}

public sealed class CommissioningTaskConfirmRequest
{
    public string? TaskKey { get; set; }
    /// <summary>pass | fail | waive | clear</summary>
    public string? Result { get; set; }
    public string? Note { get; set; }
}

public sealed class CommissioningPointMappingRequest
{
    public string? PointKey { get; set; }
    public int? TagId { get; set; }
}

public sealed class CommissioningIssueNoteRequest
{
    public string? Note { get; set; }
}

public sealed class CommissioningIssueVerifyRequest
{
    public string? Note { get; set; }
    public bool? ResetObservation { get; set; }
}

public sealed class CommissioningAcceptanceLinkRequest
{
    /// <summary>fat | sat</summary>
    public string? Phase { get; set; }
    public string? AcceptanceReportId { get; set; }
    public string? Note { get; set; }
}

public sealed class CommissioningSessionSummary
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Note { get; set; }
    public string Status { get; set; } = "draft";
    public string CreatedBy { get; set; } = "";
    public long CreatedTs { get; set; }
    public long UpdatedTs { get; set; }
    public string UpdatedBy { get; set; } = "";
    public long? MonitoringStartedTs { get; set; }
    public long? MonitoringStoppedTs { get; set; }
    public long? LastEvaluatedTs { get; set; }
    public int PointsTotal { get; set; }
    public int PointsVerified { get; set; }
    public int PointsUnverified { get; set; }
    public int PointsManuallyConfirmed { get; set; }
    public int PointsUnmapped { get; set; }
    public int TasksTotal { get; set; }
    public int TasksPassed { get; set; }
    public int TasksFailed { get; set; }
    public int TasksWarning { get; set; }
    public int TasksUnverified { get; set; }
    public int TasksPending { get; set; }
    public int TasksBlocked { get; set; }
    public int TasksWaived { get; set; }
    public int IssuesTotal { get; set; }
    public int IssuesOpen { get; set; }
    public int IssuesRectified { get; set; }
    public int IssuesVerified { get; set; }
    public int IssuesReopened { get; set; }
    public int IssuesClosed { get; set; }
    public Dictionary<string, int> TasksByCategory { get; set; } = new();
    public CommissioningAcceptanceLink? Acceptance { get; set; }
    public string? LastReportId { get; set; }
    public string ConfigVersion { get; set; } = "";
    public bool ReadOnlyCollection { get; set; } = true;
    public CommissioningThresholds Thresholds { get; set; } = new();
}

public sealed class CommissioningTaskCounts
{
    public int Total { get; set; }
    public int Passed { get; set; }
    public int Failed { get; set; }
    public int Warning { get; set; }
    public int Unverified { get; set; }
    public int Pending { get; set; }
    public int Blocked { get; set; }
    public int Waived { get; set; }
    public int ManuallyConfirmed { get; set; }
    public List<CommissioningFindingRecord> ErrorFindings { get; set; } = [];
    public List<CommissioningFindingRecord> WarningFindings { get; set; } = [];
}

public sealed class CommissioningCategoryView
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public CommissioningTaskCounts Counts { get; set; } = new();
    public List<CommissioningTaskRecord> Tasks { get; set; } = [];
}

public sealed class CommissioningPointSummary
{
    public int Total { get; set; }
    public int Mapped { get; set; }
    public int Unmapped { get; set; }
    public int Verified { get; set; }
    public int Unverified { get; set; }
    public int ManuallyConfirmed { get; set; }
    public long ValidChanges { get; set; }
    public long TotalSamples { get; set; }
    public long BadQualitySamples { get; set; }
    public long SimulatedSamples { get; set; }
    public long AbnormalSamples { get; set; }
}

public sealed class CommissioningIssueSummary
{
    public int Total { get; set; }
    public int Open { get; set; }
    public int Rectified { get; set; }
    public int Verified { get; set; }
    public int Reopened { get; set; }
    public int Closed { get; set; }
    public int Errors { get; set; }
    public int Warnings { get; set; }
    public int Active => Open + Rectified + Reopened;
}

public sealed class CommissioningTaktStationView
{
    public string Station { get; set; } = "";
    public long? TaktTargetMs { get; set; }
    public int CompletedCycles { get; set; }
    public long? LastCycleMs { get; set; }
    public long? MaxCycleMs { get; set; }
    public double? AvgCycleMs { get; set; }
    public long? MaxWaitMs { get; set; }
    public double? LoadRatio { get; set; }
    public bool Bottleneck { get; set; }
}

public sealed class CommissioningBottleneckView
{
    public string? Station { get; set; }
    public long? CycleMs { get; set; }
    public long? TaktTargetMs { get; set; }
    public double? LoadRatio { get; set; }
    public List<CommissioningTaktStationView> Stations { get; set; } = [];
}

public sealed class CommissioningReportSummary
{
    public string Id { get; set; } = "";
    public string SessionId { get; set; } = "";
    public string SessionName { get; set; } = "";
    public long GeneratedTs { get; set; }
    public string GeneratedBy { get; set; } = "";
    public string Result { get; set; } = "";
    public string ResultText { get; set; } = "";
    public int TotalTasks { get; set; }
    public int Passed { get; set; }
    public int Failed { get; set; }
    public int Warning { get; set; }
    public int Unverified { get; set; }
    public int PointsTotal { get; set; }
    public int PointsVerified { get; set; }
    public int PointsUnverified { get; set; }
    public int IssuesActive { get; set; }
    public int IssuesVerified { get; set; }
    public string ContentHash { get; set; } = "";
    public CommissioningAcceptanceLink? Acceptance { get; set; }
}

public sealed class CommissioningReport
{
    public string Id { get; set; } = "";
    public string SessionId { get; set; } = "";
    public string SessionName { get; set; } = "";
    public string? Note { get; set; }
    public string ProjectName { get; set; } = "";
    public long GeneratedTs { get; set; }
    public string GeneratedBy { get; set; } = "";
    public string ProductVersion { get; set; } = "";
    public string ConfigVersion { get; set; } = "";
    public string SessionStatus { get; set; } = "";
    public long? MonitoringStartedTs { get; set; }
    public long? MonitoringStoppedTs { get; set; }
    public long? LastSampleTs { get; set; }
    public bool ReadOnlyCollection { get; set; } = true;
    public string Result { get; set; } = "";
    public string ResultText { get; set; } = "";
    public CommissioningTaskCounts TaskCounts { get; set; } = new();
    public CommissioningPointSummary Points { get; set; } = new();
    public CommissioningIssueSummary IssueSummary { get; set; } = new();
    public List<CommissioningCategoryView> Categories { get; set; } = [];
    public List<CommissioningPointRecord> PointChecklist { get; set; } = [];
    public List<CommissioningIssueRecord> Issues { get; set; } = [];
    public CommissioningBottleneckView? Bottleneck { get; set; }
    public CommissioningAcceptanceLink? Acceptance { get; set; }
    public List<CommissioningImportBatch> Imports { get; set; } = [];
    public List<CommissioningStationRecord> Stations { get; set; } = [];
    public string ContentHash { get; set; } = "";
}

public sealed class CommissioningAcceptanceView
{
    public CommissioningAcceptanceLink? Link { get; set; }
    public bool Ready { get; set; }
    public int ActiveIssues { get; set; }
    public int ErrorFindings { get; set; }
    public int UnverifiedTasks { get; set; }
    public string ReadinessText { get; set; } = "";
}

public sealed class CommissioningTemplatesView
{
    public List<CommissioningTemplateColumn> Templates { get; set; } = [];
}

public sealed class CommissioningTemplateColumn
{
    public string Kind { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Header { get; set; } = "";
    public string SampleRow { get; set; } = "";
    public List<CommissioningTemplateField> Fields { get; set; } = [];
}

public sealed class CommissioningTemplateField
{
    public string Name { get; set; } = "";
    public string Label { get; set; } = "";
    public bool Required { get; set; }
    public string Example { get; set; } = "";
}

public sealed class CommissioningSessionDetail
{
    public CommissioningSessionSummary Summary { get; set; } = new();
    public List<CommissioningImportBatch> Imports { get; set; } = [];
    public List<CommissioningStationRecord> Stations { get; set; } = [];
    public List<CommissioningActionRecord> Actions { get; set; } = [];
    public List<CommissioningPointRecord> Points { get; set; } = [];
    public List<CommissioningTaskRecord> Tasks { get; set; } = [];
    public List<CommissioningIssueRecord> Issues { get; set; } = [];
    public CommissioningBottleneckView Bottleneck { get; set; } = new();
    public CommissioningAcceptanceView Acceptance { get; set; } = new();
}

// 报警规则/事件快照：由服务层从配置库与运行库读取后交给纯分析器。
public sealed record CommissioningAlarmRuleInfo(int RuleId, int TagId, string Level, string? Message, bool Enabled, string? TagName);
public sealed record CommissioningAlarmEventInfo(int Id, int? RuleId, int? TagId, long StartTs, long? EndTs, long? AckTs, string? AckUser, string Message, bool Simulated);

public sealed class CommissioningAlarmSnapshot
{
    public List<CommissioningAlarmRuleInfo> Rules { get; init; } = [];
    public List<CommissioningAlarmEventInfo> Events { get; init; } = [];
    public HashSet<int> KnownTagIds { get; init; } = [];
    public Dictionary<int, string> TagNames { get; init; } = [];
}