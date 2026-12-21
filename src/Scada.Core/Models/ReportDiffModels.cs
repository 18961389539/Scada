namespace Scada.Core.Models;

// 报表修订差异：行级变更、差额与修订理由；预览与修订版归档共用同一结构。
public sealed record ReportDiffCell(
    string RowLabel, long RowFrom, long RowTo,
    string ColumnKey, string ColumnTitle,
    double? BaseValue, double? NewValue, double? Delta, string Reason);

public sealed record ReportDiffRow(
    string Label, long From, long To, string Reason, IReadOnlyList<ReportDiffCell> Changes);

public sealed record ReportDiff(
    long BaseRunId, int BaseVersion, int? CurrentVersion,
    int TemplateId, string TemplateName, string PeriodKey, long FromTs, long ToTs,
    bool HasChanges, int ChangedRowCount, int ChangedCellCount, double TotalAbsDelta,
    long BaseDataCutoffTs, long? CurrentDataCutoffTs,
    long BaseGapDurationMs, long? CurrentGapDurationMs,
    double BaseAggregationProgress, double? CurrentAggregationProgress,
    long BaseCalendarVersion, long? CurrentCalendarVersion,
    long BaseTemplateRevision, long? CurrentTemplateRevision,
    string Reason, long GeneratedTs,
    IReadOnlyList<ReportDiffRow> Rows, IReadOnlyList<ReportDiffCell> Changes);
