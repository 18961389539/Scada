using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Data;
using Scada.Engine.Alarms;
using Scada.Engine.Semantics;

namespace Scada.Engine.Spc;

// SPC 采样：按控制图的采样周期从实时缓存取值，凑满子组后计算均值/极差、控制限、判异规则，
// 并把持续失控按“每图每规则一条活动事件”的方式联动现有报警通知。
public sealed class SpcMonitorService(
    IDbContextFactory<ConfigDbContext> configFactory,
    IDbContextFactory<RuntimeDbContext> runtimeFactory,
    IRealtimeCache cache,
    IAlarmNotifier notifier,
    INodeRole role,
    ILogger<SpcMonitorService> logger) : BackgroundService
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public string? GetSkipReason(int chartId) => _states.TryGetValue(chartId, out var state) ? state.LastSkipReason : null;
    private readonly Dictionary<int, ChartState> _states = new();
    private IReadOnlyList<SpcChart> _charts = [];
    private Dictionary<int, Tag> _tags = new();
    private Dictionary<int, Device> _devices = new();
    private long _chartsLoadedTs = long.MinValue;
    private long _lastRecoverTs = long.MinValue;

    private readonly record struct SampleIdentity(int TagId, string? Source, long? SourceGeneration, long? Sequence, long Ts);

    private sealed class ChartState
    {
        public long NextDueTs { get; set; }
        public int Revision { get; set; }
        public List<double> Pending { get; } = [];
        public int MissingCount { get; set; }
        public string? LastSkipReason { get; set; }
        // 上一次真正入组的样本标识：用于识别“冻结的同一帧”重复触发，同时保留值相同但采样不同的记录。
        public SampleIdentity? LastSampleIdentity { get; set; }
        // 每件一次模式最近一次已采样的件标识，重复触发同一件不再入组。
        public string? LastPieceId { get; set; }
        // 服务刚启动、配置换代次或发生坏质量/仿真采样后，下一批样本与上一批之间断开。
        public bool GapSinceLastSample { get; set; } = true;
    }

    public async Task SampleOnceAsync(long now, CancellationToken ct = default, bool forceReload = false)
    {
        await _gate.WaitAsync(ct);
        try { await SampleCoreAsync(now, forceReload, ct); }
        finally { _gate.Release(); }
    }

    // 每件一次：由外部按件触发，同一件重复触发只采样一次；值相同但件不同仍分别入组。
    public async Task<bool> SamplePieceAsync(int chartId, string pieceId, long now, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_chartsLoadedTs == long.MinValue || now - _chartsLoadedTs >= 10_000)
                await LoadChartsAsync(now, ct);
            var chart = _charts.FirstOrDefault(x => x.Id == chartId);
            if (chart is null)
            {
                await LoadChartsAsync(now, ct);
                chart = _charts.FirstOrDefault(x => x.Id == chartId);
            }
            if (chart is null || chart.SamplingMode != SpcSamplingMode.PerPiece) return false;
            var state = StateFor(chart);
            var id = pieceId?.Trim() ?? "";
            if (id.Length == 0) { state.LastSkipReason = "件标识不能为空"; return false; }
            if (state.LastPieceId == id) { state.LastSkipReason = "同一件已采样，重复触发已忽略"; return false; }
            var accepted = await TakeSampleAsync(chart, state, now, checkIdentity: false, ct);
            if (accepted) state.LastPieceId = id;
            return accepted;
        }
        finally { _gate.Release(); }
    }

    private async Task LoadChartsAsync(long now, CancellationToken ct)
    {
        // 配置读取降到每 10 秒一次：采样周期最小 5 秒，没必要每秒都打开配置库；
        // 控制图删改后最多 10 秒生效，期间用缓存配置继续采样不会丢点。
        await using var config = await configFactory.CreateDbContextAsync(ct);
        _charts = await config.SpcCharts.AsNoTracking().Where(x => x.Enabled).ToListAsync(ct);
        var tagIds = _charts.Select(x => x.TagId).Distinct().ToArray();
        _tags = tagIds.Length == 0 ? new() : await config.Tags.AsNoTracking().Where(x => tagIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var deviceIds = _tags.Values.Where(x => x.DeviceId != null).Select(x => x.DeviceId!.Value).Distinct().ToArray();
        _devices = deviceIds.Length == 0 ? new() : await config.Devices.AsNoTracking().Where(x => deviceIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        _chartsLoadedTs = now;
        var activeIds = _charts.Select(x => x.Id).ToHashSet();
        foreach (var stale in _states.Keys.Where(id => !activeIds.Contains(id)).ToArray()) _states.Remove(stale);
    }

    private ChartState StateFor(SpcChart chart)
    {
        var state = _states.TryGetValue(chart.Id, out var existing) ? existing : _states[chart.Id] = new ChartState();
        // 采样代次变化意味着测点/子组/基线维度已变：丢弃旧口径的待凑样本，避免新旧值混进同一子组。
        if (state.Revision != chart.Revision)
        {
            state.Pending.Clear();
            state.Revision = chart.Revision;
            state.NextDueTs = 0;
            state.GapSinceLastSample = true;
            state.LastSampleIdentity = null;
            state.LastPieceId = null;
        }
        return state;
    }

    private async Task SampleCoreAsync(long now, bool forceReload, CancellationToken ct)
    {
        if (forceReload || _chartsLoadedTs == long.MinValue || now - _chartsLoadedTs >= 10_000)
            await LoadChartsAsync(now, ct);
        if (_charts.Count == 0 || _lastRecoverTs == long.MinValue || now - _lastRecoverTs >= 10_000)
        {
            _lastRecoverTs = now;
            await RecoverStaleAsync(now, ct);
        }

        foreach (var chart in _charts)
        {
            ct.ThrowIfCancellationRequested();
            var state = StateFor(chart);
            if (chart.SamplingMode == SpcSamplingMode.PerPiece) continue;
            if (chart.SamplingMode == SpcSamplingMode.Timer)
            {
                if (now < state.NextDueTs) continue;
                state.NextDueTs = now + chart.SamplingIntervalSec * 1000L;
            }
            await TakeSampleAsync(chart, state, now, checkIdentity: true, ct);
        }
    }

    // 读取缓存并做质量/仿真、新鲜度、样本标识去重；通过后进入待凑子组。
    private async Task<bool> TakeSampleAsync(SpcChart chart, ChartState state, long now, bool checkIdentity, CancellationToken ct)
    {
        var value = cache.Get(chart.TagId);
        if (value is not { Quality: TagQuality.Good, Simulated: false } || !double.IsFinite(value.Value))
        {
            // 质量无效或仿真的这一拍不计入子组；已有未完成样本作废，避免通讯恢复后把中断两端的值凑成同一组。
            if (state.Pending.Count > 0) state.Pending.Clear();
            state.MissingCount++;
            state.GapSinceLastSample = true;
            state.LastSkipReason = value is { Simulated: true }
                ? "仿真采样已排除，不计入控制图"
                : "测点质量无效，本拍已跳过";
            return false;
        }
        if (!_tags.TryGetValue(chart.TagId, out var tag))
        {
            if (state.Pending.Count > 0) state.Pending.Clear();
            state.MissingCount++;
            state.GapSinceLastSample = true;
            state.LastSkipReason = "测点不存在或已删除，本拍已跳过";
            return false;
        }
        var device = TagFreshness.DeviceOf(tag, id => _devices.GetValueOrDefault(id));
        if (TagFreshness.IsStale(value, now, tag, device))
        {
            if (state.Pending.Count > 0) state.Pending.Clear();
            state.MissingCount++;
            state.GapSinceLastSample = true;
            state.LastSkipReason = "测点数据已过期（超过新鲜度阈值），本拍已跳过";
            return false;
        }
        var identity = IdentityOf(value);
        if (checkIdentity && state.LastSampleIdentity == identity)
        {
            // 同一帧（冻结值）重复触发不重复入组；不清空待凑样本，也不制造假缺口。
            state.LastSkipReason = "重复样本已忽略（与上次采样为同一帧）";
            return false;
        }
        state.LastSampleIdentity = identity;
        state.LastSkipReason = null;
        var size = chart.ChartType == SpcChartType.Individuals ? 1 : Math.Clamp(chart.SubgroupSize, 2, 10);
        state.Pending.Add(value.Value);
        if (state.Pending.Count < size) return true;

        var values = state.Pending.Take(size).ToArray();
        state.Pending.RemoveRange(0, size);
        await AppendSampleAsync(chart, values, now, state.GapSinceLastSample, ct);
        state.GapSinceLastSample = false;
        return true;
    }

    private static SampleIdentity IdentityOf(TagValue v) =>
        v.Source is not null && v.SourceGeneration is not null && v.Sequence is not null
            ? new SampleIdentity(v.TagId, v.Source, v.SourceGeneration, v.Sequence, 0)
            : new SampleIdentity(v.TagId, v.Source, v.SourceGeneration, null, v.Ts);

    private async Task AppendSampleAsync(SpcChart chart, double[] values, long now, bool gapBefore, CancellationToken ct)
    {
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var recent = await runtime.SpcSamples.AsNoTracking()
            .Where(x => x.ChartId == chart.Id && x.Revision == chart.Revision)
            .OrderByDescending(x => x.Ts).Take(40).ToListAsync(ct);
        recent.Reverse();

        var size = chart.ChartType == SpcChartType.Individuals ? 1 : Math.Clamp(chart.SubgroupSize, 2, 10);
        var mean = values.Average();
        // 单值图的移动极差依赖相邻点：缺口后的首点没有可比前值，标记为无效（显示 --，且不进 MRbar / 极差判异）。
        var rangeValid = chart.ChartType != SpcChartType.Individuals || (!gapBefore && recent.Count > 0);
        var range = chart.ChartType == SpcChartType.Individuals
            ? rangeValid ? Math.Abs(mean - recent[^1].Mean) : 0
            : values.Max() - values.Min();

        var historicalMeans = recent.Select(x => x.Mean).ToArray();
        var historicalRanges = recent.Select(x => x.Range).ToArray();
        var historicalRangeValid = recent.Select(x => x.RangeValid).ToArray();
        var historicalGaps = recent.Select(x => x.GapBefore).ToArray();
        var means = historicalMeans.Append(mean).ToArray();
        var ranges = historicalRanges.Append(range).ToArray();
        var rangeValidFlags = historicalRangeValid.Append(rangeValid).ToArray();
        var gapFlags = historicalGaps.Append(gapBefore).ToArray();

        // 自动控制限按“最初 N 个样本”建立；不能用最近 40 个截断，否则基线 >40 时永远建立不起来。
        double[] limitMeans = historicalMeans, limitRanges = historicalRanges;
        bool[] limitRangeValid = historicalRangeValid;
        if (chart.AutoLimits && chart.LimitsEstablishedTs is null)
        {
            var baseline = await runtime.SpcSamples.AsNoTracking()
                .Where(x => x.ChartId == chart.Id && x.Revision == chart.Revision)
                .OrderBy(x => x.Ts).Take(chart.BaselineSubgroups).ToListAsync(ct);
            limitMeans = baseline.Select(x => x.Mean).ToArray();
            limitRanges = baseline.Select(x => x.Range).ToArray();
            limitRangeValid = baseline.Select(x => x.RangeValid).ToArray();
        }

        var limits = await ResolveLimitsAsync(chart, limitMeans, limitRanges, limitRangeValid, size, now, runtime, ct);
        var rules = limits is null
            ? Array.Empty<SpcViolationRule>()
            : SpcMath.Evaluate(means, ranges, limits, chart, gapFlags, rangeValidFlags);
        var (cp, cpk) = limits is null
            ? (null, null)
            : SpcMath.Capability(limits.CenterLine, limits.SigmaWithin, chart.SpecUpperLimit, chart.SpecLowerLimit);

        var sample = new SpcSample
        {
            ChartId = chart.Id, Revision = chart.Revision, Ts = now, Mean = mean, Range = range,
            SubgroupSize = size, ValuesJson = JsonSerializer.Serialize(values.Select(v => Math.Round(v, 6))),
            CenterLine = limits?.CenterLine, UpperControlLimit = limits?.UpperControlLimit,
            LowerControlLimit = limits?.LowerControlLimit, RangeCenter = limits?.RangeCenter,
            RangeUpperControlLimit = limits?.RangeUpperControlLimit, RangeLowerControlLimit = limits?.RangeLowerControlLimit,
            RuleCodes = string.Join(",", rules.Select(SpcRuleText.Code)),
            GapBefore = gapBefore, RangeValid = rangeValid, LimitsProvisional = limits?.Provisional ?? false,
            Cp = cp, Cpk = cpk, RuleVersion = chart.ConfigVersion, RuleSetHash = BusinessSemanticsHash.SpcRuleHash(chart)
        };
        runtime.SpcSamples.Add(sample);
        await SaveWithRetryAsync(runtime, ct);

        await SyncViolationsAsync(runtime, chart, sample, rules, limits, now, ct);
    }

    private async Task<SpcLimits?> ResolveLimitsAsync(SpcChart chart,
        double[] historicalMeans, double[] historicalRanges, bool[] historicalRangeValid,
        int size, long now, RuntimeDbContext runtime, CancellationToken ct)
    {
        if (!chart.AutoLimits &&
            chart.CenterLine is double manualCenter && chart.UpperControlLimit is double manualUcl && chart.LowerControlLimit is double manualLcl)
        {
            var sigma = (manualUcl - manualLcl) / 6;
            if (sigma <= 0 || !double.IsFinite(sigma)) return null;
            var rangeLimits = SpcMath.ComputeLimits(historicalMeans, historicalRanges, chart.ChartType, size, historicalRangeValid);
            return new SpcLimits(manualCenter, manualUcl, manualLcl,
                rangeLimits?.RangeCenter, rangeLimits?.RangeUpperControlLimit, rangeLimits?.RangeLowerControlLimit, sigma, false);
        }

        if (chart.LimitsEstablishedTs is not null &&
            chart.CenterLine is double frozenCenter && chart.UpperControlLimit is double frozenUcl && chart.LowerControlLimit is double frozenLcl)
        {
            var sigma = chart.RangeCenter is double rangeCenter && rangeCenter > 0
                ? rangeCenter / SpcMath.D2(size)
                : (frozenUcl - frozenLcl) / 6;
            if (sigma <= 0 || !double.IsFinite(sigma)) return null;
            return new SpcLimits(frozenCenter, frozenUcl, frozenLcl,
                chart.RangeCenter, chart.RangeUpperControlLimit, chart.RangeLowerControlLimit, sigma, false);
        }

        // 自动控制限：基线子组足够时冻结并写入配置，之后不再随新样本漂移。
        var baselineMeans = historicalMeans.Take(chart.BaselineSubgroups).ToArray();
        var baselineRanges = historicalRanges.Take(chart.BaselineSubgroups).ToArray();
        var baselineRangeValid = historicalRangeValid.Take(chart.BaselineSubgroups).ToArray();
        if (baselineMeans.Length >= chart.BaselineSubgroups)
        {
            var computed = SpcMath.ComputeLimits(baselineMeans, baselineRanges, chart.ChartType, size, baselineRangeValid);
            if (computed is null) return null;
            chart.CenterLine = computed.CenterLine; chart.UpperControlLimit = computed.UpperControlLimit;
            chart.LowerControlLimit = computed.LowerControlLimit; chart.RangeCenter = computed.RangeCenter;
            chart.RangeUpperControlLimit = computed.RangeUpperControlLimit; chart.RangeLowerControlLimit = computed.RangeLowerControlLimit;
            chart.LimitsEstablishedTs = now;
            // 按产品/设备/工艺版本留档基线，跨版本可追溯且互不复用。
            var baselineExists = await runtime.SpcBaselines.AnyAsync(x => x.ChartId == chart.Id && x.Revision == chart.Revision
                && x.ProductId == chart.ProductId && x.DeviceId == chart.DeviceId && x.ProcessVersion == chart.ProcessVersion, ct);
            if (!baselineExists)
            {
                runtime.SpcBaselines.Add(new SpcBaseline
                {
                    ChartId = chart.Id, Revision = chart.Revision, ProductId = chart.ProductId, DeviceId = chart.DeviceId,
                    ProcessVersion = chart.ProcessVersion, EstablishedTs = now, SubgroupCount = baselineMeans.Length,
                    CenterLine = computed.CenterLine, UpperControlLimit = computed.UpperControlLimit, LowerControlLimit = computed.LowerControlLimit,
                    RangeCenter = computed.RangeCenter, RangeUpperControlLimit = computed.RangeUpperControlLimit,
                    RangeLowerControlLimit = computed.RangeLowerControlLimit, SigmaWithin = computed.SigmaWithin
                });
            }
            await using var config = await configFactory.CreateDbContextAsync(ct);
            await config.SpcCharts.Where(x => x.Id == chart.Id && x.Revision == chart.Revision)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.CenterLine, computed.CenterLine)
                    .SetProperty(x => x.UpperControlLimit, computed.UpperControlLimit)
                    .SetProperty(x => x.LowerControlLimit, computed.LowerControlLimit)
                    .SetProperty(x => x.RangeCenter, computed.RangeCenter)
                    .SetProperty(x => x.RangeUpperControlLimit, computed.RangeUpperControlLimit)
                    .SetProperty(x => x.RangeLowerControlLimit, computed.RangeLowerControlLimit)
                    .SetProperty(x => x.LimitsEstablishedTs, now), ct);
            return computed;
        }

        var provisional = SpcMath.ComputeLimits(historicalMeans, historicalRanges, chart.ChartType, size, historicalRangeValid);
        return provisional is null ? null : provisional with { Provisional = true };
    }

    private async Task SyncViolationsAsync(RuntimeDbContext runtime, SpcChart chart, SpcSample sample,
        IReadOnlyList<SpcViolationRule> currentRules, SpcLimits? limits, long now, CancellationToken ct)
    {
        var active = await runtime.SpcViolations.Where(x => x.ChartId == chart.Id && x.RecoveredTs == null).ToListAsync(ct);
        // 基线建立中的命中默认只是预警；基线建立后同一规则若仍命中，则升级为正式报警。
        var warningOnly = limits?.Provisional == true && !chart.AlarmDuringBaseline;
        var stillActive = new List<SpcViolation>();
        var recover = new List<SpcViolation>();
        foreach (var violation in active)
        {
            if (currentRules.Contains(violation.Rule) && !(violation.IsProvisional && !warningOnly))
            {
                stillActive.Add(violation);
                continue;
            }
            violation.RecoveredTs = now;
            recover.Add(violation);
            if (violation.AlarmEventId is int alarmId)
            {
                var alarm = await runtime.AlarmEvents.FirstOrDefaultAsync(x => x.Id == alarmId, ct);
                if (alarm is not null && alarm.EndTs is null)
                {
                    alarm.EndTs = now; alarm.EndReason = "SPC 恢复";
                    runtime.AlarmActivities.Add(new AlarmActivity
                    {
                        AlarmEventId = alarm.Id, Ts = now, User = "spc-monitor", Action = "recover",
                        Note = $"SPC 恢复：{chart.Name} · {SpcRuleText.Label(violation.Rule)}"
                    });
                    await AlarmEventOutboxWriter.AddAsync(runtime, alarm, "recover", now, ct);
                }
            }
        }

        var raise = new List<AlarmEvent>();
        var newViolations = 0;
        foreach (var rule in currentRules)
        {
            if (stillActive.Any(x => x.Rule == rule)) continue;
            // 极差规则的越限值是极差，均值规则才是子组均值；报警详情带上当时的控制限。
            var value = rule == SpcViolationRule.RangeBeyondLimit ? sample.Range : sample.Mean;
            var detailZh = limits is null ? "" : SpcRuleText.DetailZh(rule, value, limits);
            var detailEn = limits is null ? "" : SpcRuleText.DetailEn(rule, value, limits);
            var label = SpcRuleText.Label(rule);
            var labelEn = SpcRuleText.LabelEn(rule);
            string message, messageEn;
            if (warningOnly)
            {
                message = string.IsNullOrEmpty(detailZh)
                    ? $"SPC 预警：{chart.Name} · {label}"
                    : $"SPC 预警：{chart.Name} · {label}（{detailZh}）";
                messageEn = string.IsNullOrEmpty(detailEn)
                    ? $"SPC warning: {chart.Name} - {labelEn}"
                    : $"SPC warning: {chart.Name} - {labelEn} ({detailEn})";
            }
            else
            {
                message = string.IsNullOrEmpty(detailZh)
                    ? $"SPC 失控：{chart.Name} · {label}"
                    : $"SPC 失控：{chart.Name} · {label}（{detailZh}）";
                messageEn = string.IsNullOrEmpty(detailEn)
                    ? $"SPC out of control: {chart.Name} - {labelEn}"
                    : $"SPC out of control: {chart.Name} - {labelEn} ({detailEn})";
            }
            AlarmEvent? alarm = null;
            if (!warningOnly)
            {
                alarm = new AlarmEvent
                {
                    TagId = chart.TagId,
                    Level = chart.FormalAlarmLevel ?? (rule == SpcViolationRule.Beyond3Sigma ? AlarmLevel.Critical : AlarmLevel.Warning),
                    Category = AlarmCategory.Process, Consequence = AlarmConsequence.Major,
                    Value = value, StartTs = sample.Ts, Message = Truncate(message, 500), MessageEn = Truncate(messageEn, 500)
                };
                runtime.AlarmEvents.Add(alarm);
                await AlarmEventOutboxWriter.AddAsync(runtime, alarm, "raise", now, ct);
                await SaveWithRetryAsync(runtime, ct);
                runtime.AlarmActivities.Add(new AlarmActivity
                {
                    AlarmEventId = alarm.Id, Ts = now, User = "spc-monitor", Action = "raise", Note = message
                });
            }
            var violation = new SpcViolation
            {
                ChartId = chart.Id, Revision = chart.Revision, SampleId = sample.Id, Rule = rule,
                Ts = sample.Ts, AlarmEventId = alarm?.Id, Message = Truncate(message, 300), IsProvisional = warningOnly
            };
            runtime.SpcViolations.Add(violation);
            newViolations++;
            if (alarm is not null) raise.Add(alarm);
        }
        if (recover.Count > 0 || raise.Count > 0 || newViolations > 0) await SaveWithRetryAsync(runtime, ct);

        foreach (var violation in recover)
            if (violation.AlarmEventId is int alarmId)
                await NotifySafeAsync(violation.ChartId, alarmId, "recover", ct);
        foreach (var alarm in raise)
            await NotifySafeAsync(chart.Id, alarm.Id, "raise", ct);
    }

    // 图被停用/删除或配置修订变化后，把旧的活动违规和报警恢复，避免永久挂起。
    private async Task RecoverStaleAsync(long now, CancellationToken ct)
    {
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        await using var config = await configFactory.CreateDbContextAsync(ct);
        var charts = await config.SpcCharts.AsNoTracking().ToDictionaryAsync(x => x.Id, ct);
        var knownIds = charts.Keys.ToArray();

        var active = await runtime.SpcViolations.Where(x => x.RecoveredTs == null).ToListAsync(ct);
        var recovered = new List<int>();
        var changed = false;
        foreach (var violation in active)
        {
            var chart = charts.GetValueOrDefault(violation.ChartId);
            if (chart is { Enabled: true } && chart.Revision == violation.Revision) continue;
            violation.RecoveredTs = now;
            changed = true;
            if (violation.AlarmEventId is int alarmId)
            {
                recovered.Add(alarmId);
                var alarm = await runtime.AlarmEvents.FirstOrDefaultAsync(x => x.Id == alarmId, ct);
                if (alarm is not null && alarm.EndTs is null)
                {
                    alarm.EndTs = now; alarm.EndReason = "SPC 控制图停用或删除";
                    runtime.AlarmActivities.Add(new AlarmActivity
                    {
                        AlarmEventId = alarm.Id, Ts = now, User = "spc-monitor", Action = "recover",
                        Note = "SPC 控制图停用、删除或采样口径已变化"
                    });
                    await AlarmEventOutboxWriter.AddAsync(runtime, alarm, "recover", now, ct);
                }
            }
        }
        if (changed) await SaveWithRetryAsync(runtime, ct);

        // 清理已删除控制图（包括级联删除测点后消失的图）留下的运行库数据。
        if (knownIds.Length == 0)
        {
            await runtime.SpcSamples.ExecuteDeleteAsync(ct);
            await runtime.SpcViolations.ExecuteDeleteAsync(ct);
        }
        else
        {
            await runtime.SpcSamples.Where(x => !knownIds.Contains(x.ChartId)).ExecuteDeleteAsync(ct);
            await runtime.SpcViolations.Where(x => !knownIds.Contains(x.ChartId)).ExecuteDeleteAsync(ct);
        }

        foreach (var alarmId in recovered) await NotifySafeAsync(0, alarmId, "recover", ct);
    }

    // SQLite 写锁是短时的，遇到 busy 用退避重试，避免偶尔一次争用就丢掉整个子组。
    private static async Task SaveWithRetryAsync(DbContext db, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { await db.SaveChangesAsync(ct); return; }
            catch (DbUpdateException ex) when (attempt < 5 && IsBusy(ex))
            {
                await Task.Delay(200 * attempt, ct);
            }
        }
    }

    private static bool IsBusy(DbUpdateException ex) =>
        ex.InnerException is SqliteException sqlite && sqlite.SqliteErrorCode is 5 or 6;

    private async Task NotifySafeAsync(int chartId, int alarmId, string action, CancellationToken ct)
    {
        try
        {
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var alarm = await runtime.AlarmEvents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == alarmId, ct);
            if (alarm is not null) await notifier.PublishAlarmAsync(alarm, action, ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "SPC 报警推送失败：图 {ChartId} / 报警 {AlarmId}", chartId, alarmId);
        }
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken).ContinueWith(_ => { });
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (!stoppingToken.IsCancellationRequested)
        {
            if (role.IsActive)
            {
                try { await SampleOnceAsync(ScadaTime.NowMs(), stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception ex) { logger.LogWarning(ex, "SPC 采样失败"); }
            }
            if (!await timer.WaitForNextTickAsync(stoppingToken)) break;
        }
    }
}
