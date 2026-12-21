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
/// 长时间运行与故障注入测试的规模档位（评审项 16）。
/// 正式档位（Small/Medium/Large）按固定测试机、固定模拟器负载执行真实墙钟时长；
/// 环境变量只用于本地冒烟或复现，不能替代正式验收：
///   SCADA_ENDURANCE_SCALE=regression|small|medium|large
///   SCADA_ENDURANCE_DURATION_SECONDS=秒数（覆盖连续运行时长，拓扑不变）
///   SCADA_ENDURANCE_FAULT_CYCLES=次数（覆盖故障注入循环次数）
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

    public bool IsOfficialScale => Scale is EnduranceScale.Small or EnduranceScale.Medium or EnduranceScale.Large;

    /// <summary>未覆盖时长的正式档位运行，才按验收指标表的完整阈值判定。</summary>
    public bool FullAcceptance => IsOfficialScale && Duration >= StandardDuration;

    public int TagsPerDevice => Math.Max(1, TotalTags / Devices);

    public int EffectiveTagCount => TagsPerDevice * Devices;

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
                scale, "小型", Devices: 10, TotalTags: 1_000, WebClients: 2, HistoryTags: 500,
                StandardDuration: TimeSpan.FromHours(8), Duration: TimeSpan.FromHours(8),
                PollIntervalMs: 1_000, FaultCycles: 12, FloodRulesPerArea: 10, FloodRounds: 30,
                ControlOperations: 120, HistoryRecoverySamplesPerTag: 3),
            EnduranceScale.Medium => new EnduranceProfile(
                scale, "中型", Devices: 50, TotalTags: 10_000, WebClients: 10, HistoryTags: 5_000,
                StandardDuration: TimeSpan.FromHours(72), Duration: TimeSpan.FromHours(72),
                PollIntervalMs: 2_000, FaultCycles: 30, FloodRulesPerArea: 20, FloodRounds: 80,
                ControlOperations: 400, HistoryRecoverySamplesPerTag: 3),
            EnduranceScale.Large => new EnduranceProfile(
                scale, "大型", Devices: 200, TotalTags: 50_000, WebClients: 30, HistoryTags: 20_000,
                StandardDuration: TimeSpan.FromHours(168), Duration: TimeSpan.FromHours(168),
                PollIntervalMs: 5_000, FaultCycles: 60, FloodRulesPerArea: 50, FloodRounds: 200,
                ControlOperations: 1_000, HistoryRecoverySamplesPerTag: 3),
            _ => throw new ArgumentOutOfRangeException(nameof(scale), scale, "未知的长时测试档位")
        };

        var duration = durationOverride ?? profile.Duration;
        if (duration <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(durationOverride), "运行时长为正");
        var cycles = faultCyclesOverride ?? profile.FaultCycles;
        if (cycles < 1) throw new ArgumentOutOfRangeException(nameof(faultCyclesOverride), "故障循环次数至少为 1");
        return profile with { Duration = duration, FaultCycles = cycles };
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