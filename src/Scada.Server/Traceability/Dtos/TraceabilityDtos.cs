using System.Text.Json;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Engine.Traceability;

namespace Scada.Server.Traceability.Dtos;

public sealed record TraceabilityJobRequest(string Name, bool Enabled, int TriggerTagId, TraceabilitySnSource SnSource,
    TraceabilitySnFormat SnFormat, List<int>? SnTagIds, List<TraceabilityField>? Fields, int ScanExpirySeconds = 300, long Revision = 0,
    TraceabilityScannerOptions? Scanner = null, bool DuplicateCheckEnabled = false, int DuplicateCheckWindowDays = 10, bool AllowSimulated = false,
    int? CycleTagId = null);
public sealed record TraceabilityScanRequest(string Sn, TraceabilityRunKind RunKind = TraceabilityRunKind.Normal,
    long? OriginalRecordId = null, string? CycleNo = null);
public sealed record TraceabilityJobResponse(int Id, string Name, bool Enabled, int TriggerTagId, TraceabilitySnSource SnSource,
    TraceabilitySnFormat SnFormat, IReadOnlyList<int> SnTagIds, IReadOnlyList<TraceabilityField> Fields, int ScanExpirySeconds,
    bool DuplicateCheckEnabled, long Revision, bool CanConfigure, bool CanScan, TraceabilityStatus Status, TraceabilityScannerOptions Scanner, TraceabilityScannerStatus ScannerStatus, int DuplicateCheckWindowDays, string? Warning, bool AllowSimulated = false,
    int? CycleTagId = null, string RuleSetHash = "");
/// <summary>A persisted capture with its original inspection outcome and independent PLC acknowledgement.</summary>
public sealed record TraceabilityRecordResponse(long Id, int JobId, string JobName, string Sn, DateTimeOffset CapturedAt,
    long? SampledAt, bool Acknowledged, TraceabilityOutcome Outcome, IReadOnlyList<TraceabilityValue> Values, bool Simulated = false,
    long JobRevision = 0, TraceabilitySnSource? SnSource = null, TraceabilityRunKind RunKind = TraceabilityRunKind.Normal,
    long? OriginalRecordId = null, int OccurrenceCount = 1, string CycleNo = "", string RawSn = "",
    string NormalizedSn = "", string SnPath = "", string RuleSnapshotHash = "");
public sealed record TraceabilityAttemptResponse(Guid Id, int JobId, string JobName, int AreaId, int? DeviceId, string? Sn,
    DateTimeOffset StartedAt, DateTimeOffset? ClosedAt, int Reply, bool Acknowledged, TraceabilityFailureKind FailureKind,
    bool AwaitingPlc, long? DuplicateOfRecordId, int? WindowDays, string? Error,
    string CycleNo = "", string RawSn = "", string NormalizedSn = "", string SnPath = "",
    TraceabilityAttemptKind Kind = TraceabilityAttemptKind.Capture, Guid? RetryOfAttemptId = null,
    long? RetryOfRecordId = null, long? RecordId = null, int RetryCount = 0, string Reason = "");
public sealed record TraceabilityJobVersionResponse(int JobId, long Revision, DateTimeOffset CreatedAt, string CreatedBy,
    JsonElement Snapshot);
public sealed record TraceabilityManualRecordRequest(string Sn, int JobId, long Ts, IReadOnlyList<TraceabilityValue>? Values,
    TraceabilityOutcome Outcome = TraceabilityOutcome.NotEvaluated, string Source = "Manual", string Reason = "",
    long? OriginalRecordId = null, Guid? AttemptId = null, string? CycleNo = null, bool RequireApproval = false);
public sealed record TraceabilityManualDecisionRequest(string? Note);
public sealed record TraceabilityManualRecordResponse(long Id, long? OriginalRecordId, Guid? AttemptId, int JobId, string JobName,
    string Sn, DateTimeOffset CapturedAt, TraceabilityOutcome Outcome, IReadOnlyList<TraceabilityValue> Values, string Source,
    string Reason, string OperatorUserId, string Operator, DateTimeOffset CreatedAt,
    string RawSn = "", string NormalizedSn = "", string? CycleNo = null, string Status = "Approved",
    bool RequiresApproval = false, string? ApprovedBy = null, long? ApprovedTs = null, string? ApprovalNote = null);
public sealed record TraceabilityRecordPageResponse(int Total, int Page, int PageSize, IReadOnlyList<TraceabilityRecordResponse> Items,
    string? NextCursor = null, bool HasMore = false);
public sealed record TraceabilityAttemptPageResponse(int Total, int Page, int PageSize, IReadOnlyList<TraceabilityAttemptResponse> Items,
    string? NextCursor = null, bool HasMore = false);
public sealed record TraceabilityManualRecordPageResponse(int Total, int Page, int PageSize, IReadOnlyList<TraceabilityManualRecordResponse> Items,
    string? NextCursor = null, bool HasMore = false);
public sealed record TraceabilityPendingScanResponse(int JobId, string JobName, int AreaId, string Sn, DateTimeOffset ExpiresAt,
    TraceabilityRunKind RunKind, long? OriginalRecordId, string TriggerTagName, string? CycleNo = null, string RawSn = "");
