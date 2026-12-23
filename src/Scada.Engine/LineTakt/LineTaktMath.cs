using System.Globalization;

namespace Scada.Engine.LineTakt;

/// <summary>
/// 生产节拍瓶颈分析纯计算引擎。只消费已观测的工站节拍样本，不读库、不写 PLC、不插值。
/// 核心口径：
/// 1) 时间守恒：CycleMs = Machine + RepeatAction + ManualWait + Starved + Blocked + Unattributed；
/// 2) 有效占用 = 总节拍 - 上游缺料 - 下游堵塞（被动等待不属于本工站约束）；
/// 3) 稳态串行产线约束 = max(有效占用)，人工等待与异常重复动作计入本工站占用；
/// 4) 产能收益全部为 simulation-estimate，受标准节拍决定的理论上限钳制，不冒充实际收益。
/// </summary>
public static class LineTaktMath
{
    private const double MsPerHour = 3_600_000.0;

    /// <summary>
    /// 在线与离线分析共用的唯一入口：先按闭区间 [from, to] 过滤（缺省端点按窗口内样本最小/最大时间戳补齐），
    /// 再识别并去除重复样本（同一工站同一时间戳只保留最后出现的一条），最后做无效样本剔除与统计。
    /// </summary>
    public static LineTaktReport Analyze(
        IReadOnlyList<StationDefinition> definitions,
        IReadOnlyList<StationCycleSample> samples,
        long? from,
        long? to,
        long generatedTs,
        LineTaktOptions options)
    {
        ValidateRange(from, to);
        var window = FilterByRange(samples, from, to);
        var fallbackFrom = to is long givenTo && givenTo < generatedTs ? givenTo : generatedTs;
        var effFrom = from ?? (window.Length > 0 ? window.Min(s => s.Ts) : fallbackFrom);
        var effTo = to ?? (window.Length > 0 ? window.Max(s => s.Ts) : Math.Max(effFrom, generatedTs));
        // 补齐缺省端点后再按闭区间过滤一次，保证 from/to 明确时窗口外样本绝不参与统计。
        window = FilterByRange(window, effFrom, effTo);

        var normalized = NormalizeDuplicates(window, options);
        var usable = normalized.Samples.Where(s => s.IsUsable).ToArray();
        var rejected = normalized.Samples.Length - usable.Length;

        var stations = definitions.Where(d => d.Enabled).OrderBy(d => d.Sequence).ToArray();
        var byStation = usable.GroupBy(s => s.StationId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key,
                g => g.OrderBy(s => s.Ts).TakeLast(Math.Max(1, options.MaxSamplesPerStation)).ToArray(),
                StringComparer.Ordinal);

        var stats = stations.Select(s => ComputeStats(s,
            byStation.GetValueOrDefault(s.Id) ?? [],
            normalized.DuplicatesByStation.GetValueOrDefault(s.Id),
            options)).ToArray();
        var bottleneck = AssessBottleneck(stats, options);
        var capacity = SimulateCapacity(stats, bottleneck, options);
        var recommendations = BuildRecommendations(stats, bottleneck, capacity, options);
        var dataGaps = BuildDataGaps(stats, rejected, normalized);
        var withData = stats.Where(s => s.SampleCount > 0).ToArray();
        if (withData.Length > 0)
        {
            var effective = withData.Max(s => s.MeanOccupiedCycleMs);
            var standardMax = stats.Max(s => s.StandardCycleMs);
            if (standardMax >= effective)
                dataGaps = [.. dataGaps,
                    $"标准节拍上限 {F(standardMax)}ms 不低于实测最大有效占用 {F(effective)}ms，理论产能提升空间为 0，请复核标准节拍是否包含被动等待"];
        }

        return new LineTaktReport(
            effFrom, effTo, generatedTs, true, stations, stats, bottleneck, capacity, recommendations, dataGaps,
            "节拍与分解耗时全部沿用原始样本时间戳差值；不插值、不补齐、不重采样。时间范围按闭区间 [from, to] 过滤，在线与离线共用同一过滤与去重口径；同一工站同一时间戳的重复样本只保留最后一条并计入重复样本数。未采集的分量标记为 null 并列入缺口，不假定为 0；所有产能收益均为仿真估算，不是现场实际收益。",
            usable.Length, rejected,
            normalized.DuplicateSamples, normalized.ConflictingGroups, normalized.Groups);
    }

    /// <summary>时间范围校验：from 晚于 to 直接拒绝，避免在线/离线一方静默返回空结果。</summary>
    public static void ValidateRange(long? from, long? to)
    {
        if (from is long f && to is long t && f > t)
            throw new ArgumentException("开始时间不能晚于结束时间", nameof(from));
    }

    /// <summary>共享时间范围过滤：闭区间 [from, to]，端点缺省表示该侧不限。</summary>
    public static StationCycleSample[] FilterByRange(IReadOnlyList<StationCycleSample> samples, long? from, long? to)
    {
        if (from is null && to is null) return samples.ToArray();
        return samples.Where(s =>
            (from is null || s.Ts >= from.Value) &&
            (to is null || s.Ts <= to.Value)).ToArray();
    }

    private sealed record DuplicateNormalization(
        StationCycleSample[] Samples,
        int DuplicateSamples,
        int ConflictingGroups,
        int GroupCount,
        IReadOnlyList<LineTaktDuplicateGroup> Groups,
        Dictionary<string, int> DuplicatesByStation);

    /// <summary>
    /// 重复节拍样本识别：同一 (StationId, Ts) 视为同一样本；完全相同的多余记录按重复跳过，
    /// 内容不一致时按“后出现覆盖先出现”保留最后一条并标记冲突。不依赖输入顺序以外的任何状态，保证在线/离线一致。
    /// </summary>
    private static DuplicateNormalization NormalizeDuplicates(IReadOnlyList<StationCycleSample> window, LineTaktOptions options)
    {
        var order = new List<(string StationId, long Ts)>();
        var latest = new Dictionary<(string StationId, long Ts), StationCycleSample>();
        var counts = new Dictionary<(string StationId, long Ts), int>();
        var conflicting = new HashSet<(string StationId, long Ts)>();
        var conflictCycles = new Dictionary<(string StationId, long Ts), List<double>>();

        foreach (var s in window)
        {
            var key = (s.StationId ?? "", s.Ts);
            if (latest.TryGetValue(key, out var prev))
            {
                counts[key]++;
                if (!Equals(prev, s))
                {
                    if (conflicting.Add(key))
                        conflictCycles[key] = [prev.CycleMs, s.CycleMs];
                    else
                    {
                        var list = conflictCycles[key];
                        if (!list.Any(c => c.Equals(s.CycleMs))) list.Add(s.CycleMs);
                    }
                }
                latest[key] = s;
            }
            else
            {
                order.Add(key);
                latest[key] = s;
                counts[key] = 1;
            }
        }

        var unique = new StationCycleSample[order.Count];
        var dupByStation = new Dictionary<string, int>(StringComparer.Ordinal);
        var groups = new List<LineTaktDuplicateGroup>();
        var duplicateSamples = 0;
        var conflictingGroups = 0;
        var groupCount = 0;
        var maxGroups = Math.Max(0, options.MaxDuplicateGroups);

        for (var i = 0; i < order.Count; i++)
        {
            var key = order[i];
            var sample = latest[key];
            unique[i] = sample;
            var count = counts[key];
            if (count <= 1) continue;

            var extra = count - 1;
            duplicateSamples += extra;
            dupByStation[key.StationId] = dupByStation.GetValueOrDefault(key.StationId) + extra;
            var isConflict = conflicting.Contains(key);
            if (isConflict) conflictingGroups++;
            groupCount++;
            if (groups.Count < maxGroups)
                groups.Add(new LineTaktDuplicateGroup(key.StationId, key.Ts, count, sample.CycleMs,
                    isConflict, isConflict ? conflictCycles[key] : []));
        }

        return new DuplicateNormalization(unique, duplicateSamples, conflictingGroups, groupCount, groups, dupByStation);
    }

    private static StationCycleStats ComputeStats(
        StationDefinition def, IReadOnlyList<StationCycleSample> window, int duplicateSamples, LineTaktOptions options)
    {
        var n = window.Count;
        var cycles = window.Select(x => x.CycleMs).OrderBy(x => x).ToArray();
        var occupied = window.Select(x => x.OccupiedCycleMs).Where(x => x.HasValue).Select(x => x!.Value).ToArray();
        var meanCycle = n > 0 ? cycles.Average() : 0;
        var p95 = Percentile(cycles, 0.95);
        var p99 = Percentile(cycles, 0.99);
        var p50 = Percentile(cycles, 0.50);
        var stdDev = n > 1 ? Math.Sqrt(cycles.Sum(x => (x - meanCycle) * (x - meanCycle)) / (n - 1)) : 0;

        var machine = MeanOrNull(window, x => x.MachineMs);
        var starved = MeanOrNull(window, x => x.StarvedMs);
        var blocked = MeanOrNull(window, x => x.BlockedMs);
        var manual = MeanOrNull(window, x => x.ManualWaitMs);
        var repeatMs = MeanOrNull(window, x => x.RepeatActionMs);
        var unattributed = MeanOrNull(window, x => x.UnattributedMs);
        var repeatRate = MeanOrNull(window, x => x.RepeatActionCount is int c ? (double?)c : null);
        var passive = StationCycleSample.Merge(starved, blocked);

        // 无任何分解数据时回退为总节拍，并明确标记 Basis=NoDecomposition，避免假装已识别等待。
        var decomposition = starved is not null && blocked is not null;
        var meanOccupied = decomposition && occupied.Length > 0 ? occupied.Average() : meanCycle;
        var passiveRatio = decomposition && meanCycle > 0 ? passive!.Value / meanCycle : (double?)null;
        var manualRatio = manual is not null && meanCycle > 0 ? manual.Value / meanCycle : (double?)null;
        var utilization = meanCycle > 0 ? Math.Min(1, meanOccupied / meanCycle) : 0;
        var p95Excess = def.StandardCycleMs > 0 ? (p95 - def.StandardCycleMs) / def.StandardCycleMs : 0;
        var trend = occupied.Length >= options.MinSamplesForTrend
            ? ComputeSlopePer100(occupied)
            : (double?)null;

        var gaps = new List<string>();
        if (machine is null) gaps.Add("设备自身动作时间未分解");
        if (starved is null) gaps.Add("上游缺料时间未分解");
        if (blocked is null) gaps.Add("下游堵塞时间未分解");
        if (manual is null) gaps.Add("人工等待时间未分解");
        if (repeatMs is null || repeatRate is null) gaps.Add("异常重复动作未统计");
        if (unattributed is not null && Math.Abs(unattributed.Value) > 1)
            gaps.Add($"时间守恒残差 {unattributed.Value:F0}ms（分解项之和与总节拍不一致）");

        var basis = starved is not null && blocked is not null && machine is not null && manual is not null && repeatMs is not null
            ? StationCycleStats.BasisObserved
            : starved is not null && blocked is not null
                ? StationCycleStats.BasisPartial
                : StationCycleStats.BasisNoDecomposition;

        var evidences = new List<string>();
        if (n > 0)
        {
            evidences.Add($"均值 {F(meanCycle)}ms / P95 {F(p95)}ms / P99 {F(p99)}ms，样本 {n} 件");
            if (decomposition) evidences.Add($"有效占用 {F(meanOccupied)}ms，被动等待 {F(passive!.Value)}ms（{passiveRatio!.Value * 100:F1}%）");
            if (manual is not null) evidences.Add($"人工等待 {F(manual.Value)}ms（{manualRatio!.Value * 100:F1}%）");
            if (repeatMs is not null && repeatMs.Value > 0)
                evidences.Add($"异常重复动作 {repeatRate?.ToString("0.00") ?? "—"} 次/件，额外 {F(repeatMs.Value)}ms");
        }
        else evidences.Add("无可用节拍样本");

        var judgement = Classify(def, n, meanOccupied, meanCycle, p95,
            passiveRatio, starved, blocked, manualRatio, repeatMs, options);

        return new StationCycleStats(
            def.Id, def.Name, def.Sequence, n, def.StandardCycleMs, def.TargetCycleMs,
            meanCycle, p50, p95, p99, n > 0 ? cycles[0] : 0, n > 0 ? cycles[^1] : 0, stdDev,
            meanOccupied, machine, starved, blocked, manual, repeatMs, unattributed,
            repeatRate, passiveRatio, manualRatio, utilization, p95Excess, trend,
            judgement, basis, gaps, evidences, duplicateSamples);
    }

    private static string Classify(
        StationDefinition def, int n, double occupied, double meanCycle, double p95,
        double? passiveRatio, double? starved, double? blocked, double? manualRatio, double? repeatMs, LineTaktOptions options)
    {
        if (n == 0) return StationCycleStats.JudgementInsufficientData;
        if (passiveRatio is double pr && pr >= options.PassiveWaitRatio)
            return (starved ?? 0) >= (blocked ?? 0)
                ? StationCycleStats.JudgementWaitingUpstream
                : StationCycleStats.JudgementWaitingDownstream;
        if (manualRatio is double mr && mr >= options.ManualWaitRatio)
            return StationCycleStats.JudgementManualWait;
        if (repeatMs is double rm && rm > 0 && meanCycle > 0 && rm / meanCycle >= 0.05)
            return StationCycleStats.JudgementRepeatAction;
        if (def.StandardCycleMs > 0 && p95 > def.StandardCycleMs * (1 + options.P95WarningRatio))
            return StationCycleStats.JudgementVariance;
        return StationCycleStats.JudgementNormal;
    }

    private static BottleneckAssessment AssessBottleneck(
        IReadOnlyList<StationCycleStats> stats, LineTaktOptions options)
    {
        var withData = stats.Where(s => s.SampleCount > 0).ToArray();
        if (withData.Length == 0)
            return new BottleneckAssessment(null, null, null, null, null, [], "no-samples", "insufficient-data",
                "无可用节拍样本，不能判定瓶颈", null, null, [], []);

        var constraint = withData.MaxBy(s => s.MeanOccupiedCycleMs)!;
        var rawMax = withData.MaxBy(s => s.MeanCycleMs)!;
        var p95Max = withData.MaxBy(s => s.P95CycleMs)!;
        var candidates = withData
            .Where(s => constraint.MeanOccupiedCycleMs - s.MeanOccupiedCycleMs <=
                        Math.Max(1, constraint.MeanOccupiedCycleMs * options.BottleneckTieRatio))
            .OrderBy(s => s.Sequence).Select(s => s.StationId).ToArray();

        var fullyDecomposed = withData.All(s => s.Basis == StationCycleStats.BasisObserved);
        var partiallyDecomposed = withData.All(s => s.Basis != StationCycleStats.BasisNoDecomposition);
        var confidence = fullyDecomposed ? "observed-full"
            : partiallyDecomposed ? "partial-decomposition" : "no-decomposition";

        var next = withData
            .Where(s => s.StationId != constraint.StationId)
            .OrderByDescending(s => s.MeanOccupiedCycleMs).FirstOrDefault();
        var basis = partiallyDecomposed ? "effective-cycle-primary" : "raw-cycle-fallback";
        var explain = partiallyDecomposed
            ? $"约束工站 {constraint.Name} 有效占用 {F(constraint.MeanOccupiedCycleMs)}ms（已剔除上游缺料与下游堵塞），决定稳态产线节拍；原始平均节拍最大为 {rawMax.Name} {F(rawMax.MeanCycleMs)}ms，P95 最大为 {p95Max.Name} {F(p95Max.P95CycleMs)}ms。"
            : $"缺少完整的被动等待分解，无法严格区分自身占用与等待；暂按原始平均节拍判定 {rawMax.Name} 为约束候选（{F(rawMax.MeanCycleMs)}ms），此结论置信度低，需补齐分解后复核。";

        var starved = BuildWaitAttributions(withData, "starved", constraint, options);
        var blocked = BuildWaitAttributions(withData, "blocked", constraint, options);

        return new BottleneckAssessment(
            partiallyDecomposed ? constraint.StationId : rawMax.StationId,
            partiallyDecomposed ? constraint.Name : rawMax.Name,
            partiallyDecomposed ? constraint.MeanOccupiedCycleMs : rawMax.MeanCycleMs,
            rawMax.StationId, p95Max.StationId, candidates,
            basis, confidence, explain,
            next?.StationId, next?.Name, starved, blocked);
    }

    private static IReadOnlyList<WaitAttribution> BuildWaitAttributions(
        IReadOnlyList<StationCycleStats> stats, string kind, StationCycleStats constraint, LineTaktOptions options)
    {
        var waiting = stats.Where(s => (kind == "starved" ? s.MeanStarvedMs : s.MeanBlockedMs) is double v && v > 0).ToArray();
        if (waiting.Length == 0) return [];
        var total = waiting.Sum(s => (kind == "starved" ? s.MeanStarvedMs : s.MeanBlockedMs)!.Value);
        var result = new List<WaitAttribution>();
        foreach (var s in waiting)
        {
            var wait = (kind == "starved" ? s.MeanStarvedMs : s.MeanBlockedMs)!.Value;
            var upstream = kind == "starved"
                ? stats.Where(x => x.Sequence < s.Sequence).OrderByDescending(x => x.MeanOccupiedCycleMs).FirstOrDefault()
                : stats.Where(x => x.Sequence > s.Sequence).OrderByDescending(x => x.MeanOccupiedCycleMs).FirstOrDefault();
            var likely = kind == "starved"
                ? (stats.FirstOrDefault(x => x.StationId == constraint.StationId && x.Sequence < s.Sequence) ?? upstream)
                : (stats.FirstOrDefault(x => x.StationId == constraint.StationId && x.Sequence > s.Sequence) ?? upstream)
                  ?? stats.FirstOrDefault(x => kind == "starved" ? x.Sequence == s.Sequence - 1 : x.Sequence == s.Sequence + 1);
            var shareOfCycle = s.MeanCycleMs > 0 ? wait / s.MeanCycleMs : 0;
            var evidence = kind == "starved"
                ? $"{s.Name} 上游缺料 {F(wait)}ms，占本工站节拍 {shareOfCycle * 100:F1}%；上游有效占用最大工站为 {likely?.Name ?? "未知"} {F(likely?.MeanOccupiedCycleMs ?? 0)}ms"
                : $"{s.Name} 下游堵塞 {F(wait)}ms，占本工站节拍 {shareOfCycle * 100:F1}%；下游有效占用最大工站为 {likely?.Name ?? "未知"} {F(likely?.MeanOccupiedCycleMs ?? 0)}ms";
            result.Add(new WaitAttribution(
                s.StationId, s.Name, s.Sequence, wait, total > 0 ? wait / total : 0, shareOfCycle,
                likely?.StationId ?? "", likely?.Name ?? "未知", LineTaktStatsBasis.Derived, evidence));
        }
        return result.OrderByDescending(x => x.MeanWaitMs).ToArray();
    }

    private static CapacitySimulation SimulateCapacity(
        IReadOnlyList<StationCycleStats> stats, BottleneckAssessment bottleneck, LineTaktOptions options)
    {
        var withData = stats.Where(s => s.SampleCount > 0).ToArray();
        if (withData.Length == 0)
            return new CapacitySimulation(null, null, null, null, null, [], LineTaktReport.EstimateIsSimulation,
                "无可用节拍样本，不能估算产能", [], []);

        var observedCycle = withData.Max(s => s.MeanCycleMs);
        var effectiveCycle = withData.Max(s => s.MeanOccupiedCycleMs);
        var standardBound = Math.Max(1, stats.Max(s => s.StandardCycleMs));
        var baselineUpH = MsPerHour / Math.Max(1, effectiveCycle);
        // 理论上限不得低于当前估算产能：标准节拍口径偏松（含等待）时提升空间为 0，而不是出现负空间。
        var theoreticalUpH = Math.Max(baselineUpH, MsPerHour / standardBound);
        var upperBoundPct = Math.Max(0, (theoreticalUpH - baselineUpH) / baselineUpH * 100);

        var scenarios = new List<CapacityScenario>();
        var baseOccupied = withData.ToDictionary(s => s.StationId, s => s.MeanOccupiedCycleMs, StringComparer.Ordinal);

        // 情景 1：消除异常重复动作（只削减可观测的重复动作额外耗时）
        var repeatEvidence = withData.Where(s => s.MeanRepeatActionMs is > 0).ToArray();
        if (repeatEvidence.Length > 0)
            scenarios.Add(BuildScenario("eliminate-repeat-action", "消除异常重复动作",
                "假设通过维修/调校消除已观测到的异常重复动作额外耗时，其他条件不变。",
                ["仅消除实测重复动作耗时", "需求稳定、无换型与质量损失", "稳态串行流、无新增瓶颈"],
                repeatEvidence.Select(s => s.StationId).ToArray(),
                baseOccupied, withData, stats, bottleneck, baselineUpH, theoreticalUpH, upperBoundPct,
                id => repeatEvidence.Any(s => s.StationId == id)
                    ? Math.Max(0, baseOccupied[id] - (repeatEvidence.First(s => s.StationId == id).MeanRepeatActionMs ?? 0))
                    : baseOccupied[id]));

        // 情景 2：约束工站稳定到标准节拍（仅当约束工站有效占用高于标准）
        if (bottleneck.ConstraintStationId is string cid &&
            baseOccupied.TryGetValue(cid, out var cOcc) &&
            withData.First(s => s.StationId == cid).StandardCycleMs < cOcc)
        {
            scenarios.Add(BuildScenario("constraint-to-standard", "约束工站改善至标准节拍",
                "假设对当前约束工站做专项改善，使其有效占用回到标准节拍；其他工站保持不变。",
                ["约束工站可稳定达到设计标准节拍", "上游持续供料、下游不堵塞", "不改动其他工站"],
                [cid], baseOccupied, withData, stats, bottleneck, baselineUpH, theoreticalUpH, upperBoundPct,
                id => id == cid ? Math.Min(baseOccupied[id], withData.First(s => s.StationId == id).StandardCycleMs) : baseOccupied[id]));
        }

        // 情景 3：约束工站达到客户配置的改善目标节拍
        var targetStation = withData.FirstOrDefault(s =>
            s.TargetCycleMs is double t && t > 0 && t < s.MeanOccupiedCycleMs &&
            (bottleneck.ConstraintStationId == s.StationId || bottleneck.CandidateStationIds.Contains(s.StationId)));
        if (targetStation is not null && targetStation.TargetCycleMs is double target)
        {
            var tid = targetStation.StationId;
            scenarios.Add(BuildScenario("constraint-to-target", "达到配置的目标节拍",
                $"假设 {targetStation.Name} 通过既有改善方案达到目标节拍 {F(target)}ms，重新计算稳态瓶颈。",
                ["使用用户配置的目标节拍作为仿真输入", "目标可实现且无副作用", "其余工站维持当前有效占用"],
                [tid], baseOccupied, withData, stats, bottleneck, baselineUpH, theoreticalUpH, upperBoundPct,
                id => id == tid ? Math.Min(baseOccupied[id], target) : baseOccupied[id]));
        }

        // 情景 4：组合改善（消除全部重复动作 + 所有工站尽量达到标准/目标节拍）
        scenarios.Add(BuildScenario("combined-realistic", "组合改善（重复动作 + 约束达标）",
            "在消除可观测重复动作的基础上，再把超标准工站收敛至标准或配置目标；自动呈现瓶颈漂移与下一约束。",
            ["重复动作可消除", "超标准工站可达标准/目标", "无随机故障、无换型、无报废、需求无限"],
            withData.Select(s => s.StationId).ToArray(),
            baseOccupied, withData, stats, bottleneck, baselineUpH, theoreticalUpH, upperBoundPct,
            id =>
            {
                var st = stats.First(d => d.StationId == id);
                var repeat = repeatEvidence.FirstOrDefault(s => s.StationId == id)?.MeanRepeatActionMs ?? 0;
                var improved = Math.Max(0, baseOccupied[id] - repeat);
                var goal = st.TargetCycleMs is double t && t > 0 ? Math.Max(t, st.StandardCycleMs) : st.StandardCycleMs;
                return Math.Min(improved, goal);
            }));

        return new CapacitySimulation(
            observedCycle, effectiveCycle, baselineUpH, theoreticalUpH, upperBoundPct,
            scenarios,
            LineTaktReport.EstimateIsSimulation,
            "以下产能与收益均为基于当前节拍样本的仿真估算（simulation-estimate），不是已实现的现场收益；理论上限由各工站标准节拍的最大值决定。实际收益须经现场改善后同班次连续采样对照确认。",
            [
                "瓶颈改善后可能漂移到下一工站，单项收益不能线性叠加",
                "未建模随机故障、换型、料箱切换、质量返修与班次疲劳",
                "人工等待与设备动作的时间分解依赖采集口径，分解缺失会削弱归因置信度",
                "P95 尾部波动的改善不等于均值改善，需独立验证稳定性",
                "产线缓冲、供料节拍与外部需求上限未在稳态模型中约束"
            ],
            [
                "改善前：按同一产品、同一班次连续采集至少 30 件完整节拍与时间分解",
                "改善后：在相同产品与班次条件下再采集至少 30 件，对比均值、P95、约束工站有效占用与 OEE",
                "以实测产出计数器（件/小时）核对仿真预测，记录与估算的偏差及未达预期原因",
                "若瓶颈发生漂移，按新约束工站重新进入下一轮分析"
            ]);
    }

    private static CapacityScenario BuildScenario(
        string id, string name, string description, IReadOnlyList<string> assumptions,
        IReadOnlyList<string> evidenceIds, Dictionary<string, double> baseOccupied,
        IReadOnlyList<StationCycleStats> withData, IReadOnlyList<StationCycleStats> allStats,
        BottleneckAssessment bottleneck, double baselineUpH, double theoreticalUpH, double upperBoundPct,
        Func<string, double> transform)
    {
        var next = withData.ToDictionary(s => s.StationId,
            s => Math.Max(1, Math.Min(baseOccupied[s.StationId], transform(s.StationId))), StringComparer.Ordinal);
        // 仿真节拍不得快于标准节拍决定的理论硬下限；目标节拍低于标准时由理论上限统一钳制。
        var hardFloor = Math.Min(allStats.Max(s => s.StandardCycleMs), baseOccupied.Values.Max());
        var simulatedCycle = Math.Max(hardFloor, next.Values.Max());
        var simulatedUpH = Math.Min(theoreticalUpH, MsPerHour / simulatedCycle);
        var newConstraint = withData.MaxBy(s => next[s.StationId])!;
        var shift = bottleneck.ConstraintStationId is not null && bottleneck.ConstraintStationId != newConstraint.StationId;
        var gainUpH = Math.Max(0, simulatedUpH - baselineUpH);
        var gainPct = baselineUpH > 0 ? gainUpH / baselineUpH * 100 : 0;
        var capped = simulatedUpH >= theoreticalUpH - 1e-6;
        return new CapacityScenario(
            id, name, description, assumptions, evidenceIds,
            baselineUpH, simulatedUpH, gainUpH, gainPct, upperBoundPct,
            newConstraint.StationId, newConstraint.Name, shift,
            LineTaktReport.EstimateIsSimulation,
            capped ? "capped-by-theoretical-bound" : "simulation-estimate");
    }

    private static IReadOnlyList<ImprovementRecommendation> BuildRecommendations(
        IReadOnlyList<StationCycleStats> stats,
        BottleneckAssessment bottleneck,
        CapacitySimulation capacity,
        LineTaktOptions options)
    {
        var result = new List<ImprovementRecommendation>();
        var combined = capacity.Scenarios.FirstOrDefault(s => s.Id == "combined-realistic");
        var repeat = capacity.Scenarios.FirstOrDefault(s => s.Id == "eliminate-repeat-action");
        var standard = capacity.Scenarios.FirstOrDefault(s => s.Id == "constraint-to-standard");

        void Add(string priority, string category, StationCycleStats s, string finding, IReadOnlyList<string> evidences,
            string action, double? gain, string validation)
        {
            result.Add(new ImprovementRecommendation(result.Count + 1, priority, category, s.StationId, s.Name,
                finding, evidences, action, gain, gain is null ? "none" : LineTaktReport.EstimateIsSimulation,
                validation, LineTaktStatsBasis.Observed));
        }

        var constraint = stats.FirstOrDefault(s => s.StationId == bottleneck.ConstraintStationId);
        if (constraint is not null && constraint.SampleCount > 0)
        {
            Add("P0", "bottleneck_cycle", constraint,
                $"{constraint.Name} 是当前约束工站：有效占用 {F(constraint.MeanOccupiedCycleMs)}ms，标准 {F(constraint.StandardCycleMs)}ms，P95 {F(constraint.P95CycleMs)}ms。",
                constraint.Evidences,
                "优先对该工站做动作分解（结合动作时序分析定位具体慢动作）、检查执行机构与传感器响应，并复核标准节拍设定是否合理。",
                standard?.GainPercent,
                "同产品同班次连续采集 ≥30 件，对比约束工站有效占用均值/P95 及实测产出件/小时。");
        }

        foreach (var s in stats.Where(s => s.MeanRepeatActionMs is > 0).OrderByDescending(s => s.MeanRepeatActionMs).Take(3))
            Add(s.StationId == bottleneck.ConstraintStationId ? "P0" : "P1", "repeat_action", s,
                $"{s.Name} 存在异常重复动作：平均 {s.RepeatActionRate?.ToString("0.00") ?? "—"} 次/件，额外耗时 {F(s.MeanRepeatActionMs!.Value)}ms。",
                s.Evidences,
                "检查夹紧/定位/检测信号的临界抖动与重试逻辑，定位重复动作触发条件并消除无效重试。",
                repeat?.GainPercent,
                "统计改善前后重复动作次数/件与额外耗时，验证节拍收益是否实际兑现。");

        foreach (var w in bottleneck.UpstreamStarvation.Take(3))
        {
            var s = stats.First(x => x.StationId == w.StationId);
            Add("P1", "upstream_starvation", s,
                $"{s.Name} 上游缺料 {F(w.MeanWaitMs)}ms（占本工站节拍 {w.ShareOfStationCycle * 100:F1}%），主要受上游 {w.LikelyConstraintStationName} 约束。",
                [w.Evidence, .. s.Evidences],
                "先解除上游约束并核对供料节拍与缓冲容量；不建议单独对该工站提速，否则只会扩大等待。",
                combined?.GainPercent,
                "改善上游后复测本工站 StarvedMs 下降幅度与产线实际产出，确认等待转化为产量。");
        }

        foreach (var w in bottleneck.DownstreamBlocking.Take(2))
        {
            var s = stats.First(x => x.StationId == w.StationId);
            Add("P1", "downstream_blocking", s,
                $"{s.Name} 下游堵塞 {F(w.MeanWaitMs)}ms（占本工站节拍 {w.ShareOfStationCycle * 100:F1}%），主要受下游 {w.LikelyConstraintStationName} 约束。",
                [w.Evidence, .. s.Evidences],
                "优先改善下游约束工站与下料/排料节拍，核对工位间阻塞信号与缓存策略。",
                combined?.GainPercent,
                "改善下游后复测本工站 BlockedMs 与产线在制品积压，以实测产出核对仿真。");
        }

        foreach (var s in stats.Where(s => s.P95ExcessRatio > options.P95WarningRatio).Take(2))
            Add("P1", "p95_variance", s,
                $"{s.Name} 节拍波动偏大：P95 {F(s.P95CycleMs)}ms，超出标准 {s.P95ExcessRatio * 100:F1}%。",
                s.Evidences,
                "用动作时序分布与故障回放定位偶发长尾（传感器延迟、等待、重复动作），先稳定尾部再谈提速。",
                null,
                "对比改善前后 P95/P99 与标准差，确认波动收敛而非仅均值变化。");

        foreach (var s in stats.Where(s => s.ManualWaitRatio is double r && r >= options.ManualWaitRatio).Take(2))
            Add("P2", "manual_wait", s,
                $"{s.Name} 人工等待 {F(s.MeanManualWaitMs!.Value)}ms，占节拍 {s.ManualWaitRatio!.Value * 100:F1}%。",
                s.Evidences,
                "评估上料/取料工装、物料定置与双人配合，或调整人工与自动工站的分工；先做动作观察再改节拍目标。",
                null,
                "分班次采集人工等待时长，对比改善前后占比及单位工时产出。");

        return result.Take(Math.Max(1, options.MaxRecommendations)).ToArray();
    }

    private static IReadOnlyList<string> BuildDataGaps(
        IReadOnlyList<StationCycleStats> stats, int rejected, DuplicateNormalization normalization)
    {
        var gaps = new List<string>();
        if (rejected > 0) gaps.Add($"剔除无效样本 {rejected} 条（坏质量、仿真值或非正节拍）");
        if (normalization.DuplicateSamples > 0)
        {
            gaps.Add($"识别并去重重复节拍样本 {normalization.DuplicateSamples} 条（同一工站同一时间戳，保留最后一条）");
            if (normalization.ConflictingGroups > 0)
                gaps.Add($"其中 {normalization.ConflictingGroups} 组重复样本内容不一致，已保留最后一条，请核对数据来源");
            if (normalization.Groups.Count < normalization.GroupCount)
                gaps.Add($"重复样本明细仅返回前 {normalization.Groups.Count} 组（共 {normalization.GroupCount} 组）");
        }
        foreach (var s in stats)
        {
            if (s.SampleCount == 0) gaps.Add($"{s.Name} 无可用节拍样本");
            foreach (var g in s.DataGaps) gaps.Add($"{s.Name}：{g}");
        }
        return gaps;
    }

    private static double? MeanOrNull(IReadOnlyList<StationCycleSample> samples, Func<StationCycleSample, double?> selector)
    {
        var values = samples.Select(selector).Where(x => x.HasValue && double.IsFinite(x.Value))
            .Select(x => x!.Value).ToArray();
        return values.Length > 0 ? values.Average() : null;
    }

    public static double Percentile(IReadOnlyList<double> values, double probability)
    {
        if (values.Count == 0) return 0;
        var sorted = values.OrderBy(x => x).ToArray();
        if (sorted.Length == 1) return sorted[0];
        var pos = (sorted.Length - 1) * probability;
        var lo = (int)Math.Floor(pos);
        var hi = (int)Math.Ceiling(pos);
        return sorted[lo] + (sorted[hi] - sorted[lo]) * (pos - lo);
    }

    private static double ComputeSlopePer100(IReadOnlyList<double> values)
    {
        if (values.Count < 2) return 0;
        var n = values.Count;
        var meanX = (n - 1) / 2.0;
        var meanY = values.Average();
        double num = 0, den = 0;
        for (var i = 0; i < n; i++)
        {
            num += (i - meanX) * (values[i] - meanY);
            den += (i - meanX) * (i - meanX);
        }
        return den > 0 ? num / den * 100 : 0;
    }

    private static string F(double value) => value.ToString("0.0", CultureInfo.InvariantCulture);
}

internal static class LineTaktStatsBasis
{
    public const string Observed = "observed";
    public const string Derived = "derived";
}
