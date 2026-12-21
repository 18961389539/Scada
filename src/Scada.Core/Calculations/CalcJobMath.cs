using System.Globalization;
using System.Text.Json;
using Scada.Core.Entities;

namespace Scada.Core.Calculations;

public readonly record struct JobSample(double Value, bool Good, long Ts, bool Simulated = false);
public sealed record TouPeriod(string Band, string Start, string End);
public sealed record PendingScriptWrite(Guid CommandId, double Value);

// 本次采样输入的质量处理方式：Measured=当前好值实测；Hold=沿用最后好值（估算）；Zero=坏质量按 0；Skip=该区间不计算。
public enum InputTreatment { Measured = 0, Hold = 1, Zero = 2, Skip = 3 }

// 计算任务的持久化运行状态（序列化为 CalcJobState.StateJson）。
public sealed class JobRuntimeState
{
    public Dictionary<string, double> Values { get; set; } = new();
    public double? LastRaw { get; set; }
    public long? LastTs { get; set; }
    public double? LastValue { get; set; }
    public double? LastGood { get; set; }
    public long? LastGoodTs { get; set; }
    public bool? LastRunning { get; set; }
    public string PeriodKey { get; set; } = "";
    public long PeriodStartTs { get; set; }
    public double MaintenanceBase { get; set; }
    public Dictionary<int, double> LastWrites { get; set; } = new();
    public Dictionary<int, PendingScriptWrite> PendingWrites { get; set; } = new();
    public string? LastEvent { get; set; }
    public Dictionary<int, double> Samples { get; set; } = new();
    public bool ChangePending { get; set; }
    public long LastFireTs { get; set; }
    public long AlarmCursor { get; set; }
    public bool PeriodIncludesSimulation { get; set; }
    // 上一笔用于积分/保持/启停的样本是否来自仿真，避免仿真增量在复位后洗入终身官方累计。
    public bool LastRawSimulated { get; set; }
    public bool LastValueSimulated { get; set; }
    public bool LastGoodSimulated { get; set; }
    public bool LastRunningSimulated { get; set; }
    // 最后一次好值输入的采样时刻（输入自身时间，不是引擎 tick 时间），用于在累计值旁标注“最后有效输入时间”。
    public long? LastGoodInputTs { get; set; }
    // 本周期输入质量处理的累计时长（秒）：保持=沿用好值估算，按零=坏质量按 0，跳过=该区间未计算。随周期复位清零。
    public double PeriodHoldSec { get; set; }
    public double PeriodZeroSec { get; set; }
    public double PeriodSkipSec { get; set; }

    public double Get(string key) => Values.GetValueOrDefault(key);
    public void Add(string key, double delta) => Values[key] = Values.GetValueOrDefault(key) + delta;
}

public sealed record PeriodSnapshot(string PeriodKey, long PeriodStartTs, Dictionary<string, double> Values, bool IncludesSimulation = false,
    double HoldSec = 0, double ZeroSec = 0, double SkipSec = 0)
{
    // 该周期累计量是否含估算（保持/按零）或跳过成分；报表据此在列上标注。
    public bool ContainsEstimate => HoldSec > 0 || ZeroSec > 0 || SkipSec > 0;
}

public static class CalcJobMath
{
    public static readonly string[] Bands = ["sharp", "peak", "flat", "valley"];

    // 每类任务的固定输出（脚本的输出由 @名称 决定）。
    public static IReadOnlyList<string> Outputs(CalcJobKind kind) => kind switch
    {
        CalcJobKind.Accumulator => ["total", "period"],
        CalcJobKind.RunHours => ["hours", "periodHours", "starts", "periodStarts", "sinceMaintenance", "maintenanceDue"],
        CalcJobKind.Energy => ["total", "period", "period_sharp", "period_peak", "period_flat", "period_valley"],
        _ => []
    };

    public static bool IsPeriodKey(string key) => key.StartsWith("period", StringComparison.Ordinal);

    // 有效输入值：好且未过期则取当前值；否则按坏质量策略处理。返回 null 表示该时刻值未知。
    public static double? Effective(CalcJob job, JobRuntimeState state, JobSample? sample, long now)
    {
        var maxGap = Math.Max(1, job.MaxGapSec) * 1000L;
        if (sample is { Good: true } s && double.IsFinite(s.Value) && now - s.Ts <= maxGap)
        {
            state.LastGood = s.Value; state.LastGoodTs = now; state.LastGoodSimulated = s.Simulated;
            state.LastGoodInputTs = s.Ts;
            TrackTreatment(job, state, InputTreatment.Measured, now);
            return s.Value;
        }
        switch (job.BadQuality)
        {
            case BadQualityPolicy.Hold when CanHold(state, sample, now, maxGap):
                TrackTreatment(job, state, InputTreatment.Hold, now);
                return state.LastGood;
            case BadQualityPolicy.Zero:
                TrackTreatment(job, state, InputTreatment.Zero, now);
                return 0;
            default:
                TrackTreatment(job, state, InputTreatment.Skip, now);
                return null;
        }
    }

    // 按两次采样间隔累计本周期各类质量处理的时长（秒）；间隔超过最大允许间隔（如断电中断）不计，避免把停机算成估算。
    private static void TrackTreatment(CalcJob job, JobRuntimeState state, InputTreatment treatment, long now)
    {
        if (treatment == InputTreatment.Measured || state.LastTs is not long last) return;
        var dt = (now - last) / 1000.0;
        if (dt <= 0 || dt > Math.Max(1, job.MaxGapSec)) return;
        if (treatment == InputTreatment.Hold) state.PeriodHoldSec += dt;
        else if (treatment == InputTreatment.Zero) state.PeriodZeroSec += dt;
        else state.PeriodSkipSec += dt;
    }

    // 仿真到正式的过渡不用上一笔仿真样本做 Hold；正式到仿真同样不桥接。样本缺失时也不保持仿真值。
    private static bool CanHold(JobRuntimeState state, JobSample? sample, long now, long maxGap) =>
        state.LastGoodTs is long t && now - t <= maxGap && state.LastGood is not null
        && state.LastGoodSimulated == (sample?.Simulated ?? false);

    private static bool CurrentSimulated(CalcJob job, JobRuntimeState state, JobSample? sample)
    {
        if (sample is { Good: true } s && double.IsFinite(s.Value)) return s.Simulated;
        if (job.BadQuality == BadQualityPolicy.Hold) return state.LastGoodSimulated;
        return sample is { Simulated: true };
    }

    // 仿真增量只计入周期量，不写入终身官方累计。
    private static void Credit(JobRuntimeState state, string official, string period, double increment, bool simulated)
    {
        if (increment == 0) return;
        if (!simulated) state.Add(official, increment);
        state.Add(period, increment);
    }

    // 累计器：脉冲计数（处理满量程回绕与复位）或瞬时流量梯形积分。返回本次增量。
    public static double Accumulate(CalcJob job, JobRuntimeState state, JobSample? sample, long now)
    {
        double increment = 0;
        if (job.Mode == AccumulatorMode.Pulse)
        {
            // 计数器在设备里持续累加，坏质量期间不更新基准，恢复后的差值自然补上这段时间。
            if (sample is not { Good: true } s || !double.IsFinite(s.Value)) return 0;
            var raw = s.Value;
            if (state.LastRaw is double last && state.LastRawSimulated == s.Simulated)
            {
                var delta = raw - last;
                if (delta < 0)
                {
                    if (job.CounterMax is double max && max > 0 && last > max / 2 && raw < max / 2)
                    { delta = max - last + raw + 1; state.LastEvent = $"计数器回绕 {last}→{raw}"; }
                    else
                    { delta = Math.Max(0, raw); state.LastEvent = $"计数器复位 {last}→{raw}"; }
                }
                if (job.MaxDelta is double limit && delta > limit) { state.LastEvent = $"增量 {delta} 超过上限 {limit}，已丢弃"; delta = 0; }
                increment = delta * job.Factor;
            }
            state.LastRaw = raw; state.LastRawSimulated = s.Simulated;
            Credit(state, "total", "period", increment, s.Simulated);
            return increment;
        }
        increment = Integrate(job, state, sample, now, out _);
        Credit(state, "total", "period", increment, CurrentSimulated(job, state, sample));
        return increment;
    }

    // 梯形积分（流量/功率）：前后两次有效值都存在且间隔不超过 MaxGapSec 才计入；坏质量按 BadQuality 策略取值（Hold 会用上一好值桥接）；负值按 0 处理。
    public static double Integrate(CalcJob job, JobRuntimeState state, JobSample? sample, long now, out long midpoint)
    {
        midpoint = now;
        var value = Effective(job, state, sample, now);
        var simulated = CurrentSimulated(job, state, sample);
        double increment = 0;
        if (value is double v && state.LastValue is double previous && state.LastTs is long lastTs && state.LastValueSimulated == simulated)
        {
            var dt = (now - lastTs) / 1000.0;
            if (dt > 0 && dt <= Math.Max(1, job.MaxGapSec))
            {
                increment = Math.Max(0, (previous + v) / 2 * dt * job.Factor);
                midpoint = lastTs + (now - lastTs) / 2;
            }
        }
        state.LastValue = value; state.LastTs = now;
        if (value is not null) state.LastValueSimulated = simulated;
        return increment;
    }

    public static double Energy(CalcJob job, JobRuntimeState state, JobSample? sample, long now, IReadOnlyList<TouPeriod> tou, TimeZoneInfo zone)
    {
        var increment = Integrate(job, state, sample, now, out var midpoint);
        if (increment <= 0) return 0;
        var simulated = state.LastValueSimulated;
        Credit(state, "total", "period", increment, simulated);
        state.Add("period_" + Band(tou, TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(midpoint), zone).TimeOfDay), increment);
        return increment;
    }

    // 运行小时与启停次数：按上一时刻的运行状态累计区间时长；状态未知（坏质量且策略为 Skip）时不累计也不计启停。
    public static void RunHours(CalcJob job, JobRuntimeState state, JobSample? sample, long now)
    {
        var value = Effective(job, state, sample, now);
        var simulated = CurrentSimulated(job, state, sample);
        bool? running = value is double v ? v > job.RunThreshold : null;
        if (state.LastRunning == true && state.LastTs is long lastTs && state.LastRunningSimulated == simulated)
        {
            var dt = (now - lastTs) / 1000.0;
            if (dt > 0 && dt <= Math.Max(1, job.MaxGapSec))
            {
                if (!simulated) state.Add("hours", dt / 3600);
                state.Add("periodHours", dt / 3600);
            }
        }
        if (running == true && state.LastRunning == false && state.LastRunningSimulated == simulated)
        {
            if (!simulated) state.Add("starts", 1);
            state.Add("periodStarts", 1);
        }
        if (running is not null) { state.LastRunning = running; state.LastRunningSimulated = simulated; }
        else if (job.BadQuality == BadQualityPolicy.Skip) state.LastRunning = null;
        state.LastTs = now;
        var since = state.Get("hours") - state.MaintenanceBase;
        state.Values["sinceMaintenance"] = since;
        state.Values["maintenanceDue"] = job.MaintenanceHours is double limit && limit > 0 && since >= limit ? 1 : 0;
    }

    public static string Band(IReadOnlyList<TouPeriod> periods, TimeSpan local)
    {
        foreach (var period in periods)
        {
            var start = ParseTime(period.Start); var end = ParseTime(period.End);
            var inside = start <= end ? local >= start && local < end : local >= start || local < end;
            if (inside) return period.Band;
        }
        return "flat";
    }

    // 分时配置每次起停都会解析一遍，选项对象没必要每次新建（CA1869）。
    private static readonly JsonSerializerOptions TouJson = new(JsonSerializerDefaults.Web);

    public static IReadOnlyList<TouPeriod> ParseTou(string json)
    {
        var list = string.IsNullOrWhiteSpace(json) ? [] : JsonSerializer.Deserialize<List<TouPeriod>>(json, TouJson) ?? [];
        if (list.Count > 48) throw new TagExpressionException("分时时段最多 48 段");
        foreach (var p in list)
        {
            if (!Bands.Contains(p.Band)) throw new TagExpressionException($"分时类型须为 {string.Join("/", Bands)}");
            ParseTime(p.Start); ParseTime(p.End);
            if (p.Start == p.End) throw new TagExpressionException("分时时段起止不能相同");
        }
        return list;
    }

    public static TimeSpan ParseTime(string text) =>
        TimeSpan.TryParseExact(text?.Trim(), [@"hh\:mm", @"h\:mm"], CultureInfo.InvariantCulture, out var value) && value < TimeSpan.FromDays(1)
            ? value : throw new TagExpressionException($"时间格式须为 HH:mm：{text}");

    public static IReadOnlyList<TimeSpan> ParseShifts(string text)
    {
        var list = (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(ParseTime).Distinct().Order().ToList();
        if (list.Count is 0 or > 6) throw new TagExpressionException("班次起点须为 1～6 个 HH:mm");
        return list;
    }

    // 跨午夜班次窗口：返回包含 at 的班次标识与半开时间窗 [FromTs, ToTs)。
    // 班次起点排序后按本地时刻定位；08:00 之前如 02:00 属于前一日 20:00 开始的跨夜班。
    public static (string Key, long FromTs, long ToTs) ShiftWindow(string shiftStarts, long at, TimeZoneInfo zone)
    {
        var shifts = ParseShifts(shiftStarts);
        var local = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(at), zone).DateTime;
        var index = -1;
        for (var i = shifts.Count - 1; i >= 0; i--) if (shifts[i] <= local.TimeOfDay) { index = i; break; }
        DateTime start, end;
        if (index < 0)
        {
            start = local.Date.AddDays(-1) + shifts[^1];
            end = local.Date + shifts[0];
        }
        else
        {
            start = local.Date + shifts[index];
            end = index + 1 < shifts.Count ? local.Date + shifts[index + 1] : local.Date.AddDays(1) + shifts[0];
        }
        long ToUtc(DateTime value) => new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Unspecified), zone.GetUtcOffset(value)).ToUnixTimeMilliseconds();
        return (start.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), ToUtc(start), ToUtc(end));
    }

    // 当前所属复位周期：返回周期标识与周期起点（UTC 毫秒）。
    // 周期键必须显式用 InvariantCulture：ToString("yyyy-MM-dd") 走的是 CurrentCulture 的日历，
    // 区域设成泰语（佛历）或阿拉伯语（回历）时同一时刻会得到 2569-11-16 / 1448-06-05，
    // 与历史聚合键对不上，表现为班次/日/月累计在换机或改区域后"归零"。
    public static (string Key, long StartTs) Period(CalcJob job, long now, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(now), zone);
        DateTime start;
        string key;
        switch (job.ResetPeriod)
        {
            case CalcResetPeriod.Day: start = local.Date; key = start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); break;
            case CalcResetPeriod.Month: start = new DateTime(local.Year, local.Month, 1); key = start.ToString("yyyy-MM", CultureInfo.InvariantCulture); break;
            case CalcResetPeriod.Shift:
                var shifts = ParseShifts(job.ShiftStarts);
                var tod = local.TimeOfDay;
                var current = shifts.LastOrDefault(x => x <= tod, TimeSpan.MinValue);
                start = current == TimeSpan.MinValue ? local.Date.AddDays(-1) + shifts[^1] : local.Date + current;
                key = start.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture); break;
            default: return ("all", 0);
        }
        var offset = zone.GetUtcOffset(start);
        return (key, new DateTimeOffset(start, offset).ToUnixTimeMilliseconds());
    }

    // 周期切换：返回复位前快照并清零周期量。首次运行只记录周期，不复位。
    public static PeriodSnapshot? Roll(CalcJob job, JobRuntimeState state, long now, TimeZoneInfo zone)
    {
        var (key, start) = Period(job, now, zone);
        if (state.PeriodKey == "") { state.PeriodKey = key; state.PeriodStartTs = start; return null; }
        if (state.PeriodKey == key) return null;
        var snapshot = ResetPeriod(state, state.PeriodKey);
        state.PeriodKey = key; state.PeriodStartTs = start;
        return snapshot;
    }

    public static PeriodSnapshot ResetPeriod(JobRuntimeState state, string key)
    {
        var snapshot = new PeriodSnapshot(key, state.PeriodStartTs, new Dictionary<string, double>(state.Values), state.PeriodIncludesSimulation,
            state.PeriodHoldSec, state.PeriodZeroSec, state.PeriodSkipSec);
        foreach (var name in state.Values.Keys.Where(IsPeriodKey).ToList()) state.Values[name] = 0;
        state.PeriodIncludesSimulation = false;
        state.PeriodHoldSec = 0; state.PeriodZeroSec = 0; state.PeriodSkipSec = 0;
        return snapshot;
    }
}
