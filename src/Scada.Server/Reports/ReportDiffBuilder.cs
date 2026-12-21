using System.Text.Json;
using Scada.Core;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Engine.Reports;

namespace Scada.Server.Reports;

// 报表修订差异计算：以归档数据快照为基准，逐行逐列比较数值变化，输出行级变更、差额与理由。
public static class ReportDiffBuilder
{
    public static ReportTable? ParseTable(string? dataJson)
    {
        if (string.IsNullOrWhiteSpace(dataJson) || dataJson == "{}") return null;
        try { return JsonSerializer.Deserialize<ReportTable>(dataJson, ReportTemplates.Json); }
        catch (JsonException) { return null; }
    }

    public static ReportDiff Build(ReportRun baseRun, ReportTable currentTable, string reason, long currentDataCutoffTs,
        long currentCalendarVersion, long? currentTemplateRevision = null, int? currentVersion = null)
    {
        var baseTable = ParseTable(baseRun.DataJson);
        return BuildCore(baseRun, baseTable, currentTable, reason,
            currentDataCutoffTs, currentCalendarVersion, currentTemplateRevision ?? baseRun.TemplateRevision, currentVersion,
            CurrentGapMs(currentTable), CurrentProgress(currentTable));
    }

    public static ReportDiff BuildBetween(ReportRun baseRun, ReportRun currentRun, string reason)
    {
        var baseTable = ParseTable(baseRun.DataJson);
        var currentTable = ParseTable(currentRun.DataJson);
        return BuildCore(baseRun, baseTable, currentTable, reason,
            currentRun.DataCutoffTs, currentRun.CalendarVersion, currentRun.TemplateRevision, currentRun.Version,
            currentRun.GapDurationMs, currentRun.AggregationProgress);
    }

    private static ReportDiff BuildCore(ReportRun baseRun, ReportTable? baseTable, ReportTable? currentTable, string reason,
        long currentDataCutoffTs, long currentCalendarVersion, long currentTemplateRevision, int? currentVersion,
        long currentGapMs, double currentProgress)
    {
        var baseRows = (baseTable?.Rows ?? []).Concat(baseTable?.Summary is { } bs ? [bs] : []).ToList();
        var currentRows = (currentTable?.Rows ?? []).Concat(currentTable?.Summary is { } cs ? [cs] : []).ToList();
        var baseColumns = (baseTable?.Columns ?? []).ToList();
        var currentColumns = (currentTable?.Columns ?? []).ToList();
        var columnKeys = baseColumns.Select(c => c.Key).Concat(currentColumns.Select(c => c.Key)).Distinct().ToList();
        var baseColumnMap = baseColumns.ToDictionary(c => c.Key, c => c);
        var currentColumnMap = currentColumns.ToDictionary(c => c.Key, c => c);
        var baseRowMap = baseRows.GroupBy(r => r.Label).ToDictionary(g => g.Key, g => g.First());
        var currentRowMap = currentRows.GroupBy(r => r.Label).ToDictionary(g => g.Key, g => g.First());
        var rowLabels = currentRows.Select(r => r.Label).Concat(baseRows.Select(r => r.Label)).Distinct().ToList();
        var effectiveReason = string.IsNullOrWhiteSpace(reason) ? "补传或数据更新导致报表数值变化" : reason.Trim();
        var changes = new List<ReportDiffCell>();
        var diffRows = new List<ReportDiffRow>();
        var now = ScadaTime.NowMs();
        foreach (var label in rowLabels)
        {
            baseRowMap.TryGetValue(label, out var baseRow);
            currentRowMap.TryGetValue(label, out var currentRow);
            var rowFrom = currentRow?.From ?? baseRow?.From ?? baseRun.FromTs;
            var rowTo = currentRow?.To ?? baseRow?.To ?? baseRun.ToTs;
            var rowChanges = new List<ReportDiffCell>();
            foreach (var key in columnKeys)
            {
                baseColumnMap.TryGetValue(key, out var baseColumn);
                currentColumnMap.TryGetValue(key, out var currentColumn);
                var baseIndex = baseColumn is null ? -1 : IndexOf(baseColumns, baseColumn.Key);
                var currentIndex = currentColumn is null ? -1 : IndexOf(currentColumns, currentColumn.Key);
                var baseValue = baseRow is not null && baseIndex >= 0 && baseIndex < baseRow.Values.Length ? baseRow.Values[baseIndex] : null;
                var newValue = currentRow is not null && currentIndex >= 0 && currentIndex < currentRow.Values.Length ? currentRow.Values[currentIndex] : null;
                if (Equal(baseValue, newValue)) continue;
                var delta = Delta(baseValue, newValue);
                var cell = new ReportDiffCell(label, rowFrom, rowTo, key,
                    currentColumn?.Title ?? baseColumn?.Title ?? key, baseValue, newValue, delta, effectiveReason);
                rowChanges.Add(cell);
                changes.Add(cell);
            }
            if (rowChanges.Count > 0) diffRows.Add(new ReportDiffRow(label, rowFrom, rowTo, effectiveReason, rowChanges));
        }
        var totalAbs = changes.Where(c => c.Delta is not null).Sum(c => Math.Abs(c.Delta!.Value));
        return new ReportDiff(
            baseRun.Id, baseRun.Version, currentVersion, baseRun.TemplateId, baseRun.TemplateName, baseRun.PeriodKey,
            baseRun.FromTs, baseRun.ToTs, changes.Count > 0, diffRows.Count, changes.Count, totalAbs,
            baseRun.DataCutoffTs, currentDataCutoffTs, baseRun.GapDurationMs, currentGapMs,
            baseRun.AggregationProgress, currentProgress, baseRun.CalendarVersion, currentCalendarVersion,
            baseRun.TemplateRevision, currentTemplateRevision, effectiveReason, now, diffRows, changes);
    }

    private static int IndexOf(IReadOnlyList<ReportColumnHeader> columns, string key)
    {
        for (var i = 0; i < columns.Count; i++) if (columns[i].Key == key) return i;
        return -1;
    }

    private static bool Equal(double? a, double? b)
    {
        if (a is null && b is null) return true;
        if (a is null || b is null) return false;
        return Math.Abs(a.Value - b.Value) <= 1e-9;
    }

    private static double? Delta(double? baseValue, double? newValue)
    {
        if (baseValue is null && newValue is null) return null;
        if (baseValue is null) return newValue;
        if (newValue is null) return -baseValue;
        return newValue.Value - baseValue.Value;
    }

    public static long GapDurationMs(ReportTable table)
    {
        var intervals = (table.Gaps ?? [])
            .Select(g => (From: Math.Max(table.From, g.From), To: Math.Min(table.To, g.To)))
            .Where(x => x.To > x.From)
            .OrderBy(x => x.From).ThenBy(x => x.To)
            .ToList();
        long total = 0;
        long? start = null, end = null;
        foreach (var (from, to) in intervals)
        {
            if (start is null) { start = from; end = to; continue; }
            if (from <= end) { if (to > end) end = to; continue; }
            total += end!.Value - start.Value;
            start = from; end = to;
        }
        if (start is not null && end is not null) total += end.Value - start.Value;
        if (total > 0) return total;
        if (table.Coverage is { Incomplete: true, ExpectedHours: > 0 })
        {
            var missingRatio = Math.Clamp(1 - table.Coverage.Ratio, 0, 1);
            return (long)Math.Round((table.To - table.From) * missingRatio, MidpointRounding.AwayFromZero);
        }
        return 0;
    }

    public static double AggregationProgress(ReportTable table) =>
        Math.Clamp(table.Coverage?.EffectiveRatio ?? table.Coverage?.Ratio ?? 1d, 0d, 1d);

    private static long CurrentGapMs(ReportTable table) => GapDurationMs(table);
    private static double CurrentProgress(ReportTable table) => AggregationProgress(table);
}
