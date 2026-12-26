using System.Text.Json;

namespace Scada.Server.Semantics;

public sealed record BusinessRuleVersionView(
    long Id, string Domain, string Scope, int Version, string Status, string DefinitionHash,
    long CalendarVersion, string TimeZoneId, long EffectiveFromTs, long? EffectiveToTs,
    long CreatedTs, string CreatedBy, string Note, JsonElement Definition, string Source = "rule-version");

public sealed record FactoryCalendarVersionView(
    long Id, long Version, string TimeZoneId, long SourceRevision, string DefinitionHash,
    long CreatedTs, string CreatedBy, string Note, JsonElement Shifts);

public sealed record CalendarVersionPublishRequest(string? Note = null);
public sealed record RuleVersionPublishRequest(string? Note = null);
public sealed record OeeRecomputeRequest(
    string? From = null, string? To = null, int? AreaId = null, int? LineId = null,
    long? BaselineVersionId = null, long? CandidateVersionId = null);
public sealed record SpcRecomputeRequest(
    int ChartId, long? From = null, long? To = null, long? BaselineVersionId = null, long? CandidateVersionId = null);
public sealed record TraceabilityRecomputeRequest(
    int JobId, long? From = null, long? To = null, long? BaselineVersionId = null, long? CandidateVersionId = null);

public sealed record RecomputeDifference(
    string Scope, string Metric, string? Key = null, double? Before = null, double? After = null,
    double? Delta = null, double? RelativePercent = null, string? BeforeText = null,
    string? AfterText = null, string? Detail = null);

public sealed record RecomputeRunView(
    long Id, string Domain, string Scope, int? AreaId, long FromTs, long ToTs,
    long? BaselineVersionId, int? BaselineVersion, long? CandidateVersionId, int? CandidateVersion,
    long CalendarVersion, string TimeZoneId, string InputDigest, string BeforeHash, string AfterHash,
    string Summary, string Status, string CreatedBy, long CreatedTs, long DurationMs,
    JsonElement Before, JsonElement After, IReadOnlyList<RecomputeDifference> Differences);
