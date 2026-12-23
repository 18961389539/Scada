using Scada.Core.Models;

namespace Scada.Server.Services;

// ---------------------------------------------------------------------------
// 报告结果模型（接口返回 / 归档 / 导出共用；不包含原始快照）
// ---------------------------------------------------------------------------

/// <summary>一条可定位的异常：TargetType + TargetId + TargetName + LinkPath 指向具体设备、测点、画面等对象。</summary>
public sealed record ProjectAcceptanceFinding(
    string Key,
    string Title,
    string Detail,
    string Severity,
    string TargetType,
    string? TargetId,
    string? TargetName,
    string LinkPath);

public sealed record ProjectAcceptanceCheckResult(
    string RuleKey,
    string CategoryKey,
    string Name,
    string Description,
    string Status,
    string Summary,
    int Examined,
    bool ReadOnly,
    IReadOnlyList<ProjectAcceptanceFinding> Findings,
    string Execution = "readonly");

public sealed record ProjectAcceptanceCategoryResult(
    string Key,
    string Name,
    string Description,
    string Status,
    int Passed,
    int Warnings,
    int Failed,
    IReadOnlyList<ProjectAcceptanceCheckResult> Checks,
    int NotExecuted = 0,
    int NotApplicable = 0);

public sealed record ProjectAcceptanceSummary(
    string Status,
    string ResultText,
    int Categories,
    int Checks,
    int Passed,
    int Warnings,
    int Failed,
    int Errors,
    int WarningFindings,
    int NotExecuted = 0,
    int NotApplicable = 0,
    int DeviceActions = 0,
    int DeviceActionsPassed = 0,
    int DeviceActionsFailed = 0,
    int DeviceActionsNotExecuted = 0,
    int DeviceActionsNotApplicable = 0);

/// <summary>验收结果与软件版本、配置版本及指纹绑定，供客户交付材料核对。</summary>
public sealed record ProjectAcceptanceBinding(
    string SoftwareVersion,
    string ConfigVersion,
    string ConfigContentHash,
    string ConfigHash,
    string SnapshotHash,
    string DataHash,
    string ResultHash);

/// <summary>设备动作测试项（写入测试等）：独立授权、现场条件确认后记录，未执行不得判为通过。</summary>
public sealed record ProjectAcceptanceDeviceAction(
    string PlanKey,
    string Kind,
    string Name,
    string TargetType,
    string? TargetId,
    string? TargetName,
    string Status,
    string Detail,
    string? RecordId,
    string? AuthorizationId,
    string? AuthorizedBy,
    string? SiteConfirmedBy,
    long? CheckedTs,
    string? CheckedBy,
    string? ProductVersion,
    string? ConfigVersion);

public sealed record ProjectAcceptanceReport(
    string Id,
    int Sequence,
    string Kind,
    string ProjectName,
    string ProductVersion,
    string ConfigVersion,
    long CheckedTs,
    long DurationMs,
    string CheckedBy,
    string SnapshotHash,
    string ConfigHash,
    string DataHash,
    string ResultHash,
    bool ReadOnly,
    ProjectAcceptanceSummary Summary,
    IReadOnlyList<ProjectAcceptanceCategoryResult> Categories,
    IReadOnlyList<string> RecheckedRuleKeys,
    string? PreviousReportId,
    string Phase = "fat",
    string ConfigContentHash = "",
    ProjectAcceptanceBinding? Binding = null,
    IReadOnlyList<ProjectAcceptanceDeviceAction>? DeviceActions = null);

public sealed record ProjectAcceptanceReportSummary(
    string Id,
    int Sequence,
    string Kind,
    string ProjectName,
    string ProductVersion,
    string ConfigVersion,
    long CheckedTs,
    string CheckedBy,
    string SnapshotHash,
    string ResultHash,
    string Status,
    string ResultText,
    int Passed,
    int Warnings,
    int Failed,
    int Errors,
    int WarningFindings,
    string? PreviousReportId,
    IReadOnlyList<string> RecheckedRuleKeys,
    string Phase = "fat",
    int NotExecuted = 0,
    int NotApplicable = 0,
    int DeviceActionsPending = 0);

public sealed record ProjectAcceptanceFindingDelta(
    string Key,
    string Title,
    string Detail,
    string Severity,
    string TargetType,
    string? TargetId,
    string? TargetName,
    string LinkPath);

public sealed record ProjectAcceptanceCheckComparison(
    string RuleKey,
    string CategoryKey,
    string Name,
    string? FromStatus,
    string? ToStatus,
    string Change,
    int FromFindings,
    int ToFindings,
    IReadOnlyList<ProjectAcceptanceFindingDelta> NewFindings,
    IReadOnlyList<ProjectAcceptanceFindingDelta> ResolvedFindings);

public sealed record ProjectAcceptanceComparisonSummary(
    int Unchanged,
    int Improved,
    int Regressed,
    int Changed,
    int Added,
    int Removed,
    int NewFindings,
    int ResolvedFindings,
    string Verdict);

public sealed record ProjectAcceptanceComparison(
    string FromId,
    string ToId,
    long FromCheckedTs,
    long ToCheckedTs,
    bool SameSnapshot,
    bool SameConfig,
    bool SameResults,
    string FromStatus,
    string ToStatus,
    ProjectAcceptanceComparisonSummary Summary,
    IReadOnlyList<ProjectAcceptanceCheckComparison> Checks);

public sealed record ProjectAcceptanceWriteTestReport(
    string Id,
    string ProjectName,
    string ProductVersion,
    long CheckedTs,
    string CheckedBy,
    int DeviceId,
    string DeviceName,
    int TagId,
    string TagName,
    double Value,
    bool Success,
    double? ReadBack,
    string Message,
    long DurationMs,
    string Source,
    string ConfigVersion = "",
    string ConfigContentHash = "",
    string? AuthorizationId = null,
    string? AuthorizedBy = null,
    bool SiteConditionsConfirmed = false,
    string? SiteConfirmedBy = null,
    string? SiteConditionNote = null);

/// <summary>设备动作（如写入测试）的独立授权记录：一次授权仅供一次执行，过期或已使用即失效。</summary>
public sealed record ProjectAcceptanceDeviceActionAuthorization(
    string Id,
    string Kind,
    string TargetType,
    string TargetId,
    string TargetName,
    string RequestedBy,
    string AuthorizedBy,
    string Reason,
    long CreatedTs,
    long ExpiresTs,
    string Status,
    long? ConsumedTs = null,
    string? ConsumedBy = null,
    string? ConsumedByRecordId = null);

/// <summary>设备动作执行前必须由现场人员确认的条件清单。</summary>
public sealed record ProjectAcceptanceSiteConditions(
    bool FieldPersonnelPresent,
    bool EquipmentInSafeState,
    bool SiteConditionsChecked,
    string ConfirmedBy,
    string? Note = null);

public sealed class ProjectAcceptanceDeviceActionAuthorizationStored
{
    public int Schema { get; set; } = 1;
    public ProjectAcceptanceDeviceActionAuthorization Authorization { get; set; } = new(
        "", "", "", "", "", "", "", "", 0, 0, "active");
}

// 归档文件外壳：快照只随归档保存，不下发到界面列表。
public sealed class ProjectAcceptanceStoredReport
{
    public int Schema { get; set; } = 1;
    public ProjectAcceptanceReport Report { get; set; } = new(
        "", 0, "", "", "", "", 0, 0, "", "", "", "", "", true,
        new ProjectAcceptanceSummary(ProjectAcceptanceStatus.Pass, "", 0, 0, 0, 0, 0, 0, 0),
        [], [], null);
    public ProjectAcceptanceSnapshot? Snapshot { get; set; }
}

// ---------------------------------------------------------------------------
// 快照模型：捕获时刻的配置 + 运行数据；评估器只读快照，不再访问实时服务，
// 因此同一快照重复检查/单独重检失败项得到完全相同的结果。
// ---------------------------------------------------------------------------

public sealed class ProjectAcceptanceSnapshot
{
    public int Schema { get; set; } = 1;
    public long CapturedTs { get; set; }
    public string ProjectName { get; set; } = "";
    public string ServerVersion { get; set; } = "";
    public string ConfigVersion { get; set; } = "";
    public string ConfigContentHash { get; set; } = "";
    public ProjectAcceptanceConfigSnapshot Config { get; set; } = new();
    public ProjectAcceptanceRuntimeSnapshot Runtime { get; set; } = new();
    public ProjectAcceptanceRealtimeSnapshot Realtime { get; set; } = new();
    public ProjectAcceptanceAlarmSnapshot Alarms { get; set; } = new();
    public ProjectAcceptanceHistorySnapshot History { get; set; } = new();
    public ProjectAcceptanceBackupSnapshot Backup { get; set; } = new();
    public ProjectAcceptanceGatewaySnapshot Gateways { get; set; } = new();
    public ProjectAcceptanceHaSnapshot Ha { get; set; } = new();
    public ProjectAcceptanceDatabaseSnapshot Database { get; set; } = new();
    public ProjectAcceptanceAuditSnapshot Audit { get; set; } = new();
    public ProjectAcceptanceSystemSnapshot System { get; set; } = new();
    public ProjectAcceptanceVersionSnapshot Versions { get; set; } = new();
    public BusinessScenarioAcceptanceSummary Scenarios { get; set; } = new();
}

public sealed class ProjectAcceptanceRealtimeSnapshot
{
    public List<AcceptanceTagSample> Tags { get; set; } = [];
}

public sealed class AcceptanceTagSample
{
    public int TagId { get; set; }
    public bool HasValue { get; set; }
    public string Quality { get; set; } = "";
    public double Value { get; set; }
    public long Ts { get; set; }
    public bool Simulated { get; set; }
    public bool Stale { get; set; }
    public long StaleAfterMs { get; set; }
}

public sealed class ProjectAcceptanceAlarmSnapshot
{
    public int TotalRules { get; set; }
    public int EnabledRules { get; set; }
    public int EventsTotal { get; set; }
    public int EventsActive { get; set; }
    public int EventsUnacked { get; set; }
    public int EventsAcked { get; set; }
    public int EventsRecovered { get; set; }
    public List<AcceptanceAlarmEvent> RecentEvents { get; set; } = [];
}

public sealed class AcceptanceAlarmEvent
{
    public int Id { get; set; }
    public int? RuleId { get; set; }
    public int? TagId { get; set; }
    public string? TagName { get; set; }
    public string Level { get; set; } = "";
    public string Message { get; set; } = "";
    public long StartTs { get; set; }
    public long? EndTs { get; set; }
    public long? AckTs { get; set; }
    public string? AckUser { get; set; }
    public int ResponseTimeSec { get; set; }
    public bool Simulated { get; set; }
    public bool Shelved { get; set; }
    public bool Suppressed { get; set; }
}

public sealed class ProjectAcceptanceHaSnapshot
{
    public bool Enabled { get; set; }
    public string NodeId { get; set; } = "standalone";
    public string Role { get; set; } = "Standalone";
    public long Term { get; set; }
    public long Generation { get; set; }
    public string? Witness { get; set; }
    public string? WitnessError { get; set; }
    public bool AutoFailover { get; set; }
    public string? ReplicationError { get; set; }
    public long HistoryRowsBehind { get; set; }
    public long RuntimeRowsBehind { get; set; }
    public long? ConfigAgeMs { get; set; }
    public long? HistoryAgeMs { get; set; }
    public long? RuntimeAgeMs { get; set; }
    public long Switchovers { get; set; }
    public bool Qualified { get; set; }
    public string QualificationState { get; set; } = "";
    public string QualificationReason { get; set; } = "";
    public bool ControlAllowed { get; set; } = true;
    public bool Primary { get; set; } = true;
    public bool RuntimeSessionsTrusted { get; set; } = true;
    public string ControlReason { get; set; } = "";
    public int TakeoverCount { get; set; }
    public long? LastTakeoverTs { get; set; }
    public string? LastTakeoverReason { get; set; }
}

public sealed class ProjectAcceptanceDatabaseSnapshot
{
    public long ConfigDbBytes { get; set; }
    public long RuntimeDbBytes { get; set; }
    public long HistoryDbBytes { get; set; }
    public long TotalBytes { get; set; }
    public string DataDiskRoot { get; set; } = "";
    public long DataDiskTotalBytes { get; set; }
    public long DataDiskFreeBytes { get; set; }
    public string HistoryDiskRoot { get; set; } = "";
    public long HistoryDiskTotalBytes { get; set; }
    public long HistoryDiskFreeBytes { get; set; }
    public double DiskFreeWarnGb { get; set; }
    public double HistorySizeWarnGb { get; set; }
}

public sealed class ProjectAcceptanceAuditSnapshot
{
    public bool Available { get; set; }
    public int ConsecutiveFailures { get; set; }
    public string? LastError { get; set; }
    public long LastSuccessTs { get; set; }
    public long LastFailureTs { get; set; }
    public int PendingCount { get; set; }
    public long OldestPendingTs { get; set; }
    public int DeadLetterCount { get; set; }
    public int RecentControlLogs { get; set; }
}

public sealed class ProjectAcceptanceConfigSnapshot
{
    public List<AcceptanceDevice> Devices { get; set; } = [];
    public List<AcceptanceChannel> Channels { get; set; } = [];
    public List<AcceptanceGatewayConfig> Gateways { get; set; } = [];
    public List<AcceptanceTag> Tags { get; set; } = [];
    public List<AcceptanceAlarmRule> AlarmRules { get; set; } = [];
    public List<AcceptanceTagDependency> TagDependencies { get; set; } = [];
    public List<AcceptanceControlPoint> ControlPoints { get; set; } = [];
    public List<AcceptanceControlSequence> Sequences { get; set; } = [];
    public List<AcceptanceScreen> Screens { get; set; } = [];
    public List<AcceptanceUser> Users { get; set; } = [];
    public List<AcceptanceRole> Roles { get; set; } = [];
    public List<AcceptanceRoleAssignment> RoleAssignments { get; set; } = [];
    public List<AcceptanceArea> Areas { get; set; } = [];
}

public sealed class AcceptanceDevice
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public int AreaId { get; set; }
    public bool Enabled { get; set; }
    public bool Critical { get; set; }
    public bool Simulation { get; set; }
    public string Protocol { get; set; } = "";
    public string EndpointKind { get; set; } = "other"; // tcp | serial | other
    public string Host { get; set; } = "";
    public int Port { get; set; }
    public string SerialPort { get; set; } = "";
    public int TimeoutMs { get; set; }
    public int PollIntervalMs { get; set; }
    public int? GatewayId { get; set; }
    public int? ChannelId { get; set; }
    public bool ChannelExists { get; set; }
    public bool ChannelEnabled { get; set; }
    public bool GatewayExists { get; set; }
    public bool GatewayEnabled { get; set; }
    public bool ProtocolOptionsValid { get; set; }
    public string ProtocolOptionsError { get; set; } = "";
    public List<string> ValidationIssues { get; set; } = [];
}

public sealed class AcceptanceChannel
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public bool Enabled { get; set; }
    public string Protocol { get; set; } = "";
    public string Host { get; set; } = "";
    public int Port { get; set; }
    public string SerialPort { get; set; } = "";
    public int TimeoutMs { get; set; }
}

public sealed class AcceptanceGatewayConfig
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public bool Enabled { get; set; }
}

public sealed class AcceptanceTag
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public int? DeviceId { get; set; }
    public string? DeviceName { get; set; }
    public int? AreaId { get; set; }
    public string Kind { get; set; } = "Physical";
    public string Expression { get; set; } = "";
    public bool CalculationEnabled { get; set; }
    public int? JobId { get; set; }
    public string? JobOutput { get; set; }
    public string Area { get; set; } = "HoldingRegister";
    public int Address { get; set; }
    public int DbNumber { get; set; }
    public int BitOffset { get; set; }
    public string DataType { get; set; } = "Float";
    public int TextLength { get; set; }
    public bool Writable { get; set; }
    public string ArchiveMode { get; set; } = "OnChange";
    public int ArchivePeriodSec { get; set; }
    public double? MinValue { get; set; }
    public double? MaxValue { get; set; }
    public string? Unit { get; set; }
}

public sealed class AcceptanceAlarmRule
{
    public int Id { get; set; }
    public string Key { get; set; } = "";
    public int TagId { get; set; }
    public string TagName { get; set; } = "";
    public string Type { get; set; } = "";
    public string ActiveWhen { get; set; } = "";
    public double Threshold { get; set; }
    public string Level { get; set; } = "";
    public int DelaySec { get; set; }
    public double RecoverDeadband { get; set; }
    public bool Enabled { get; set; }
    public bool OutOfService { get; set; }
    public string OutOfServiceReason { get; set; } = "";
    public int OffDelaySec { get; set; }
    public int ResponseTimeSec { get; set; } = 600;
    public int? BitIndex { get; set; }
    public string Expression { get; set; } = "";
    public int? SuppressTagId { get; set; }
    public bool TagExists { get; set; }
    public bool SuppressTagExists { get; set; }
    public double? TagMin { get; set; }
    public double? TagMax { get; set; }
    public string TagDataType { get; set; } = "";
    public List<int> ExpressionTagIds { get; set; } = [];
}

public sealed class AcceptanceTagDependency
{
    public int TagId { get; set; }
    public int InputTagId { get; set; }
}

public sealed class AcceptanceControlPoint
{
    public int Id { get; set; }
    public int TagId { get; set; }
    public bool DualApproval { get; set; }
    public bool RequireConfirm { get; set; }
    public double? LimitMin { get; set; }
    public double? LimitMax { get; set; }
    public double? MaxStep { get; set; }
    public string? PermitExpression { get; set; }
    public string? FeedbackExpression { get; set; }
    public int FeedbackTimeoutMs { get; set; }
    public List<int> ReferencedTagIds { get; set; } = [];
}

public sealed class AcceptanceControlSequence
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public int AreaId { get; set; }
    public bool StepsJsonValid { get; set; } = true;
    public List<int> TagIds { get; set; } = [];
}

public sealed class AcceptanceScreen
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public int? AreaId { get; set; }
    public bool Published { get; set; }
    public int Revision { get; set; }
    public int? PublishedRevision { get; set; }
    public bool DraftDirty { get; set; }
    public int NodeCount { get; set; }
    public List<AcceptanceScreenIssue> Issues { get; set; } = [];
}

public sealed class AcceptanceScreenIssue
{
    public string NodeId { get; set; } = "";
    public string Message { get; set; } = "";
    public string? Category { get; set; }
    public string Severity { get; set; } = ProjectAcceptanceSeverity.Error;
}

public sealed class AcceptanceUser
{
    public int Id { get; set; }
    public string UserName { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Role { get; set; } = "Viewer";
    public bool Enabled { get; set; }
    public bool MustChangePassword { get; set; }
}

public sealed class AcceptanceRole
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public List<string> Permissions { get; set; } = [];
}

public sealed class AcceptanceRoleAssignment
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public int RoleId { get; set; }
    public int? AreaId { get; set; }
}

public sealed class AcceptanceArea
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
}

public sealed class ProjectAcceptanceRuntimeSnapshot
{
    public List<AcceptanceDeviceStatus> DeviceStatuses { get; set; } = [];
    public List<AcceptanceControlRequest> ControlRequests { get; set; } = [];
    public List<AcceptanceCommand> LocalCommands { get; set; } = [];
    public List<AcceptanceCommand> GatewayCommands { get; set; } = [];
    public List<AcceptanceSequenceRun> SequenceRuns { get; set; } = [];
    public List<AcceptanceRecipeDownload> RecipeDownloads { get; set; } = [];
    public List<AcceptanceMomentaryLease> MomentaryLeases { get; set; } = [];
    public List<AcceptanceLockout> Lockouts { get; set; } = [];
    public List<AcceptanceDeviceControlMode> LocalControlStates { get; set; } = [];
}

public sealed class AcceptanceDeviceStatus
{
    public int DeviceId { get; set; }
    public bool Online { get; set; }
    public string? Error { get; set; }
    public long LastPollTs { get; set; }
    public double LastCycleMs { get; set; }
    public long CommFailures { get; set; }
    public string ErrorCause { get; set; } = "None";
}

public sealed class AcceptanceControlRequest
{
    public Guid Id { get; set; }
    public string Kind { get; set; } = "";
    public string Status { get; set; } = "";
    public int? TagId { get; set; }
    public int? SequenceId { get; set; }
    public string RequestedBy { get; set; } = "";
    public long RequestedTs { get; set; }
    public long ExpiresTs { get; set; }
    public string Source { get; set; } = "";
}

public sealed class AcceptanceCommand
{
    public Guid Id { get; set; }
    public int GatewayId { get; set; }
    public int DeviceId { get; set; }
    public int TagId { get; set; }
    public string State { get; set; } = "";
    public long CreatedTs { get; set; }
    public long ExpiresTs { get; set; }
}

public sealed class AcceptanceSequenceRun
{
    public int Id { get; set; }
    public int SequenceId { get; set; }
    public string SequenceName { get; set; } = "";
    public int AreaId { get; set; }
    public string Status { get; set; } = "";
    public long StartedTs { get; set; }
}

public sealed class AcceptanceRecipeDownload
{
    public int Id { get; set; }
    public string RecipeName { get; set; } = "";
    public string Status { get; set; } = "";
    public long CreatedTs { get; set; }
}

public sealed class AcceptanceMomentaryLease
{
    public Guid Id { get; set; }
    public int TagId { get; set; }
    public string TagName { get; set; } = "";
    public string State { get; set; } = "";
    public string Kind { get; set; } = "";
    public string UserName { get; set; } = "";
    public string Source { get; set; } = "";
    public long CreatedTs { get; set; }
    public long StartDeadlineTs { get; set; }
    public long ExpiresTs { get; set; }
}

public sealed class AcceptanceLockout
{
    public int Id { get; set; }
    public int? DeviceId { get; set; }
    public int? TagId { get; set; }
    public string Kind { get; set; } = "";
    public string Reason { get; set; } = "";
    public string PlacedBy { get; set; } = "";
    public long PlacedTs { get; set; }
}

public sealed class AcceptanceDeviceControlMode
{
    public int DeviceId { get; set; }
    public string Mode { get; set; } = "";
    public string Reason { get; set; } = "";
    public long ChangedTs { get; set; }
    public string ChangedBy { get; set; } = "";
}

public sealed class ProjectAcceptanceHistorySnapshot
{
    public string ArchiveRoot { get; set; } = "";
    public bool ArchiveRootExists { get; set; }
    public int HistoryDbFiles { get; set; }
    public long HistoryDbBytes { get; set; }
    public bool WriterDegraded { get; set; }
    public long? DegradedSinceTs { get; set; }
    public long PendingMemoryRecords { get; set; }
    public long PendingMemoryBytes { get; set; }
    public long PendingSpoolRecords { get; set; }
    public long PendingSpoolBytes { get; set; }
    public long LostRecords { get; set; }
    public long ActualLostSamples { get; set; }
    public long DiagnosticEvents { get; set; }
    public int EstimatedRangeWindows { get; set; }
    public int RecoveryPendingWindows { get; set; }
    public int RecoveryCompletedWindows { get; set; }
    public long DbWriteFailures { get; set; }
    public long SpoolWriteFailures { get; set; }
    public long SpoolDroppedBatches { get; set; }
    public long SpoolCorruptLines { get; set; }
    public bool Balanced { get; set; }
    public long Unaccounted { get; set; }
    public long MemoryMaxRecords { get; set; }
    public long MemoryMaxBytes { get; set; }
    public long SpoolMaxBytes { get; set; }
    public int SpoolSegments { get; set; }
    public long SpoolPendingSamples { get; set; }
    public int QuarantineRecords { get; set; }
    public int QuarantinePending { get; set; }
    public List<AcceptanceHistoryLossWindow> LossWindows { get; set; } = [];
    public bool QueryProbePerformed { get; set; }
    public bool QueryProbeOk { get; set; }
    public long QueryProbeMs { get; set; }
    public int QueryProbeTagId { get; set; }
    public int QueryProbePoints { get; set; }
    public string? QueryProbeError { get; set; }
    public double QueryTimeoutSeconds { get; set; }
}

public sealed class AcceptanceHistoryLossWindow
{
    public string Kind { get; set; } = "";
    public int? TagId { get; set; }
    public long From { get; set; }
    public long To { get; set; }
    public string? Detail { get; set; }
    public long? Count { get; set; }
    public int? DeviceId { get; set; }
    public string? EventId { get; set; }
    public string RangeConfidence { get; set; } = nameof(HistoryGapRangeConfidence.Exact);
    public string RecoveryStatus { get; set; } = nameof(HistoryGapRecoveryStatus.None);
    public long? EventCount { get; set; }
    public long? RecoveredTs { get; set; }
}

public sealed class ProjectAcceptanceBackupSnapshot
{
    public int BackupCount { get; set; }
    public string? LatestBackupFileName { get; set; }
    public long? LatestBackupTs { get; set; }
    public long LatestBackupBytes { get; set; }
    public bool LatestBackupEncrypted { get; set; }
    public bool HasLatestRun { get; set; }
    public long? LatestRunTs { get; set; }
    public bool LatestRunOk { get; set; }
    public string LatestRunFileName { get; set; } = "";
    public string? LatestRunError { get; set; }
    public bool LatestBackupDrillRecorded { get; set; }
    public bool LatestBackupDrillOk { get; set; }
    public long? LatestBackupDrillTs { get; set; }
    public List<string> LatestBackupDrillProblems { get; set; } = [];
    public int FullBackupIntervalHours { get; set; }
    public bool BackupDrillEnabled { get; set; }
}

public sealed class ProjectAcceptanceGatewaySnapshot
{
    public List<AcceptanceGatewayInfo> Gateways { get; set; } = [];
}

public sealed class AcceptanceGatewayInfo
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public bool Enabled { get; set; }
    public bool Connected { get; set; }
    public long LastSeenTs { get; set; }
    public long LeaseUntilTs { get; set; }
    public string? AgentVersion { get; set; }
    public string? AppliedRevision { get; set; }
    public string CurrentRevision { get; set; } = "";
    public bool ConfigurationConfirmed { get; set; }
    public int DeviceCount { get; set; }
    public int EnabledDeviceCount { get; set; }
    public long PendingBatches { get; set; }
    public long PendingBytes { get; set; }
    public long? OldestPendingTs { get; set; }
    public long DeadLetterBatches { get; set; }
    public long DeadLetterBytes { get; set; }
    public long InboxBatches { get; set; }
    public long InboxBytes { get; set; }
    public string? Error { get; set; }
    public string? ReportedError { get; set; }
    public string? InboxError { get; set; }
    public string? StorageLevel { get; set; }
    public double? StorageQueueUsageRatio { get; set; }
    public long? StorageOldestPendingAgeMs { get; set; }
    public long? StorageDiskFreeBytes { get; set; }
    public long? StorageDiskReserveBytes { get; set; }
    public long? StorageMaxPendingBytes { get; set; }
    public bool HasActivePause { get; set; }
    public List<string> StorageReasons { get; set; } = [];
    public List<AcceptanceGatewayFacet> HealthFacets { get; set; } = [];
}

public sealed class AcceptanceGatewayFacet
{
    public string Name { get; set; } = "";
    public bool Ok { get; set; }
    public string? Detail { get; set; }
}

public sealed class ProjectAcceptanceSystemSnapshot
{
    public double CpuPercent { get; set; }
    public int ProcessorCount { get; set; }
    public long MemoryTotalBytes { get; set; }
    public long MemoryAvailableBytes { get; set; }
    public double MemoryUsedPercent { get; set; }
    public string DataDiskRoot { get; set; } = "";
    public long DataDiskTotalBytes { get; set; }
    public long DataDiskFreeBytes { get; set; }
    public string HistoryDiskRoot { get; set; } = "";
    public long HistoryDiskTotalBytes { get; set; }
    public long HistoryDiskFreeBytes { get; set; }
    public double DiskFreeWarnGb { get; set; }
}

public sealed class ProjectAcceptanceVersionSnapshot
{
    public string ServerVersion { get; set; } = "";
    public string ServerInformationalVersion { get; set; } = "";
    public string ConfigDbPath { get; set; } = "";
    public bool ConfigDbExists { get; set; }
    public string RuntimeDbPath { get; set; } = "";
    public bool RuntimeDbExists { get; set; }
    public bool HistoryRootExists { get; set; }
    public int HistoryDbFiles { get; set; }
    public List<string> ConfigPendingMigrations { get; set; } = [];
    public List<string> RuntimePendingMigrations { get; set; } = [];
    public List<AcceptanceDesktopClient> DesktopClients { get; set; } = [];
    public int DesktopTotal { get; set; }
    public int DesktopOnline { get; set; }
    public int DesktopOutdated { get; set; }
    public int DesktopBlocked { get; set; }
    public string DesktopMinimumVersion { get; set; } = "";
    public string DesktopLatestVersion { get; set; } = "";
}

public sealed class AcceptanceDesktopClient
{
    public string ClientId { get; set; } = "";
    public string MachineName { get; set; } = "";
    public string? UserName { get; set; }
    public string AppVersion { get; set; } = "";
    public bool Online { get; set; }
    public bool Outdated { get; set; }
    public bool Blocked { get; set; }
}

public sealed class ProjectAcceptanceWriteTestStored
{
    public int Schema { get; set; } = 1;
    public ProjectAcceptanceWriteTestReport Report { get; set; } = new(
        "", "", "", 0, "", 0, "", 0, "", 0, false, null, "", 0, "");
}