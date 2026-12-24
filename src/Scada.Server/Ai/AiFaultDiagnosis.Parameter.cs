using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.History;
using Scada.Engine.Oee;

namespace Scada.Server.Ai;

public static partial class AiFaultDiagnosis
{
    private sealed record QualityBucketInfo(int Index, long Start, long End, List<QualityInspection> Items, int Ng, double Rate);
    private sealed record ParamPair(int Index, double X, double Y, int Samples);
    private sealed record ParamCorrelation(Tag Tag, double R, int N, int GoodSamples, int RawSamples, List<ParamPair> Pairs, int BucketSamples);

    private static bool IsNumericTag(TagDataType t) => t != TagDataType.Bool && t != TagDataType.String;

    private static async Task<AiFaultDiagnosisResult> ParameterAsync(
        AiFaultDiagnosisRequest req, AccessContext access, IServiceProvider services, CancellationToken ct)
    {
        if (req.AreaId is <= 0) return AiFaultDiagnosisResult.Fail(400, "areaId 必须大于 0");
        if (req.DeviceId is <= 0) return AiFaultDiagnosisResult.Fail(400, "deviceId 必须大于 0");
        if (req.TagIds is { Length: > 10 }) return AiFaultDiagnosisResult.Fail(400, "tagIds 一次最多指定 10 个参数测点");
        if (req.TagIds is not null && req.TagIds.Any(x => x <= 0)) return AiFaultDiagnosisResult.Fail(400, "tagIds 必须为正整数");
        var bucketMinutes = req.BucketMinutes ?? 60;
        if (bucketMinutes is < 5 or > 1440) return AiFaultDiagnosisResult.Fail(400, "bucketMinutes 取值范围为 5–1440 分钟");
        var top = Math.Clamp(req.Top ?? 5, 1, 10);

        var oee = services.GetRequiredService<OeeService>();
        var zone = oee.Zone;
        var now = ScadaTime.NowMs();
        var defaultFrom = now - 7 * DayMs;
        var (from, to, timeErr) = ResolveRange(req.From, req.To, req.Date, defaultFrom, now, zone, null, MaxParameterDays);
        if (timeErr is not null) return AiFaultDiagnosisResult.Fail(400, timeErr);
        var bucketMs = bucketMinutes * MinuteMs;
        var bucketCount = (int)((to - from + bucketMs - 1) / bucketMs);
        if (bucketCount > 400)
            return AiFaultDiagnosisResult.Fail(400, $"分桶过多（{bucketCount} 桶，最多 400 桶），请增大 bucketMinutes（当前 {bucketMinutes}）或缩短查询区间");
        var basis = $"查询窗口 {LocalTime(from, zone)} – {LocalTime(to, zone)}，按 {bucketMinutes} 分钟等宽分桶（共 {bucketCount} 桶）；" +
                    "不良 = 非 Passed 质检记录（Failed/Rework/Scrap），参数取桶内 Good 且非仿真样本的算术均值，计算 Pearson 相关系数";

        var cfgFactory = services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        var rtFactory = services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
        await using var cfg = await cfgFactory.CreateDbContextAsync(ct);
        await using var rt = await rtFactory.CreateDbContextAsync(ct);
        var b = new ReportBuilder(AiFaultDiagnosisKinds.Parameter, req.Question!, from, to, zone, now);

        if (req.AreaId is int requestedArea && !access.Has(Permission.View, requestedArea))
            return AiFaultDiagnosisResult.Fail(403, $"无权访问区域：{requestedArea}");
        var devices = await cfg.Devices.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x, ct);
        Device? explicitDevice = null;
        if (req.DeviceId is int did)
        {
            devices.TryGetValue(did, out explicitDevice);
            if (explicitDevice is null) return AiFaultDiagnosisResult.Fail(404, $"设备不存在：{did}");
            if (!access.Has(Permission.View, explicitDevice.AreaId)) return AiFaultDiagnosisResult.Fail(403, $"无权访问设备：{did}");
        }

        // ── 候选参数测点 ──────────────────────────────────────────────────────────
        var allTags = await cfg.Tags.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
        var tagById = allTags.ToDictionary(x => x.Id);
        var candidateTags = new List<Tag>();
        if (req.TagIds is { Length: > 0 })
        {
            foreach (var tid in req.TagIds.Distinct())
            {
                if (!tagById.TryGetValue(tid, out var tag)) return AiFaultDiagnosisResult.Fail(400, $"测点不存在：{tid}");
                var visibleTag = access.CanTag(Permission.View, tid)
                    || (tag.DeviceId is int td && devices.TryGetValue(td, out var tdv) && access.Has(Permission.View, tdv.AreaId))
                    || (tag.AreaId is int ta && access.Has(Permission.View, ta));
                if (!visibleTag) return AiFaultDiagnosisResult.Fail(403, $"无权访问测点：{tid}");
                if (!IsNumericTag(tag.DataType)) return AiFaultDiagnosisResult.Fail(400, $"测点 {tid}（{tag.Name}）不是数值型，无法计算参数均值");
                if (req.DeviceId is int df && tag.DeviceId != df) return AiFaultDiagnosisResult.Fail(400, $"测点 {tid} 不属于设备 {df}");
                if (req.AreaId is int af)
                {
                    var tagArea = tag.DeviceId is int tdd && devices.TryGetValue(tdd, out var tddv) ? tddv.AreaId : tag.AreaId;
                    if (tagArea != af) return AiFaultDiagnosisResult.Fail(400, $"测点 {tid} 不属于区域 {af}");
                }
                candidateTags.Add(tag);
            }
        }
        else
        {
            var pool = allTags.Where(t => IsNumericTag(t.DataType)).Where(t =>
            {
                bool visible = access.CanTag(Permission.View, t.Id)
                    || (t.DeviceId is int td && devices.TryGetValue(td, out var dv) && access.Has(Permission.View, dv.AreaId))
                    || (t.AreaId is int ta && access.Has(Permission.View, ta));
                if (!visible) return false;
                if (req.DeviceId is int df) return t.DeviceId == df;
                if (req.AreaId is int af)
                    return (t.DeviceId is int tdd && devices.TryGetValue(tdd, out var dd) && dd.AreaId == af) || (t.DeviceId is null && t.AreaId == af);
                return true;
            }).OrderBy(t => t.Id).ToList();
            if (pool.Count > 10)
            {
                b.Gap("candidate_tags_truncated", $"可见数值型参数测点共 {pool.Count} 个，默认仅分析 ID 最小的 10 个；可用 tagIds 指定要分析的参数");
                candidateTags = pool.Take(10).ToList();
            }
            else candidateTags = pool;
        }
        b.Source("过程参数测点", "config", candidateTags.Count, "Tags", "/api/tags",
            candidateTags.Count > 0
                ? "参数：" + string.Join("、", candidateTags.Select(t => $"{t.Name}({t.Id})"))
                : "没有可分析的数值型测点");

        if (candidateTags.Count == 0)
            return Insufficient(b, "当前范围内没有可用于相关性分析的数值型过程参数测点（可通过 tagIds 指定测点）。",
                "no_numeric_tags", "候选参数测点 0 个", basis);

        // ── 质检记录与不良率分桶 ──────────────────────────────────────────────────
        var qQuery = rt.QualityInspections.AsNoTracking().Where(x => x.DeletedTs == null && x.Ts >= from && x.Ts < to);
        if (req.DeviceId is int qd) qQuery = qQuery.Where(x => x.DeviceId == qd);
        if (req.AreaId is int qa) qQuery = qQuery.Where(x => x.AreaId == qa);
        var inspections = (await qQuery.OrderBy(x => x.Ts).ThenBy(x => x.Id).Take(200_000).ToListAsync(ct))
            .Where(x => access.Has(Permission.View, x.AreaId)).ToList();
        var inspectionsApi = $"/api/quality/inspections?from={from}&to={to}" + (req.DeviceId is int d0 ? $"&deviceId={d0}" : "") + (req.AreaId is int a0 ? $"&areaId={a0}" : "");
        b.Source("质检记录", "runtime", inspections.Count, "QualityInspections", inspectionsApi,
            "仅统计未删除（DeletedTs 为空）且在当前账号可见区域内的记录；不良=非 Passed（Failed/Rework/Scrap）", from, to);

        if (inspections.Count == 0)
            return Insufficient(b, "窗口内没有可见的质检记录，无法计算不良率变化，也无法判断与哪些参数有关。",
                "no_quality_inspections", "质检记录 0 条", basis);

        var ngTotal = inspections.Count(x => x.Result != QualityResult.Passed);
        var overallRate = ngTotal * 100.0 / inspections.Count;
        var qBuckets = new List<QualityBucketInfo>();
        var bucketMap = new Dictionary<int, List<QualityInspection>>();
        int BucketOf(long ts) => (int)Math.Clamp((ts - from) / bucketMs, 0, bucketCount - 1);
        foreach (var i in inspections)
        {
            var k = BucketOf(i.Ts);
            if (!bucketMap.TryGetValue(k, out var list)) bucketMap[k] = list = [];
            list.Add(i);
        }
        foreach (var kv in bucketMap.OrderBy(x => x.Key))
        {
            var ng = kv.Value.Count(x => x.Result != QualityResult.Passed);
            qBuckets.Add(new QualityBucketInfo(kv.Key, from + kv.Key * bucketMs, Math.Min(to, from + (kv.Key + 1) * bucketMs),
                kv.Value, ng, ng * 100.0 / kv.Value.Count));
        }

        static List<AiFaultDiagnosisRecordRef> CapRefs(List<AiFaultDiagnosisRecordRef> refs, out bool truncated)
        {
            truncated = refs.Count > MaxEvidenceRecords;
            return truncated ? refs.Take(MaxEvidenceRecords).ToList() : refs;
        }
        AiFaultDiagnosisRecordRef InspectionRef(QualityInspection i, string? prefix = null) => new("QualityInspection",
            i.Id.ToString(CultureInfo.InvariantCulture), i.Ts,
            $"{prefix ?? ""}质检 #{i.Id}（SN {i.Sn}，{i.Result}，{i.Product}）",
            $"/quality?focus={i.Id}", $"/api/quality/inspections?from={from}&to={to}");

        var qEv = new Dictionary<int, string>();
        foreach (var q in qBuckets)
        {
            var refs = CapRefs(q.Items.Select(i => InspectionRef(i)).ToList(), out var trunc);
            qEv[q.Index] = b.Evidence(
                $"质检桶 {q.Index}（{LocalTime(q.Start, zone)}–{LocalTime(q.End, zone)}）：检验 {q.Items.Count} 条，不良 {q.Ng} 条，不良率 {Pct(q.Rate)}。",
                "ng_rate", Math.Round(q.Rate, 4), "%", "QualityBucket", $"Q:{q.Start}", q.Start,
                $"/quality?from={q.Start}&to={q.End}", $"/api/quality/inspections?from={q.Start}&to={q.End}",
                new Dictionary<string, double> { ["total"] = q.Items.Count, ["ng"] = q.Ng, ["ngRate"] = Math.Round(q.Rate, 4) },
                refs, trunc ? $"明细仅列前 {MaxEvidenceRecords} 条" : null);
        }
        var allRefs = CapRefs(inspections.Select(i => InspectionRef(i)).ToList(), out var allTrunc);
        var evOverall = b.Evidence(
            $"窗口内共 {inspections.Count} 条质检记录，其中不良（非 Passed：Failed/Rework/Scrap）{ngTotal} 条，整体不良率 {Pct(overallRate)}；有质检记录的分桶 {qBuckets.Count} 个。",
            "ng_rate", Math.Round(overallRate, 4), "%", "QualityInspection", null, from,
            $"/quality?from={from}&to={to}", inspectionsApi,
            new Dictionary<string, double> { ["total"] = inspections.Count, ["ng"] = ngTotal, ["ngRate"] = Math.Round(overallRate, 4), ["nonEmptyBuckets"] = qBuckets.Count },
            allRefs, allTrunc ? $"明细仅列前 {MaxEvidenceRecords} 条" : null);

        if (qBuckets.Count < MinPairedBuckets)
            return Insufficient(b, $"有质检记录的分桶只有 {qBuckets.Count} 个（少于计算相关性所需的 {MinPairedBuckets} 个配对桶），数据不足，无法判断不良率变化与哪些参数有关。",
                "insufficient_quality_buckets", $"非空质检桶 {qBuckets.Count} < {MinPairedBuckets}", basis);

        var rates = qBuckets.Select(q => q.Rate).ToList();
        var meanY0 = rates.Average();
        var varY0 = rates.Sum(y => (y - meanY0) * (y - meanY0));
        if (varY0 <= 1e-18)
        {
            b.Gap("constant_ng_rate", $"窗口内各质检桶不良率恒为 {Pct(overallRate)}，没有变化可供相关性分析");
            return Insufficient(b, $"窗口内各质检桶的不良率恒为 {Pct(overallRate)}，不良率没有变化，无法计算与参数的相关性（数据不足，无法判断）。",
                "constant_ng_rate", $"各桶不良率恒定 {Pct(overallRate)}", basis);
        }

        // ── 历史采样与相关性计算 ──────────────────────────────────────────────────
        var history = services.GetRequiredService<HistoryQueryService>();
        var candidateIds = candidateTags.Select(t => t.Id).ToArray();
        IReadOnlyList<HistorySeries> seriesList;
        try
        {
            seriesList = await history.QueryRawExactAsync(candidateIds, from, to, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            b.Gap("history_query_unavailable", "读取历史原始采样失败，本次无法计算参数相关性");
            return Insufficient(b, "读取历史原始采样失败，数据不足，无法判断不良率变化与哪些参数有关。", "history_query_unavailable", "历史采样不可用", basis);
        }
        var seriesByTag = seriesList.GroupBy(s => s.TagId).ToDictionary(g => g.Key, g => g.First());

        var valid = new List<ParamCorrelation>();
        var skipped = new List<string>();
        double totalGood = 0, totalRaw = 0;
        foreach (var tag in candidateTags)
        {
            seriesByTag.TryGetValue(tag.Id, out var series);
            var rawPoints = series is null ? new List<HistoryPoint>() : series.Points;
            var points = rawPoints.Where(p => p.Quality == TagQuality.Good && !p.Simulated && double.IsFinite(p.Value)).OrderBy(p => p.Ts).ToList();
            var excluded = rawPoints.Count - points.Count;
            totalGood += points.Count; totalRaw += rawPoints.Count;
            b.Source($"测点历史：{tag.Name}", "history", rawPoints.Count, "HistoryRaw",
                $"/api/history/raw?tagIds={tag.Id}&from={from}&to={to}",
                $"Good 且非仿真样本 {points.Count} 条" + (excluded > 0 ? $"，排除非 Good/仿真样本 {excluded} 条" : ""));
            if (excluded > 0)
                b.Gap("history_quality_excluded", $"测点「{tag.Name}」({tag.Id}) 有 {excluded} 条非 Good 或仿真样本未参与计算", tagId: tag.Id);

            if (points.Count == 0)
            {
                skipped.Add($"「{tag.Name}」({tag.Id})：窗口内没有 Good 且非仿真的历史样本");
                b.Gap("no_history_samples", $"测点「{tag.Name}」({tag.Id}) 在窗口内没有 Good 且非仿真的历史样本", tagId: tag.Id);
                continue;
            }

            var sums = new Dictionary<int, (double Sum, int Count)>();
            foreach (var p in points)
            {
                var k = BucketOf(p.Ts);
                if (sums.TryGetValue(k, out var cur)) sums[k] = (cur.Sum + p.Value, cur.Count + 1);
                else sums[k] = (p.Value, 1);
            }
            var pairs = new List<ParamPair>();
            foreach (var q in qBuckets)
            {
                if (!sums.TryGetValue(q.Index, out var s) || s.Count == 0) continue;
                pairs.Add(new ParamPair(q.Index, s.Sum / s.Count, q.Rate, s.Count));
            }
            if (pairs.Count < MinPairedBuckets)
            {
                skipped.Add($"「{tag.Name}」({tag.Id})：仅有 {pairs.Count} 个配对桶（少于 {MinPairedBuckets} 个）");
                b.Gap("insufficient_paired_buckets", $"测点「{tag.Name}」({tag.Id}) 与质检分桶仅有 {pairs.Count} 个配对桶（需要至少 {MinPairedBuckets} 个）", tagId: tag.Id);
                continue;
            }
            var meanX = pairs.Average(p => p.X);
            var meanY = pairs.Average(p => p.Y);
            var cov = pairs.Sum(p => (p.X - meanX) * (p.Y - meanY));
            var varX = pairs.Sum(p => (p.X - meanX) * (p.X - meanX));
            var varY = pairs.Sum(p => (p.Y - meanY) * (p.Y - meanY));
            if (varX <= 1e-18 || varY <= 1e-18)
            {
                skipped.Add($"「{tag.Name}」({tag.Id})：配对桶内参数均值或不良率无变化，无法计算相关系数");
                b.Gap("constant_series", $"测点「{tag.Name}」({tag.Id}) 与不良率在 {pairs.Count} 个配对桶内至少一方无变化，Pearson 相关系数无定义", tagId: tag.Id);
                continue;
            }
            var r = Math.Clamp(cov / Math.Sqrt(varX * varY), -1, 1);
            valid.Add(new ParamCorrelation(tag, Math.Round(r, 4), pairs.Count, points.Count, rawPoints.Count, pairs, sums.Values.Sum(x => x.Count)));
        }

        if (valid.Count == 0)
        {
            var detail = skipped.Count > 0 ? string.Join("；", skipped.Take(5)) : "没有可用参数";
            return Insufficient(b, $"没有可计算相关系数的参数（{detail}），数据不足，无法判断不良率变化与哪些参数有关。",
                "no_valid_correlations", detail, basis);
        }

        valid = valid.OrderByDescending(x => Math.Abs(x.R)).ThenBy(x => x.Tag.Id).ToList();
        var corrEv = new Dictionary<int, string>();
        foreach (var c in valid)
        {
            var abs = Math.Abs(c.R);
            var strength = abs >= 0.7 ? "强" : abs >= 0.4 ? "中等" : "弱";
            var dir = c.R >= 0 ? "正" : "负";
            var recs = c.Pairs.Select(p => new AiFaultDiagnosisRecordRef("QualityBucket",
                $"Q:{qBuckets.First(q => q.Index == p.Index).Start}", qBuckets.First(q => q.Index == p.Index).Start,
                $"质量桶 {p.Index}（不良率 {Pct(p.Y)}）",
                $"/quality?from={qBuckets.First(q => q.Index == p.Index).Start}&to={qBuckets.First(q => q.Index == p.Index).End}", "")).ToList();
            recs.AddRange(c.Pairs.Select(p => new AiFaultDiagnosisRecordRef("HistorySampleBucket",
                $"H:{c.Tag.Id}:{p.Index}", qBuckets.First(q => q.Index == p.Index).Start,
                $"参数「{c.Tag.Name}」桶 {p.Index} 均值 {Num2(p.X)}（{p.Samples} 个样本）",
                $"/trends?tagIds={c.Tag.Id}&from={from}&to={to}", $"/api/history/raw?tagIds={c.Tag.Id}&from={from}&to={to}")));
            var truncated = recs.Count > MaxEvidenceRecords;
            if (truncated) recs = recs.Take(MaxEvidenceRecords).ToList();
            corrEv[c.Tag.Id] = b.Evidence(
                $"参数「{c.Tag.Name}」({c.Tag.Id}) 的桶均值与不良率的 Pearson 相关系数 r = {c.R.ToString("0.0000", CultureInfo.InvariantCulture)}（n = {c.N} 个配对桶，桶宽 {bucketMinutes} 分钟，{strength}{dir}相关；参数 Good 样本 {c.GoodSamples} 条，排除 {c.RawSamples - c.GoodSamples} 条）。",
                "pearson_r", c.R, "r", "HistorySeries", c.Tag.Id.ToString(CultureInfo.InvariantCulture), from,
                $"/trends?tagIds={c.Tag.Id}&from={from}&to={to}", $"/api/history/raw?tagIds={c.Tag.Id}&from={from}&to={to}",
                new Dictionary<string, double>
                {
                    ["r"] = c.R, ["absR"] = Math.Round(Math.Abs(c.R), 4), ["pairedBuckets"] = c.N,
                    ["goodSamples"] = c.GoodSamples, ["excludedSamples"] = c.RawSamples - c.GoodSamples,
                    ["bucketMinutes"] = bucketMinutes, ["overallNgRate"] = Math.Round(overallRate, 4)
                }, recs, truncated ? $"桶明细仅列前 {MaxEvidenceRecords} 条" : null);
        }

        // 相关性最强参数的逐桶配对证据，便于直接核对 r 的计算输入。
        var topParam = valid[0];
        var topBucketEvs = new List<string>();
        foreach (var p in topParam.Pairs.Take(120))
        {
            var q = qBuckets.First(x => x.Index == p.Index);
            var qPoints = seriesByTag[topParam.Tag.Id].Points
                .Where(x => x.Quality == TagQuality.Good && !x.Simulated && double.IsFinite(x.Value) && BucketOf(x.Ts) == p.Index)
                .OrderBy(x => x.Ts).ToList();
            var recs = new List<AiFaultDiagnosisRecordRef>();
            recs.AddRange(q.Items.Take(30).Select(i => new AiFaultDiagnosisRecordRef("QualityInspection", i.Id.ToString(CultureInfo.InvariantCulture), i.Ts,
                $"质检 #{i.Id}（{i.Result}）", $"/quality?focus={i.Id}", $"/api/quality/inspections?from={q.Start}&to={q.End}")));
            recs.AddRange(qPoints.Take(30).Select(x => new AiFaultDiagnosisRecordRef("HistorySample", $"{topParam.Tag.Id}@{x.Ts}", x.Ts,
                $"参数「{topParam.Tag.Name}」样本 {Num2(x.Value)}", $"/trends?tagIds={topParam.Tag.Id}&from={q.Start}&to={q.End}", $"/api/history/raw?tagIds={topParam.Tag.Id}&from={q.Start}&to={q.End}")));
            if (recs.Count > MaxEvidenceRecords) recs = recs.Take(MaxEvidenceRecords).ToList();
            topBucketEvs.Add(b.Evidence(
                $"配对桶 {p.Index}（{LocalTime(q.Start, zone)}–{LocalTime(q.End, zone)}）：质检 {q.Items.Count} 条、不良 {q.Ng} 条（不良率 {Pct(p.Y)}）；参数「{topParam.Tag.Name}」Good 样本 {p.Samples} 条、均值 {Num2(p.X)}；配对点 (x={Num2(p.X)}, y={Pct(p.Y)})。",
                "paired_bucket_point", Math.Round(p.X, 4), topParam.Tag.Unit ?? "参数值", "HistorySample", $"{topParam.Tag.Id}:{q.Start}", q.Start,
                $"/trends?tagIds={topParam.Tag.Id}&from={q.Start}&to={q.End}", $"/api/history/raw?tagIds={topParam.Tag.Id}&from={q.Start}&to={q.End}",
                new Dictionary<string, double>
                {
                    ["paramAvg"] = Math.Round(p.X, 4), ["ngRate"] = Math.Round(p.Y, 4),
                    ["qualityTotal"] = q.Items.Count, ["qualityNg"] = q.Ng, ["paramSamples"] = p.Samples
                }, recs));
        }

        // ── 发现的问题 ────────────────────────────────────────────────────────────
        string StrengthOf(double r) => Math.Abs(r) >= 0.7 ? "强" : Math.Abs(r) >= 0.4 ? "中等" : "弱";
        string DirOf(double r) => r >= 0 ? "正" : "负";
        var topAbs = Math.Abs(topParam.R);
        b.Finding("parameter_correlation", topAbs >= 0.7 ? "warning" : "info",
            $"与不良率变化相关性最强的参数：{topParam.Tag.Name}（r = {topParam.R.ToString("0.000", CultureInfo.InvariantCulture)}，n = {topParam.N}）",
            $"在 {bucketMinutes} 分钟分桶下，{valid.Count} 个可评估参数中「{topParam.Tag.Name}」({topParam.Tag.Id}) 的桶均值与不良率（非 Passed 检验）的 Pearson r = {topParam.R.ToString("0.0000", CultureInfo.InvariantCulture)}（{StrengthOf(topParam.R)}{DirOf(topParam.R)}相关，n = {topParam.N} 个配对桶）；窗口整体不良率 {Pct(overallRate)}。",
            evOverall, corrEv[topParam.Tag.Id]);
        if (valid.Count > 1)
            b.Finding("parameter_ranking", "info", $"参数相关性排名（按 |r| 降序，前 {Math.Min(top, valid.Count)}）",
                string.Join("；", valid.Take(top).Select(c => $"「{c.Tag.Name}」r = {c.R.ToString("0.0000", CultureInfo.InvariantCulture)}（{StrengthOf(c.R)}{DirOf(c.R)}相关，n={c.N}）")),
                valid.Take(top).Select(c => corrEv[c.Tag.Id]).ToArray());
        if (topAbs < 0.4)
            b.Finding("weak_correlation", "info", "未发现中等及以上相关性的参数",
                $"所有可评估参数的 |r| 均小于 0.4（最大为「{topParam.Tag.Name}」r = {topParam.R.ToString("0.0000", CultureInfo.InvariantCulture)}），当前数据不足以将不良率变化归因于这些参数。",
                [evOverall, corrEv[topParam.Tag.Id]]);
        if (skipped.Count > 0)
            b.Finding("parameter_skipped", "info", "部分参数未参与相关性计算", string.Join("；", skipped.Take(5)) + (skipped.Count > 5 ? $" 等 {skipped.Count} 个" : ""), evOverall);

        // ── 可能原因及排序 ────────────────────────────────────────────────────────
        foreach (var c in valid.Take(Math.Clamp(req.Top ?? 5, 1, 10)))
        {
            var abs = Math.Abs(c.R);
            var strength = StrengthOf(c.R);
            b.Cause($"参数「{c.Tag.Name}」({c.Tag.Id}) 与不良率呈{strength}{DirOf(c.R)}相关",
                $"Pearson r = {c.R.ToString("0.0000", CultureInfo.InvariantCulture)}，n = {c.N} 个配对桶（桶宽 {bucketMinutes} 分钟，不良率与非 Passed 质检记录一致）；排序依据：|r| 降序、测点 ID 升序。相关强度阈值：|r|≥0.7 强、≥0.4 中等、其余弱。",
                abs >= 0.7 ? "medium" : "low", [corrEv[c.Tag.Id], evOverall],
                "Pearson 相关仅反映桶级线性关联，不代表因果关系；需排除班次、产品换型、原料批次等混杂因素，并通过受控调整验证。");
        }

        b.Confirm("排除混杂因素", "班次、产品/批次切换、设备状态变化等都可能同时影响参数与不良率；相关性结果不等于参数导致了不良。", [evOverall, corrEv[topParam.Tag.Id]], "/quality");
        b.Confirm("核对分桶口径与数据完整性", $"不良定义为非 Passed（Failed/Rework/Scrap），参数取 Good 且非仿真样本的桶均值，桶宽 {bucketMinutes} 分钟；请确认质检记录无漏检、时间无偏差。", [evOverall], "/quality");
        if (totalRaw > totalGood)
            b.Confirm("已排除非 Good/仿真历史样本", $"候选参数共读取 {Num(totalRaw)} 条原始历史样本，其中 {Num(totalGood)} 条为 Good 且非仿真样本参与计算，{Num(totalRaw - totalGood)} 条被排除。", [evOverall], "/trends");
        if (skipped.Count > 0)
            b.Confirm("部分参数未参与计算", string.Join("；", skipped.Take(5)) + (skipped.Count > 5 ? $" 等 {skipped.Count} 个" : ""), [evOverall], "/trends");

        b.Step($"核对相关性最强参数「{topParam.Tag.Name}」的历史曲线与质检不良记录时间是否对齐", "确认配对桶均值与不良率计算输入正确，排除时间错位或异常点", [corrEv[topParam.Tag.Id]], topParam.Tag.Name);
        b.Step($"在「{topParam.Tag.Name}」波动较大的时段检查工艺设定、设备状态与操作记录", "判断参数变化是否先于不良率变化，并排除混料/换型等混杂因素", topBucketEvs.Take(3).Append(corrEv[topParam.Tag.Id]).ToArray(), topParam.Tag.Name);
        b.Step("对候选参数做受控验证（在安全前提下小幅调整或分区对比）", "验证统计相关是否具有因果性，避免仅凭相关性调整工艺", [corrEv[topParam.Tag.Id]], topParam.Tag.Name);
        if (skipped.Count > 0)
            b.Step("为未参与计算的参数补充采样/历史归档或增大分桶后重查", "让更多参数达到至少 6 个配对桶的要求", [evOverall], "历史采样");

        b.Link("质检记录", $"/quality?from={from}&to={to}", inspectionsApi);
        b.Link($"参数趋势：{topParam.Tag.Name}", $"/trends?tagIds={topParam.Tag.Id}&from={from}&to={to}", $"/api/history/raw?tagIds={topParam.Tag.Id}&from={from}&to={to}");

        var summary = $"窗口内质检 {inspections.Count} 条、不良率 {Pct(overallRate)}；在 {valid.Count} 个可评估参数中，与不良率变化相关性最强的是「{topParam.Tag.Name}」({topParam.Tag.Id})：Pearson r = {topParam.R.ToString("0.0000", CultureInfo.InvariantCulture)}（n = {topParam.N} 个配对桶，{StrengthOf(topParam.R)}{DirOf(topParam.R)}相关）。" +
                      (topAbs < 0.4 ? "相关性较弱，不足以将不良率变化归因于这些参数。" : "相关性仅表示统计关联，需结合现场验证。") +
                      $"数字可在证据（{evOverall},{corrEv[topParam.Tag.Id]}）中核对。";
        var verdict = skipped.Count > 0 || b.Gaps.Count > 0 ? "partial" : "answered";
        return AiFaultDiagnosisResult.Ok(b.Build(verdict, true, summary, basis));
    }
}