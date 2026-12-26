using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using HistoryValue = Scada.Core.Models.HistoryValue;

namespace Scada.Engine.History;

/// <summary>同一份确定性输入分别写入 SQLite 与 PostgreSQL 后，按统一 API 逐项比较的结果。</summary>
public sealed record HistoryDualWriteCheck(
    string Name,
    bool Ok,
    string Detail,
    long ExpectedCount,
    long ActualCount,
    string ExpectedDigest,
    string ActualDigest);

public sealed record HistoryDualWriteReport(
    DateTimeOffset GeneratedAt,
    IReadOnlyList<HistoryDualWriteCheck> Checks,
    int MismatchCount,
    long RowsCompared,
    bool Ok);

/// <summary>
/// 双写结果对比数据集：确定性生成原始采样（含跨 UTC 月边界、重复键/质量覆盖、文本、仿真点、幂等批次重放）
/// 与 5 分钟/小时聚合（含零计数占位桶）。相同参数在 SQLite 与 PostgreSQL 上写入完全相同的数据。
/// </summary>
public sealed record HistoryDualWriteDataset(
    long BaseTs,
    long FromTs,
    long ToTs,
    IReadOnlyList<int> TagIds,
    IReadOnlyList<IReadOnlyList<HistoryValue>> RawBatches,
    string IdempotentBatchId,
    IReadOnlyList<HistoryValue> IdempotentRows,
    IReadOnlyList<IReadOnlyList<AggregateValue>> Agg5MinBatches,
    IReadOnlyList<IReadOnlyList<AggregateValue>> AggHourBatches,
    long RawRows,
    long AggregateRows);

/// <summary>
/// SQLite 与 PostgreSQL 双写对比：把同一份输入按相同顺序写入两个后端，逐接口比较原始/聚合/流式/最后值/聚合源窗口输出。
/// 任何差异都计入 MismatchCount，返回 Ok=false 并给出首个差异字段；逻辑本身与数据库产品无关，可直接用两个 SQLite 后端做自测。
/// </summary>
public static class HistoryDualWriteComparer
{
    // 默认起点 2026-10-31T23:50:00Z：40 个 60s 采样会跨过 UTC 月边界进入 11 月，覆盖分区边界与跨月归并。
    public static HistoryDualWriteDataset CreateDataset(long baseTs = 1_793_490_600_000L, int tags = 5, int samplesPerTag = 40)
    {
        if (tags <= 0) throw new ArgumentOutOfRangeException(nameof(tags));
        if (samplesPerTag <= 0) throw new ArgumentOutOfRangeException(nameof(samplesPerTag));
        var tagIds = Enumerable.Range(1, tags).ToArray();
        var first = new List<HistoryValue>();
        for (var t = 1; t <= tags; t++)
        {
            for (var i = 0; i < samplesPerTag; i++)
            {
                var ts = baseTs + i * 60_000L;
                var value = Math.Round(t * 10d + i * 0.25d + (i % 3 == 0 ? -0.5d : 0.5d), 3);
                var quality = i % 11 == 0 ? TagQuality.Uncertain : TagQuality.Good;
                var text = t == tags && i % 4 == 0 ? $"LOT-{i}" : null;
                var simulated = t == 1 && i % 7 == 0;
                first.Add(new HistoryValue(t, ts, value, quality, text, simulated));
            }
        }
        // 第二批：同一 (TagId,Ts) 的重复写入（覆盖规则）+ 更差质量覆盖 + 新时间点。
        var second = new List<HistoryValue>
        {
            new(1, baseTs, 987.5, TagQuality.Good),
            new(2, baseTs, 0, TagQuality.Bad, "BAD-OVERRIDE"),
            new(tags, baseTs + 30_000L, 0, TagQuality.Good, "TEXT-30S"),
            new(1, baseTs + (samplesPerTag - 1) * 60_000L, 42.25, TagQuality.CommFailure),
        };
        var idempotent = new List<HistoryValue>
        {
            new(1, baseTs + samplesPerTag * 60_000L, 77.125, TagQuality.Good),
            new(2, baseTs + samplesPerTag * 60_000L, 78.25, TagQuality.Good, "IDEMPOTENT"),
        };

        var agg5 = new List<AggregateValue>();
        var hour = new List<AggregateValue>();
        var fiveStart = baseTs - baseTs % 300_000L;
        var hourStart = baseTs - baseTs % 3_600_000L;
        for (var t = 1; t <= tags; t++)
        {
            for (var b = 0; b < 10; b++)
            {
                var ts = fiveStart + b * 300_000L;
                if (b == 9 && t == tags)
                    agg5.Add(new AggregateValue(t, ts, 0, 0, 0, 0, 0, 3)); // 零计数占位桶（例如字符串点）
                else
                    agg5.Add(new AggregateValue(t, ts, 10 + t + b * 0.5, 9 + t, 11 + t + b, 20 + b, b % 3 == 0 ? 1 : 0, t == 1 ? b % 2 : 0));
            }
            for (var h = 0; h < 3; h++)
            {
                var ts = hourStart + h * 3_600_000L;
                if (h == 2 && t == tags)
                    hour.Add(new AggregateValue(t, ts, 0, 0, 0, 0, 2, 2));
                else
                    hour.Add(new AggregateValue(t, ts, 100 + t + h, 90 + t, 110 + t + h, 120, h == 1 ? 2 : 0, t == 2 ? 1 : 0));
            }
        }

        var raw = new List<IReadOnlyList<HistoryValue>> { first, second };
        var agg5Batches = new List<IReadOnlyList<AggregateValue>> { agg5 };
        var hourBatches = new List<IReadOnlyList<AggregateValue>> { hour };
        return new HistoryDualWriteDataset(
            baseTs,
            baseTs - 300_000L,
            baseTs + (samplesPerTag + 1) * 60_000L + 2 * 3_600_000L,
            tagIds,
            raw,
            "dual-parity-batch-1",
            idempotent,
            agg5Batches,
            hourBatches,
            first.Count + second.Count + idempotent.Count,
            agg5.Count + hour.Count);
    }

    public static async Task SeedAsync(IHistoryBackend backend, HistoryDualWriteDataset data, int batchSize = 500, CancellationToken ct = default)
    {
        batchSize = Math.Max(1, batchSize);
        foreach (var batch in data.RawBatches)
            foreach (var chunk in Chunk(batch, batchSize))
                await backend.WriteRawAsync(chunk, ct);
        foreach (var batch in data.Agg5MinBatches)
            foreach (var chunk in Chunk(batch, batchSize))
                await backend.WriteAggregate5MinAsync(chunk, ct);
        foreach (var batch in data.AggHourBatches)
            foreach (var chunk in Chunk(batch, batchSize))
                await backend.WriteAggregateHourAsync(chunk, ct);
        if (backend is IHistoryBatchWriter writer)
        {
            // 同一 BatchId 重放两次：账本必须跳过第二次，且结果与普通写入一致。
            await writer.WriteRawBatchAsync(data.IdempotentBatchId, data.IdempotentRows, ct);
            await writer.WriteRawBatchAsync(data.IdempotentBatchId, data.IdempotentRows, ct);
        }
    }

    public static async Task<HistoryDualWriteReport> CompareAsync(IHistoryBackend expected, IHistoryBackend actual,
        HistoryDualWriteDataset data, CancellationToken ct = default)
    {
        var checks = new List<HistoryDualWriteCheck>();
        var tags = data.TagIds;
        var from = data.FromTs;
        var to = data.ToTs;

        await AddQueryCheck("raw.query", checks, () => expected.QueryRawAsync(tags, from, to, ct), () => actual.QueryRawAsync(tags, from, to, ct),
            series => FlattenRawSeries(series));
        await AddQueryCheck("raw.stream", checks, () => Collect(expected.ReadAsync(tags, from, to, HistoryResolution.Raw, ct)),
            () => Collect(actual.ReadAsync(tags, from, to, HistoryResolution.Raw, ct)), values => values.Select(FormatRaw).ToList());
        await AddQueryCheck("raw.window.narrow", checks, () => expected.QueryRawAsync(tags, data.BaseTs, data.BaseTs + 9 * 60_000L, ct),
            () => actual.QueryRawAsync(tags, data.BaseTs, data.BaseTs + 9 * 60_000L, ct), series => FlattenRawSeries(series));
        await AddQueryCheck("agg5.query", checks, () => expected.QueryAggregate5MinAsync(tags, from, to, ct), () => actual.QueryAggregate5MinAsync(tags, from, to, ct),
            series => FlattenAggregateSeries(series));
        await AddQueryCheck("agg5.points", checks, () => expected.QueryAggregatePointsAsync(tags, from, to, HistoryResolution.FiveMinute, ct),
            () => actual.QueryAggregatePointsAsync(tags, from, to, HistoryResolution.FiveMinute, ct), points => points.Select(FormatAggregatePoint).ToList());
        await AddQueryCheck("agg5.stream", checks, () => Collect(((IHistoryAggregateStreamReader)expected).ReadAggregatePointsAsync(tags, from, to, HistoryResolution.FiveMinute, ct)),
            () => Collect(((IHistoryAggregateStreamReader)actual).ReadAggregatePointsAsync(tags, from, to, HistoryResolution.FiveMinute, ct)), points => points.Select(FormatAggregatePoint).ToList());
        await AddQueryCheck("aggHour.query", checks, () => expected.QueryAggregateHourAsync(tags, from, to, ct), () => actual.QueryAggregateHourAsync(tags, from, to, ct),
            series => FlattenAggregateSeries(series));
        await AddQueryCheck("aggHour.points", checks, () => expected.QueryAggregatePointsAsync(tags, from, to, HistoryResolution.Hour, ct),
            () => actual.QueryAggregatePointsAsync(tags, from, to, HistoryResolution.Hour, ct), points => points.Select(FormatAggregatePoint).ToList());
        await AddQueryCheck("aggHour.stream", checks, () => Collect(((IHistoryAggregateStreamReader)expected).ReadAggregatePointsAsync(tags, from, to, HistoryResolution.Hour, ct)),
            () => Collect(((IHistoryAggregateStreamReader)actual).ReadAggregatePointsAsync(tags, from, to, HistoryResolution.Hour, ct)), points => points.Select(FormatAggregatePoint).ToList());
        await AddQueryCheck("stream.fiveMinute", checks, () => Collect(expected.ReadAsync(tags, from, to, HistoryResolution.FiveMinute, ct)),
            () => Collect(actual.ReadAsync(tags, from, to, HistoryResolution.FiveMinute, ct)), values => values.Select(FormatRaw).ToList());
        await AddQueryCheck("stream.hour", checks, () => Collect(expected.ReadAsync(tags, from, to, HistoryResolution.Hour, ct)),
            () => Collect(actual.ReadAsync(tags, from, to, HistoryResolution.Hour, ct)), values => values.Select(FormatRaw).ToList());
        await AddQueryCheck("lastBefore.mid", checks, () => expected.LastBeforeAsync(tags, data.BaseTs + 25 * 60_000L, ct),
            () => actual.LastBeforeAsync(tags, data.BaseTs + 25 * 60_000L, ct), values => values.Select(FormatRaw).OrderBy(x => x, StringComparer.Ordinal).ToList());
        await AddQueryCheck("lastBefore.first", checks, () => expected.LastBeforeAsync(tags, data.BaseTs, ct),
            () => actual.LastBeforeAsync(tags, data.BaseTs, ct), values => values.Select(FormatRaw).OrderBy(x => x, StringComparer.Ordinal).ToList());
        await AddQueryCheck("lastBefore.end", checks, () => expected.LastBeforeAsync(tags, to, ct),
            () => actual.LastBeforeAsync(tags, to, ct), values => values.Select(FormatRaw).OrderBy(x => x, StringComparer.Ordinal).ToList());
        await AddQueryCheck("aggregateSource.raw", checks, () => expected.QueryRawAggregatesAsync(from, to, ct),
            () => actual.QueryRawAggregatesAsync(from, to, ct), values => values.Select(FormatAggregateValue).ToList());
        await AddQueryCheck("aggregateSource.fiveMinute", checks, () => expected.Query5MinAggregatesAsync(from, to, ct),
            () => actual.Query5MinAggregatesAsync(from, to, ct), values => values.Select(FormatAggregateValue).ToList());

        var mismatch = checks.Count(c => !c.Ok);
        return new HistoryDualWriteReport(DateTimeOffset.UtcNow, checks, mismatch, checks.Sum(c => c.ExpectedCount), mismatch == 0 && checks.Count > 0);
    }

    private static async Task AddQueryCheck<T>(string name, List<HistoryDualWriteCheck> checks, Func<Task<IReadOnlyList<T>>> readExpected,
        Func<Task<IReadOnlyList<T>>> readActual, Func<IReadOnlyList<T>, List<string>> canonical)
    {
        IReadOnlyList<T> a, b;
        try { a = await readExpected(); } catch (Exception ex) { checks.Add(new HistoryDualWriteCheck(name, false, "读取 SQLite/期望结果异常：" + ex.Message, 0, 0, "", "")); return; }
        try { b = await readActual(); } catch (Exception ex) { checks.Add(new HistoryDualWriteCheck(name, false, "读取 PostgreSQL/实际结果异常：" + ex.Message, a.Count, 0, "", "")); return; }
        CompareLists(name, checks, canonical(a), canonical(b));
    }

    private static void CompareLists(string name, List<HistoryDualWriteCheck> checks, List<string> expected, List<string> actual)
    {
        var digestA = Digest(expected);
        var digestB = Digest(actual);
        if (expected.SequenceEqual(actual, StringComparer.Ordinal))
        {
            checks.Add(new HistoryDualWriteCheck(name, true, $"{expected.Count} 项一致", expected.Count, actual.Count, digestA, digestB));
            return;
        }
        var max = Math.Max(expected.Count, actual.Count);
        string detail = $"数量 期望={expected.Count} 实际={actual.Count}";
        for (var i = 0; i < max; i++)
        {
            var left = i < expected.Count ? expected[i] : "<missing>";
            var right = i < actual.Count ? actual[i] : "<missing>";
            if (!string.Equals(left, right, StringComparison.Ordinal))
            {
                detail = $"第 {i + 1} 项不一致（期望={Trim(left)} / 实际={Trim(right)}）；数量 期望={expected.Count} 实际={actual.Count}";
                break;
            }
        }
        checks.Add(new HistoryDualWriteCheck(name, false, detail, expected.Count, actual.Count, digestA, digestB));
    }

    private static string Trim(string value) => value.Length <= 180 ? value : value[..180] + "…";

    private static string Digest(List<string> lines)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", lines)));
        return Convert.ToHexString(hash)[..16].ToLowerInvariant();
    }

    private static string D(double value)
    {
        var rounded = Math.Round(value, 9);
        if (rounded == 0) rounded = 0;
        return rounded.ToString("0.#########", CultureInfo.InvariantCulture);
    }

    private static string FormatRaw(HistoryValue v) =>
        $"R|{v.TagId}|{v.Ts}|{D(v.Value)}|{(int)v.Quality}|{(v.Simulated ? 1 : 0)}|{v.Text ?? ""}";

    private static string FormatPoint(int tagId, HistoryPoint p) =>
        $"P|{tagId}|{p.Ts}|{D(p.Value)}|{(int)p.Quality}|{(p.Simulated ? 1 : 0)}|{p.Text ?? ""}";

    private static List<string> FlattenRawSeries(IReadOnlyList<HistorySeries> series)
    {
        var lines = new List<string>();
        foreach (var s in series.OrderBy(x => x.TagId))
            foreach (var p in s.Points)
                lines.Add(FormatPoint(s.TagId, p));
        lines.Sort(StringComparer.Ordinal);
        return lines;
    }

    private static List<string> FlattenAggregateSeries(IReadOnlyList<HistorySeries> series)
    {
        var lines = new List<string>();
        foreach (var s in series.OrderBy(x => x.TagId))
            foreach (var p in s.Points)
                lines.Add($"S|{s.TagId}|{p.Ts}|{D(p.Value)}|{(int)p.Quality}|{(p.Simulated ? 1 : 0)}|{p.Text ?? ""}");
        lines.Sort(StringComparer.Ordinal);
        return lines;
    }

    private static string FormatAggregatePoint(AggregatePoint p) =>
        $"A|{p.TagId}|{p.Ts}|{D(p.Avg)}|{D(p.Min)}|{D(p.Max)}|{p.Count}|{p.BadCount}|{p.SimulatedCount}";

    private static string FormatAggregateValue(AggregateValue v) =>
        $"V|{v.TagId}|{v.Ts}|{D(v.Avg)}|{D(v.Min)}|{D(v.Max)}|{v.Count}|{v.BadCount}|{v.SimulatedCount}";

    private static async Task<IReadOnlyList<T>> Collect<T>(IAsyncEnumerable<T> source)
    {
        var list = new List<T>();
        await foreach (var item in source.WithCancellation(CancellationToken.None)) list.Add(item);
        return list;
    }

    private static IEnumerable<IReadOnlyList<T>> Chunk<T>(IReadOnlyList<T> source, int size)
    {
        for (var offset = 0; offset < source.Count; offset += size)
            yield return source.Skip(offset).Take(size).ToArray();
    }
}
