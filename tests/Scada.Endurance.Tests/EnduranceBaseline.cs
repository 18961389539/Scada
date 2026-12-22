using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Scada.Endurance.Tests;

/// <summary>某一采集周期的设备占比（固定负载分布，三档合计 100%）。</summary>
public sealed record PollIntervalShare(int IntervalMs, int DevicePercent);

/// <summary>
/// 统一的工业级性能验收基准（评审建议五）。
/// 三档正式规模与 regression 冒烟档共用一张基准表：档位规模、持续时长、CPU/内存/页面实时延迟阈值、
/// 零容忍门（未解释数据丢失/重复控制/未处理异常/进程崩溃）以及固定负载口径
/// （测点采集周期分布、历史存储比例、变化率、初始数据库规模、模拟网络延迟）。
/// 任何调整都必须同步更新 <c>docs/quality/endurance-testing.md</c> 与基线标定记录，
/// 报告通过 <see cref="WorkloadFingerprint"/> 标明本次结果对应的固定负载版本，确保跨版本可比。
/// </summary>
public sealed record EnduranceBaseline(
    EnduranceScale Scale,
    string Name,
    int Devices,
    int Tags,
    int RealtimeClients,
    TimeSpan Duration,
    double CpuPercentLimit,
    double SteadyMemoryGrowthLimit,
    double PageRealtimeP95LimitMs,
    int UnexplainedDataLossLimit,
    int DuplicateControlLimit,
    int UnhandledExceptionLimit,
    int ProcessCrashLimit,
    IReadOnlyList<PollIntervalShare> PollIntervalDistribution,
    int HistoryStoragePercent,
    int ChangeRatePercent,
    int HistoryDatabaseInitialRows,
    int NetworkLatencyMs)
{
    /// <summary>稳态内存增长上限：最后窗口相对基准窗口增长 ≤10%。</summary>
    public const double MaxSteadyMemoryGrowth = 0.10;

    public int HistoryTags => Tags * HistoryStoragePercent / 100;

    public int TagsPerDevice => Math.Max(1, Tags / Devices);

    /// <summary>按设备占比加权的平均采集轮询频率（次/秒/设备）。</summary>
    public double AveragePollsPerSecond => PollIntervalDistribution.Sum(x => x.DevicePercent / 100d * 1000d / x.IntervalMs);

    /// <summary>全部测点的理论采样速率（样本/秒）。</summary>
    public double TagSamplesPerSecond => Tags * AveragePollsPerSecond;

    /// <summary>按“固定变化率”折算的归档写入速率（行/秒）。</summary>
    public double HistoryRowsPerSecond => HistoryTags * (ChangeRatePercent / 100d) * AveragePollsPerSecond;

    public double HistoryRowsPerHour => HistoryRowsPerSecond * 3600d;

    public string PollIntervalSummary => string.Join(" + ", PollIntervalDistribution.Select(x =>
        string.Create(CultureInfo.InvariantCulture, $"{x.IntervalMs}ms×{x.DevicePercent}%")));

    /// <summary>
    /// 固定负载指纹：对档位规模、周期分布、归档比例、变化率、数据库初值、网络延迟做规范化摘要。
    /// 版本间对比时先比较指纹；指纹不同代表负载口径已变，结果不可直接对比。
    /// </summary>
    public string WorkloadFingerprint
    {
        get
        {
            var canonical = string.Create(CultureInfo.InvariantCulture,
                $"{Scale}|devices={Devices}|tags={Tags}|clients={RealtimeClients}|durationH={Duration.TotalHours:0.###}|" +
                $"poll={string.Join(",", PollIntervalDistribution.Select(x => $"{x.IntervalMs}@{x.DevicePercent}"))}|" +
                $"historyPct={HistoryStoragePercent}|changePct={ChangeRatePercent}|dbRows={HistoryDatabaseInitialRows}|netMs={NetworkLatencyMs}");
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
            return Convert.ToHexString(hash, 0, 8);
        }
    }

    public static EnduranceBaseline For(EnduranceScale scale) => scale switch
    {
        EnduranceScale.Regression => new EnduranceBaseline(
            scale, "回归冒烟", Devices: 2, Tags: 40, RealtimeClients: 2, Duration: TimeSpan.FromSeconds(6),
            CpuPercentLimit: 85, SteadyMemoryGrowthLimit: MaxSteadyMemoryGrowth, PageRealtimeP95LimitMs: 500,
            UnexplainedDataLossLimit: 0, DuplicateControlLimit: 0, UnhandledExceptionLimit: 0, ProcessCrashLimit: 0,
            PollIntervalDistribution: [new PollIntervalShare(100, 100)],
            HistoryStoragePercent: 50, ChangeRatePercent: 20, HistoryDatabaseInitialRows: 0, NetworkLatencyMs: 0),
        EnduranceScale.Small => new EnduranceBaseline(
            scale, "小型", Devices: 10, Tags: 1_000, RealtimeClients: 3, Duration: TimeSpan.FromHours(8),
            CpuPercentLimit: 40, SteadyMemoryGrowthLimit: MaxSteadyMemoryGrowth, PageRealtimeP95LimitMs: 300,
            UnexplainedDataLossLimit: 0, DuplicateControlLimit: 0, UnhandledExceptionLimit: 0, ProcessCrashLimit: 0,
            PollIntervalDistribution: [new PollIntervalShare(500, 30), new PollIntervalShare(1_000, 50), new PollIntervalShare(2_000, 20)],
            HistoryStoragePercent: 50, ChangeRatePercent: 20, HistoryDatabaseInitialRows: 0, NetworkLatencyMs: 5),
        EnduranceScale.Medium => new EnduranceBaseline(
            scale, "中型", Devices: 50, Tags: 10_000, RealtimeClients: 10, Duration: TimeSpan.FromHours(72),
            CpuPercentLimit: 60, SteadyMemoryGrowthLimit: MaxSteadyMemoryGrowth, PageRealtimeP95LimitMs: 500,
            UnexplainedDataLossLimit: 0, DuplicateControlLimit: 0, UnhandledExceptionLimit: 0, ProcessCrashLimit: 0,
            PollIntervalDistribution: [new PollIntervalShare(1_000, 30), new PollIntervalShare(2_000, 40), new PollIntervalShare(5_000, 30)],
            HistoryStoragePercent: 50, ChangeRatePercent: 20, HistoryDatabaseInitialRows: 0, NetworkLatencyMs: 10),
        EnduranceScale.Large => new EnduranceBaseline(
            scale, "大型", Devices: 200, Tags: 50_000, RealtimeClients: 30, Duration: TimeSpan.FromHours(168),
            CpuPercentLimit: 70, SteadyMemoryGrowthLimit: MaxSteadyMemoryGrowth, PageRealtimeP95LimitMs: 1_000,
            UnexplainedDataLossLimit: 0, DuplicateControlLimit: 0, UnhandledExceptionLimit: 0, ProcessCrashLimit: 0,
            PollIntervalDistribution: [new PollIntervalShare(2_000, 20), new PollIntervalShare(5_000, 40), new PollIntervalShare(10_000, 40)],
            HistoryStoragePercent: 50, ChangeRatePercent: 20, HistoryDatabaseInitialRows: 0, NetworkLatencyMs: 20),
        _ => throw new ArgumentOutOfRangeException(nameof(scale), scale, "未知的长时测试档位")
    };
}