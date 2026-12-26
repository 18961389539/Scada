using System.Text.Json;
using Scada.Core.Entities;
using Scada.Core.Security;
using Scada.Engine.Semantics;
using Scada.Engine.Traceability;
using Scada.Server.Traceability.Dtos;

namespace Scada.Server.Traceability.Mappers;

public static class TraceabilityMapper
{
    public static TraceabilityJobResponse View(TraceabilityJob job, TraceabilityService service,
        TraceabilityScannerHost scanners, AccessContext access) => new(
        job.Id, job.Name, job.Enabled, job.TriggerTagId, job.SnSource, job.SnFormat,
        TraceabilityService.SnTags(job), TraceabilityService.Fields(job),
        job.ScanExpirySeconds, job.DuplicateCheckEnabled, job.Revision,
        access.CanTag(Permission.Configure, job.TriggerTagId) && access.CanTag(Permission.Control, job.TriggerTagId),
        access.CanTag(Permission.Control, job.TriggerTagId), service.Status(job.Id),
        TraceabilityService.ScannerOptions(job), scanners.Status(job.Id), TraceabilityService.WindowDays(job),
        TraceabilityService.ListenWarning(job), job.AllowSimulated, job.CycleTagId,
        BusinessSemanticsHash.TraceabilityRuleHash(job));

    public static TraceabilityRecordResponse RecordView(TraceabilityRecord record, int occurrenceCount = 1) => new(record.Id, record.JobId,
        record.JobName, record.Sn, DateTimeOffset.FromUnixTimeMilliseconds(record.Ts), record.SampledTs,
        record.Acknowledged, record.Outcome, TraceabilityService.Values(record), record.Simulated,
        record.JobRevision, record.SnSource, record.RunKind, record.OriginalRecordId, occurrenceCount,
        record.CycleNo, string.IsNullOrEmpty(record.RawSn) ? record.Sn : record.RawSn,
        string.IsNullOrEmpty(record.NormalizedSn) ? record.Sn : record.NormalizedSn, record.SnPath, record.RuleSnapshotHash);

    public static TraceabilityAttemptResponse AttemptView(TraceabilityAttempt attempt) => new(attempt.Id, attempt.JobId, attempt.JobName,
        attempt.AreaId, attempt.DeviceId, attempt.Sn, DateTimeOffset.FromUnixTimeMilliseconds(attempt.StartedTs),
        attempt.ClosedTs is long closed ? DateTimeOffset.FromUnixTimeMilliseconds(closed) : null,
        attempt.Reply, attempt.Acknowledged, attempt.FailureKind, attempt.Reply == 0 && attempt.ClosedTs == null,
        attempt.DuplicateOfRecordId, attempt.WindowDays, attempt.Error,
        attempt.CycleNo, attempt.RawSn, string.IsNullOrEmpty(attempt.NormalizedSn) ? attempt.Sn ?? "" : attempt.NormalizedSn,
        attempt.SnPath, attempt.Kind, attempt.RetryOfAttemptId, attempt.RetryOfRecordId, attempt.RecordId,
        attempt.RetryCount, attempt.Reason);

    public static TraceabilityManualRecordResponse ManualView(TraceabilityManualRecord row) => new(row.Id, row.OriginalRecordId,
        row.AttemptId, row.JobId, row.JobName, row.Sn, DateTimeOffset.FromUnixTimeMilliseconds(row.Ts), row.Outcome,
        JsonSerializer.Deserialize<List<TraceabilityValue>>(row.ValuesJson, TraceabilityService.Json) ?? [], row.Source,
        row.Reason, row.OperatorUserId, row.Operator, DateTimeOffset.FromUnixTimeMilliseconds(row.CreatedTs),
        string.IsNullOrEmpty(row.RawSn) ? row.Sn : row.RawSn,
        string.IsNullOrEmpty(row.NormalizedSn) ? row.Sn : row.NormalizedSn, row.CycleNo, row.Status,
        row.RequiresApproval, row.ApprovedBy, row.ApprovedTs, row.ApprovalNote);

    public static TraceabilityJobVersionResponse VersionView(TraceabilityJobVersion row) => new(row.JobId, row.Revision,
        DateTimeOffset.FromUnixTimeMilliseconds(row.CreatedTs), row.CreatedBy,
        JsonSerializer.Deserialize<JsonElement>(row.SnapshotJson));
}
