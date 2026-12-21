using Microsoft.EntityFrameworkCore;
using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Interfaces;
using Scada.Core.Options;
using Scada.Data;

namespace Scada.Engine.Oee;

// 产线采样：读实时缓存中的状态/计数测点，开闭停机事件，把时间与产量增量写入分钟预聚合。备机不运行。
public sealed class OeeCollectorService(
    IServiceProvider services,
    IDbContextFactory<ConfigDbContext> factory,
    IDbContextFactory<RuntimeDbContext> runtimeFactory,
    IRealtimeCache cache,
    IOptions<ScadaSettings> options,
    ILogger<OeeCollectorService> logger) : BackgroundService
{
    private readonly ScadaSettings _settings = options.Value;
    private readonly SemaphoreSlim _gate = new(1, 1);
    // 状态映射配置是静态配置，坏了不会自己好；每条产线只报一次，避免采样循环把日志刷爆。
    private readonly HashSet<int> _reportedStateMapErrors = [];
    // 上一拍因状态测点质量无效被冻结的产线。恢复后的第一拍仍跳过时间累加（该段 [prevTs, now) 发生在质量恢复之前）。
    private readonly HashSet<int> _stateQualityFrozen = [];
    // 已为当前冻结段打过日志的产线，质量恢复后清除，避免采样循环刷屏。
    private readonly HashSet<int> _reportedQualityFreezes = [];
    private readonly HashSet<string> _reportedUnmappedCodes = [];
    private readonly ConcurrentDictionary<int, string> _freezeReasons = new();

    public string? GetFreezeReason(int lineId) => _freezeReasons.TryGetValue(lineId, out var reason) ? reason : null;


    public async Task SampleOnceAsync(long now, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { await SampleCoreAsync(now, ct); }
        finally { _gate.Release(); }
    }

    private async Task SampleCoreAsync(long now, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var lines = await db.ProductionLines.Where(x => x.Enabled).ToListAsync(ct);
        if (lines.Count == 0) return;
        var products = await db.ProductionProducts.AsNoTracking().ToDictionaryAsync(x => x.Id, ct);
        var openEvents = await runtime.DowntimeEvents.Where(x => x.EndTs == null && x.Source == "tag").ToListAsync(ct);
        var samples = await runtime.OeeLineSamples.ToDictionaryAsync(x => x.LineId, ct);
        var openByLine = openEvents.GroupBy(x => x.LineId).ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.StartTs).First());
        var openAnomalies = await runtime.OeeExcludedIntervals.Where(x => x.EndTs == null).ToListAsync(ct);
        var anomalyByLine = openAnomalies.GroupBy(x => x.LineId).ToDictionary(g => g.Key, g => g.ToList());
        var openResets = await runtime.OeeCounterResets.Where(x => x.ConsumedTs == null).OrderBy(x => x.DeclaredTs).ToListAsync(ct);
        var resetByLine = openResets.GroupBy(x => x.LineId).ToDictionary(g => g.Key, g => g.First());

        foreach (var line in lines)
        {
            ct.ThrowIfCancellationRequested();
            double? ReadCount(int? tagId) => tagId is int id && cache.Get(id) is { Quality: TagQuality.Good, Simulated: false } v
                && double.IsFinite(v.Value) && IsFresh(now, v.Ts, line.CountFreshnessSec) ? v.Value : null;

            var state = LineState.Running;
            var stateQualityValid = true;
            OeeStateMapResult? map = null;
            string? stateAnomalyReason = null, stateAnomalyRaw = null;
            var unmatched = false;
            if (line.StateTagId is int stId)
            {
                var v = cache.Get(stId);
                var qualityOk = v is { Quality: TagQuality.Good, Simulated: false } && double.IsFinite(v.Value);
                var fresh = qualityOk && IsFresh(now, v!.Ts, line.StateFreshnessSec);
                stateQualityValid = qualityOk && fresh;
                if (qualityOk && fresh)
                {
                    map = OeeService.MapStateResult(line.StateMapJson, v!.Value);
                    if (map.Error is not null && _reportedStateMapErrors.Add(line.Id))
                        logger.LogWarning("产线 {LineId}「{LineName}」的状态映射配置无法解析，已按 0=停止/非 0=运行 兜底：{Error}", line.Id, line.Name, map.Error);
                    unmatched = map is { Configured: true, Matched: false, Error: null };
                    if (unmatched)
                    {
                        if (_reportedUnmappedCodes.Add($"{line.Id}:{map!.RawCode}"))
                            logger.LogWarning("产线 {LineId}「{LineName}」出现未映射状态码 {RawCode}（{Mode}）", line.Id, line.Name, map.RawCode,
                                line.StateMapStrict ? "严格模式：计入未知时长" : "宽松模式：按旧口径 0=停止/非 0=运行");
                        state = line.StateMapStrict ? LineState.Unknown : map.State;
                    }
                    else state = map.State;
                }
                if (v is null) stateAnomalyReason = "state_bad_quality";
                else if (v.Simulated) stateAnomalyReason = "state_simulated";
                else if (v.Quality != TagQuality.Good || !double.IsFinite(v.Value)) stateAnomalyReason = "state_bad_quality";
                else if (!IsFresh(now, v.Ts, line.StateFreshnessSec)) stateAnomalyReason = "state_stale";
                else if (unmatched) { stateAnomalyReason = "unmapped_state"; stateAnomalyRaw = map?.RawCode; }
            }

            double? good = ReadCount(line.GoodCountTagId), reject = ReadCount(line.RejectCountTagId), total = ReadCount(line.TotalCountTagId);
            string? countAnomalyReason = null;
            void CheckCount(int? tagId)
            {
                if (countAnomalyReason is not null || tagId is not int id) return;
                var v = cache.Get(id);
                if (v is null) countAnomalyReason = "count_bad_quality";
                else if (v.Simulated) countAnomalyReason = "count_simulated";
                else if (v.Quality != TagQuality.Good || !double.IsFinite(v.Value)) countAnomalyReason = "count_bad_quality";
                else if (!IsFresh(now, v.Ts, line.CountFreshnessSec)) countAnomalyReason = "count_stale";
            }
            CheckCount(line.GoodCountTagId); CheckCount(line.RejectCountTagId); CheckCount(line.TotalCountTagId);
            var countFrozen = countAnomalyReason is not null;

            samples.TryGetValue(line.Id, out var prev);
            var prevTs = prev?.Ts ?? now;
            var elapsed = Math.Max(0, now - prevTs);

            // 配置了状态测点且当前质量无效/超时：保持上一拍状态，不开关停机事件，也不把该段记入可用/停机时间。
            var stateFrozen = line.StateTagId is not null && !stateQualityValid;
            var prevState = prev?.State ?? LineState.Running;
            if (stateFrozen) state = prev?.State ?? LineState.Unknown;
            else
            {
                if (openByLine.TryGetValue(line.Id, out var open) && (state == LineState.Running || state == LineState.Unknown || state != open.State))
                {
                    open.EndTs = now; open.UpdatedTs = now; open.UpdatedBy = "oee-collector";
                    openByLine.Remove(line.Id);
                }
                if (state is not LineState.Running and not LineState.Unknown && !openByLine.ContainsKey(line.Id))
                {
                    var ev = new DowntimeEvent
                    {
                        LineId = line.Id, StartTs = now, State = state, Source = "tag", Confirmed = true,
                        RawCode = unmatched ? map?.RawCode : null,
                        CreatedBy = "oee-collector", CreatedTs = now
                    };
                    runtime.DowntimeEvents.Add(ev);
                    openByLine[line.Id] = ev;
                }
            }

            // 计数增量：区分量程回绕、人工/换型复位与异常下降；坏质量/断线拍不冲掉上次有效计数。
            double dGood = 0, dReject = 0, dScrap = 0;
            var resetDecl = resetByLine.GetValueOrDefault(line.Id);
            var resetConsumed = false;
            double? resetPrev = null, resetCur = null;
            var productChanged = prev is not null && prev.ProductId != line.ProductId;
            if (prev is not null)
            {
                void ApplyCounter(string name, double? p, double? c, Action<double> assign)
                {
                    if (p is null || c is null) return;
                    var (delta, kind) = CountDelta(p, c, line.CounterModulus, resetDecl is not null, productChanged);
                    assign(delta);
                    if (kind is null) return;
                    runtime.OeeCounterEvents.Add(new OeeCounterEvent
                    {
                        LineId = line.Id, Ts = now, Counter = name, Kind = kind, PrevValue = p.Value, CurValue = c.Value, Delta = delta, CreatedTs = now
                    });
                    if (kind == "reset_declared") { resetConsumed = true; resetPrev ??= p.Value; resetCur ??= c.Value; }
                }
                ApplyCounter("Good", prev.GoodCount, good, v => dGood = v);
                ApplyCounter("Reject", prev.RejectCount, reject, v => dReject = v);
                if (total is not null && prev.TotalCount is not null)
                {
                    double dTotal = 0;
                    ApplyCounter("Total", prev.TotalCount, total, v => dTotal = v);
                    // 有总产量计数器时：废品 = 总增量 − 好品 − 已计废品（拒绝）。
                    var inferred = dTotal - dGood - dReject;
                    if (inferred > 0) dScrap = inferred;
                }
            }
            if (resetConsumed && resetDecl is not null)
            {
                resetDecl.ConsumedTs = now; resetDecl.PrevValue = resetPrev; resetDecl.NewValue = resetCur;
            }

            var ideal = OeeMath.EffectiveIdealCycleSec(line.RatedUnitsPerHour, line.IdealCycleSec);
            if (line.ProductId is int pid && products.TryGetValue(pid, out var prod))
                ideal = OeeMath.EffectiveIdealCycleSec(prod.RatedUnitsPerHour, prod.IdealCycleSec);
            var targetPerHour = line.TargetUnitsPerHour ?? 0;

            // 本拍状态质量无效、上一拍刚从冻结恢复，或上一拍状态未知（严格未映射/显式 Unknown）：时间记入排除时长。
            var skipTime = stateFrozen || _stateQualityFrozen.Contains(line.Id) || (prev is not null && prev.State == LineState.Unknown);
            var minuteRows = new Dictionary<long, OeeRollup>();
            async Task<OeeRollup> MinuteRow(long bucket)
            {
                if (minuteRows.TryGetValue(bucket, out var cached)) return cached;
                var row = await runtime.OeeRollups.FirstOrDefaultAsync(x =>
                    x.Granularity == OeeRollup.Minute && x.BucketTs == bucket && x.LineId == line.Id && x.ProductId == line.ProductId, ct);
                if (row is null)
                {
                    row = new OeeRollup
                    {
                        Granularity = OeeRollup.Minute, BucketTs = bucket, LineId = line.Id, ProductId = line.ProductId,
                        IdealCycleSec = ideal
                    };
                    runtime.OeeRollups.Add(row);
                }
                minuteRows[bucket] = row;
                return row;
            }

            if (elapsed > 0 || dGood > 0 || dReject > 0 || dScrap > 0)
            {
                if (skipTime)
                {
                    // 排除时段按分钟写入 UnknownMs；若本拍计数质量有效，产量增量仍记入当前分钟桶。
                    var lastBucket = OeeService.FloorMinute(now > prevTs ? now - 1 : now);
                    if (elapsed > 0)
                    {
                        var cursor = prevTs;
                        while (cursor < now)
                        {
                            var bucket = OeeService.FloorMinute(cursor);
                            var next = Math.Min(now, bucket + OeeMath.MinuteMs);
                            var ms = next - cursor;
                            var row = await MinuteRow(bucket);
                            row.UnknownMs += ms;
                            if (ideal > 0) row.IdealCycleSec = ideal;
                            if (bucket == lastBucket)
                            {
                                row.GoodCount += dGood; row.RejectCount += dReject; row.ScrapCount += dScrap;
                            }
                            cursor = next;
                        }
                    }
                    else if (dGood > 0 || dReject > 0 || dScrap > 0)
                    {
                        var row = await MinuteRow(lastBucket);
                        row.GoodCount += dGood; row.RejectCount += dReject; row.ScrapCount += dScrap;
                        if (ideal > 0) row.IdealCycleSec = ideal;
                    }
                }
                else
                {
                    // 把 [prevTs, now) 按分钟切开写入预聚合。
                    var cursor = prevTs;
                    while (cursor < now)
                    {
                        var bucket = OeeService.FloorMinute(cursor);
                        var next = Math.Min(now, bucket + OeeMath.MinuteMs);
                        var ms = next - cursor;
                        var frac = elapsed > 0 ? ms / (double)elapsed : 1;
                        var row = await MinuteRow(bucket);
                        // 整段 [prevTs, now) 记为变化前状态（状态变化发生在 now）。
                        var useState = prev is not null ? prevState : state;
                        if (useState == LineState.Unknown)
                        {
                            row.UnknownMs += ms;
                        }
                        else
                        {
                            switch (useState)
                            {
                                case LineState.Running: row.RunMs += ms; break;
                                case LineState.Fault: row.FaultMs += ms; row.DownMs += ms; break;
                                case LineState.Setup: row.SetupMs += ms; row.DownMs += ms; break;
                                default: row.DownMs += ms; break;
                            }
                            // 计划时间先整段累加；rollup 会删除该日分钟行并按班次重建，这里的值随后被覆盖。
                            row.PlannedMs += ms;
                            row.TargetCount += targetPerHour * (ms / (double)OeeMath.HourMs);
                        }
                        row.GoodCount += dGood * frac;
                        row.RejectCount += dReject * frac;
                        row.ScrapCount += dScrap * frac;
                        if (ideal > 0) row.IdealCycleSec = ideal;
                        cursor = next;
                    }
                }
            }

            if (prev is null)
            {
                prev = new OeeLineSample { LineId = line.Id, State = LineState.Unknown };
                runtime.OeeLineSamples.Add(prev);
                samples[line.Id] = prev;
            }
            prev.Ts = now;
            if (!stateFrozen) prev.State = state;
            if (good is not null) prev.GoodCount = good;
            if (reject is not null) prev.RejectCount = reject;
            if (total is not null) prev.TotalCount = total;
            prev.ProductId = line.ProductId;

            SyncAnomaly(line.Id, false, stateAnomalyReason, stateAnomalyRaw, stateFrozen ? prevTs : now, now, anomalyByLine, runtime);
            SyncAnomaly(line.Id, true, countAnomalyReason, null, now, now, anomalyByLine, runtime);

            if (stateFrozen) _stateQualityFrozen.Add(line.Id);
            else _stateQualityFrozen.Remove(line.Id);

            if (stateFrozen || countFrozen)
            {
                var why = DescribeFreeze(line, stateFrozen, countFrozen, now);
                _freezeReasons[line.Id] = why;
                if (_reportedQualityFreezes.Add(line.Id))
                    logger.LogWarning("产线 {LineId}「{LineName}」的{What}因{Why}被冻结，将保持上一拍有效值直到恢复",
                        line.Id, line.Name, FreezeLabel(stateFrozen, countFrozen), why);
            }
            else
            {
                _reportedQualityFreezes.Remove(line.Id);
                _freezeReasons.TryRemove(line.Id, out _);
            }
        }
        await db.SaveChangesAsync(ct);
        await runtime.SaveChangesAsync(ct);

        static string FreezeLabel(bool stateFrozen, bool countFrozen) => (stateFrozen, countFrozen) switch
        {
            (true, true) => "状态和计数",
            (true, false) => "状态",
            _ => "计数"
        };
        string DescribeFreeze(ProductionLine line, bool stateFrozen, bool countFrozen, long at)
        {
            var parts = new List<string>();
            void Check(int? id, string label, int freshnessSec)
            {
                if (id is not int tagId) return;
                var value = cache.Get(tagId);
                if (value is { Simulated: true }) parts.Add($"{label}为仿真值");
                else if (value is null || value.Quality != TagQuality.Good || !double.IsFinite(value.Value))
                    parts.Add(value is null ? $"{label}无有效值" : $"{label}质量{value.Quality}");
                else if (!IsFresh(at, value.Ts, freshnessSec)) parts.Add($"{label}超时未更新");
            }
            if (stateFrozen) Check(line.StateTagId, "状态测点", line.StateFreshnessSec);
            if (countFrozen)
            {
                Check(line.GoodCountTagId, "良品计数", line.CountFreshnessSec);
                Check(line.RejectCountTagId, "次品计数", line.CountFreshnessSec);
                Check(line.TotalCountTagId, "总计数", line.CountFreshnessSec);
            }
            return parts.Count > 0 ? string.Join("，", parts) : "测点质量无效或为仿真值";
        }
    }

    private static bool IsFresh(long now, long ts, int limitSec) => limitSec <= 0 || now - ts <= limitSec * 1000L;

    private static (double Delta, string? Kind) CountDelta(double? prev, double? cur, long modulus, bool resetDeclared, bool productChanged)
    {
        if (prev is null || cur is null) return (0, null);
        if (cur.Value >= prev.Value) return (cur.Value - prev.Value, null);
        // 人工声明复位：显式事件优先于自动推断，按复位事件核算，新值即复位后的产量。
        if (resetDeclared) return (cur.Value, "reset_declared");
        // 换型清零：产品切换导致的计数器归零同样按新值起算。
        if (productChanged) return (cur.Value, "reset_changeover");
        // 量程回绕：声明了模，且旧值在满量程附近、新值在零附近，按模补足。
        if (modulus > 0 && prev.Value >= 0 && cur.Value >= 0 && prev.Value < modulus && cur.Value < modulus
            && prev.Value >= modulus * 0.9 && cur.Value <= modulus * 0.1)
            return (modulus - prev.Value + cur.Value, "wrap");
        // 其余下降不猜测为回绕或复位，增量为 0 并记录异常供报表核对。
        return (0, "abnormal_decrease");
    }

    private static void SyncAnomaly(int lineId, bool countCategory, string? reason, string? rawCode, long startTs, long now,
        Dictionary<int, List<OeeExcludedInterval>> byLine, RuntimeDbContext runtime)
    {
        if (!byLine.TryGetValue(lineId, out var list)) { list = []; byLine[lineId] = list; }
        var open = list.FirstOrDefault(x => x.Reason.StartsWith("count_", StringComparison.Ordinal) == countCategory);
        if (open is not null && open.Reason == reason && open.RawCode == rawCode) return;
        if (open is not null) { open.EndTs = now; open.UpdatedTs = now; list.Remove(open); }
        if (reason is null) return;
        var interval = new OeeExcludedInterval { LineId = lineId, StartTs = startTs, Reason = reason, RawCode = rawCode, CreatedTs = now };
        runtime.OeeExcludedIntervals.Add(interval);
        list.Add(interval);
    }

    // 把报警导入为待确认停机候选（同报警不重复）。
    public async Task<int> ImportAlarmCandidatesAsync(long from, long to, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var minLevel = (AlarmLevel)Math.Clamp(_settings.OeeAlarmDowntimeMinLevel, 0, 3);
        var lines = await db.ProductionLines.AsNoTracking().Where(x => x.Enabled && x.StateTagId != null).ToListAsync(ct);
        var tagToLine = lines.Where(l => l.StateTagId is not null).ToDictionary(l => l.StateTagId!.Value, l => l.Id);
        if (tagToLine.Count == 0) return 0;
        var tagIds = tagToLine.Keys.ToList();
        var existing = (await runtime.DowntimeEvents.AsNoTracking().Where(x => x.Source == "alarm" && x.AlarmEventId != null && x.StartTs >= from && x.StartTs < to)
            .Select(x => x.AlarmEventId!.Value).ToListAsync(ct)).ToHashSet();
        var alarms = await runtime.AlarmEvents.AsNoTracking()
            .Where(x => x.TagId != null && tagIds.Contains(x.TagId.Value) && x.StartTs >= from && x.StartTs < to && x.Level >= minLevel && !x.Simulated)
            .OrderBy(x => x.StartTs).Take(5000).ToListAsync(ct);
        var n = 0;
        foreach (var a in alarms)
        {
            if (a.TagId is not int t || !tagToLine.TryGetValue(t, out var lineId) || existing.Contains(a.Id)) continue;
            runtime.DowntimeEvents.Add(new DowntimeEvent
            {
                LineId = lineId, StartTs = a.StartTs, EndTs = a.EndTs, State = LineState.Fault, Source = "alarm",
                AlarmEventId = a.Id, Note = a.Message, Confirmed = false, CreatedBy = "oee-alarm-import", CreatedTs = ScadaTime.NowMs()
            });
            n++;
        }
        if (n > 0) await runtime.SaveChangesAsync(ct);
        return n;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_settings.OeeEnabled) return;
        await Task.Delay(TimeSpan.FromSeconds(25), stoppingToken).ContinueWith(_ => { });
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(5, _settings.OeeSampleIntervalSec)));
        do
        {
            if (stoppingToken.IsCancellationRequested) break;
            if (services.GetService<INodeRole>() is { IsActive: false }) continue;
            try { await SampleOnceAsync(ScadaTime.NowMs(), stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "OEE 采样失败");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
