namespace Scada.Endurance.Tests;

public enum EnduranceScale
{
    /// <summary>提交检查默认档：小规模拓扑 + 秒级时长，只验证功能与链路，不用于正式验收。</summary>
    Regression,
    Small,
    Medium,
    Large
}

/// <summary>
/// 运行结果的验收分类：
///   Regression —— 回归冒烟档（提交检查用，秒级，非正式验收）；
///   Debug      —— 正式档位被调试参数（时长/故障循环覆盖）缩短或改写，非正式验收；
///   Official   —— 正式验收档位按标准拓扑与完整墙钟时长运行，可参与正式验收判定。
/// </summary>
public enum EnduranceAcceptanceMode
{
    Regression,
    Debug,
    Official
}

/// <summary>
/// 长时间运行与故障注入测试的规模档位（评审项 16）。
/// 正式档位（Small/Medium/Large）按固定测试机、固定模拟器负载执行真实墙钟时长；
/// 环境变量只用于本地冒烟或复现，不能替代正式验收：
///   SCADA_ENDURANCE_SCALE=regression|small|medium|large
///   SCADA_ENDURANCE_DURATION_SECONDS=秒数（覆盖连续运行时长，拓扑不变；一旦覆盖即视为调试运行，非正式验收）
///   SCADA_ENDURANCE_FAULT_CYCLES=次数（覆盖故障注入循环次数；一旦覆盖即视为调试运行，非正式验收）
/// </summary>
public sealed record EnduranceProfile(
    EnduranceScale Scale,
    string Name,
    int Devices,
    int TotalTags,
    int WebClients,
    int HistoryTags,
    TimeSpan StandardDuration,
    TimeSpan Duration,
    int PollIntervalMs,
    int FaultCycles,
    int FloodRulesPerArea,
    int FloodRounds,
    int ControlOperations,
    int HistoryRecoverySamplesPerTag)
{
    public static EnduranceProfile Current { get; } = Load();

    /// <summary>小型/中型/大型三个正式档位（不代表本次运行一定是正式验收，需结合 <see cref="FullAcceptance"/>）。</summary>
    public bool IsOfficialScale => Scale is EnduranceScale.Small or EnduranceScale.Medium or EnduranceScale.Large;

    /// <summary>是否通过 SCADA_ENDURANCE_DURATION_SECONDS / FAULT_CYCLES 覆盖了标准参数。</summary>
    public bool DurationOverridden { get; init; }

    public bool FaultCyclesOverridden { get; init; }

    /// <summary>只要覆盖了时长或故障循环次数，即视为调试运行，不得展示为正式验收。</summary>
    public bool IsDebugOverride => DurationOverridden || FaultCyclesOverridden;

    /// <summary>未覆盖任何参数且连续运行时长达到档位标准时长的正式档位运行，才按验收指标表的完整阈值判定。</summary>
    public bool FullAcceptance => IsOfficialScale && !IsDebugOverride && Duration >= StandardDuration;

    /// <summary>验收分类：正式验收 / 调试运行（非正式验收）/ 回归冒烟（非正式验收）。</summary>
    public EnduranceAcceptanceMode AcceptanceMode =>
        !IsOfficialScale ? EnduranceAcceptanceMode.Regression
        : FullAcceptance ? EnduranceAcceptanceMode.Official
        : EnduranceAcceptanceMode.Debug;

    public string AcceptanceLabel => AcceptanceMode switch
    {
        EnduranceAcceptanceMode.Official => "正式验收",
        EnduranceAcceptanceMode.Debug => "调试运行（非正式验收）",
        _ => "回归冒烟（非正式验收）"
    };

    /// <summary>调试覆盖说明；正式验收/回归冒烟且无覆盖时为空字符串。</summary>
    public string OverrideSummary
    {
        get
        {
            if (!IsDebugOverride) return "";
            var parts = new List<string>(2);
            if (DurationOverridden)
                parts.Add($"运行时长覆盖为 {Duration.TotalSeconds:F1}s（档位标准 {StandardDuration.TotalHours:F0}h={StandardDuration.TotalSeconds:F0}s）");
            if (FaultCyclesOverridden)
                parts.Add($"故障注入循环覆盖为 {FaultCycles} 次");
            return string.Join("；", parts);
        }
    }

    public int TagsPerDevice => Math.Max(1, TotalTags / Devices);

    public int EffectiveTagCount => TagsPerDevice * Devices;

    /// <summary>本档位对应的工业级性能验收基准（规模、阈值与固定负载口径的唯一来源）。</summary>
    public EnduranceBaseline Baseline => EnduranceBaseline.For(Scale);

    /// <summary>固定负载指纹；报告与基线记录用它确认不同版本运行的是同一套负载。</summary>
    public string WorkloadFingerprint => Baseline.WorkloadFingerprint;

    /// <summary>固定测点采集周期分布（每台设备一个周期，按设备占比分配）。</summary>
    public IReadOnlyList<PollIntervalShare> PollIntervalDistribution => Baseline.PollIntervalDistribution;

    public string PollIntervalSummary => Baseline.PollIntervalSummary;

    public int HistoryStoragePercent => Baseline.HistoryStoragePercent;

    public int ChangeRatePercent => Baseline.ChangeRatePercent;

    public int HistoryDatabaseInitialRows => Baseline.HistoryDatabaseInitialRows;

    public int NetworkLatencyMs => Baseline.NetworkLatencyMs;

    /// <summary>正式档位 CPU 平均上限（小型 40% / 中型 60% / 大型 70%）；regression 返回宽松调试阈值 85%。</summary>
    public double CpuPercentLimit => Baseline.CpuPercentLimit;

    /// <summary>页面实时延迟 P95 上限：小型 300ms / 中型 500ms / 大型 1000ms。</summary>
    public double PageRealtimeP95LimitMs => Baseline.PageRealtimeP95LimitMs;

    /// <summary>按固定分布给第 deviceId 台设备（从 1 开始）分配采集周期；分配结果只取决于档位与设备序号。</summary>
    public int PollIntervalForDevice(int deviceId)
    {
        var index = Math.Clamp(deviceId - 1, 0, Math.Max(0, Devices - 1));
        var bucket = index * 100 / Math.Max(1, Devices);
        var cumulative = 0;
        foreach (var share in PollIntervalDistribution)
        {
            cumulative += share.DevicePercent;
            if (bucket < cumulative) return share.IntervalMs;
        }
        return PollIntervalDistribution[^1].IntervalMs;
    }

    public static EnduranceProfile Load()
    {
        var scaleText = Environment.GetEnvironmentVariable("SCADA_ENDURANCE_SCALE")?.Trim();
        var scale = string.IsNullOrEmpty(scaleText) ? EnduranceScale.Regression : ParseScale(scaleText);
        var durationSeconds = ParsePositiveInt("SCADA_ENDURANCE_DURATION_SECONDS");
        var faultCycles = ParsePositiveInt("SCADA_ENDURANCE_FAULT_CYCLES");
        return Create(scale,
            durationSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : null,
            faultCycles);
    }

    public static EnduranceProfile Create(EnduranceScale scale, TimeSpan? durationOverride = null, int? faultCyclesOverride = null)
    {
        var profile = scale switch
        {
            EnduranceScale.Regression => new EnduranceProfile(
                scale, "回归冒烟", Devices: 2, TotalTags: 40, WebClients: 2, HistoryTags: 20,
                StandardDuration: TimeSpan.FromSeconds(6), Duration: TimeSpan.FromSeconds(6),
                PollIntervalMs: 100, FaultCycles: 2, FloodRulesPerArea: 5, FloodRounds: 6,
                ControlOperations: 24, HistoryRecoverySamplesPerTag: 2),
            EnduranceScale.Small => new EnduranceProfile(
                scale, "小型", Devices: 10, TotalTags: 1_000, WebClients: 3, HistoryTags: 500,
                StandardDuration: TimeSpan.FromHours(8), Duration: TimeSpan.FromHours(8),
                PollIntervalMs: 1_000, FaultCycles: 12, FloodRulesPerArea: 10, FloodRounds: 30,
                ControlOperations: 120, HistoryRecoverySamplesPerTag: 3),
            EnduranceScale.Medium => new EnduranceProfile(
                scale, "中型", Devices: 50, TotalTags: 10_000, WebClients: 10, HistoryTags: 5_000,
                StandardDuration: TimeSpan.FromHours(72), Duration: TimeSpan.FromHours(72),
                PollIntervalMs: 2_000, FaultCycles: 30, FloodRulesPerArea: 20, FloodRounds: 80,
                ControlOperations: 400, HistoryRecoverySamplesPerTag: 3),
            EnduranceScale.Large => new EnduranceProfile(
                scale, "大型", Devices: 200, TotalTags: 50_000, WebClients: 30, HistoryTags: 25_000,
                StandardDuration: TimeSpan.FromHours(168), Duration: TimeSpan.FromHours(168),
                PollIntervalMs: 5_000, FaultCycles: 60, FloodRulesPerArea: 50, FloodRounds: 200,
                ControlOperations: 1_000, HistoryRecoverySamplesPerTag: 3),
            _ => throw new ArgumentOutOfRangeException(nameof(scale), scale, "未知的长时测试档位")
        };

        var duration = durationOverride ?? profile.Duration;
        if (duration <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(durationOverride), "运行时长为正");
        var cycles = faultCyclesOverride ?? profile.FaultCycles;
        if (cycles < 1) throw new ArgumentOutOfRangeException(nameof(faultCyclesOverride), "故障循环次数至少为 1");
        return profile with
        {
            Duration = duration,
            FaultCycles = cycles,
            DurationOverridden = durationOverride is not null,
            FaultCyclesOverridden = faultCyclesOverride is not null
        };
    }

    public static EnduranceScale ParseScale(string text) => text.Trim().ToLowerInvariant() switch
    {
        "regression" or "smoke" or "ci" => EnduranceScale.Regression,
        "small" or "s" => EnduranceScale.Small,
        "medium" or "m" => EnduranceScale.Medium,
        "large" or "l" => EnduranceScale.Large,
        _ => throw new ArgumentException($"SCADA_ENDURANCE_SCALE 无效：{text}（可选 regression/small/medium/large）", nameof(text))
    };

    private static int? ParsePositiveInt(string name)
    {
        var text = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (!int.TryParse(text, out var value) || value <= 0)
            throw new ArgumentException($"环境变量 {name} 必须是正整数，实际为 {text}");
        return value;
    }
}