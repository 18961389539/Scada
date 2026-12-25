namespace Scada.Endurance.Tests;

/// <summary>
/// 统一的工业级性能验收基准（评审建议五）回归网：
/// 锁定三档规模、持续时长、CPU/内存/页面实时延迟阈值与零容忍门，
/// 锁定测点采集周期分布、历史存储比例、变化率、初始数据库规模、模拟网络延迟及负载指纹，
/// 防止后续改动在无感知的情况下改变对比口径。
/// </summary>
public sealed class EnduranceBaselineTests
{
    private const string TestCommit = "0123456789abcdef0123456789abcdef01234567";

    [Theory]
    [InlineData(EnduranceScale.Small, 10, 1_000, 3, 8, 40, 0.10, 300)]
    [InlineData(EnduranceScale.Medium, 50, 10_000, 10, 72, 60, 0.10, 500)]
    [InlineData(EnduranceScale.Large, 200, 50_000, 30, 168, 70, 0.10, 1_000)]
    public void OfficialScalesMatchTheUnifiedAcceptanceBaseline(
        EnduranceScale scale, int devices, int tags, int clients, int hours,
        double cpuLimit, double memoryGrowthLimit, double pageLatencyLimit)
    {
        var baseline = EnduranceBaseline.For(scale);
        var profile = EnduranceProfile.Create(scale);

        Assert.Equal(devices, baseline.Devices);
        Assert.Equal(tags, baseline.Tags);
        Assert.Equal(clients, baseline.RealtimeClients);
        Assert.Equal(TimeSpan.FromHours(hours), baseline.Duration);
        Assert.Equal(cpuLimit, baseline.CpuPercentLimit);
        Assert.Equal(memoryGrowthLimit, baseline.SteadyMemoryGrowthLimit);
        Assert.Equal(pageLatencyLimit, baseline.PageRealtimeP95LimitMs);
        Assert.Equal(0, baseline.UnexplainedDataLossLimit);
        Assert.Equal(0, baseline.DuplicateControlLimit);
        Assert.Equal(0, baseline.UnhandledExceptionLimit);
        Assert.Equal(0, baseline.ProcessCrashLimit);

        // 档位定义必须与基准表一致（基准表是唯一来源）。
        Assert.Equal(devices, profile.Devices);
        Assert.Equal(tags, profile.TotalTags);
        Assert.Equal(clients, profile.WebClients);
        Assert.Equal(TimeSpan.FromHours(hours), profile.StandardDuration);
        Assert.Equal(cpuLimit, profile.CpuPercentLimit);
        Assert.Equal(pageLatencyLimit, profile.PageRealtimeP95LimitMs);
        Assert.Equal(baseline.HistoryTags, profile.HistoryTags);
        Assert.Equal(baseline.WorkloadFingerprint, profile.WorkloadFingerprint);
    }

    [Fact]
    public void FixedWorkloadParametersAreExplicitAndComparableAcrossVersions()
    {
        var small = EnduranceBaseline.For(EnduranceScale.Small);
        var medium = EnduranceBaseline.For(EnduranceScale.Medium);
        var large = EnduranceBaseline.For(EnduranceScale.Large);

        // 固定历史存储比例 50%：500/5,000/25,000 个归档点。
        Assert.Equal(50, small.HistoryStoragePercent);
        Assert.Equal(50, medium.HistoryStoragePercent);
        Assert.Equal(50, large.HistoryStoragePercent);
        Assert.Equal(500, small.HistoryTags);
        Assert.Equal(5_000, medium.HistoryTags);
        Assert.Equal(25_000, large.HistoryTags);

        // 固定变化率 20%、空库起步（初始 0 行）、固定模拟网络延迟 5/10/20ms。
        Assert.All(new[] { small, medium, large }, b =>
        {
            Assert.Equal(20, b.ChangeRatePercent);
            Assert.Equal(0, b.HistoryDatabaseInitialRows);
        });
        Assert.Equal(5, small.NetworkLatencyMs);
        Assert.Equal(10, medium.NetworkLatencyMs);
        Assert.Equal(20, large.NetworkLatencyMs);

        // 测点采集周期分布：每档占比合计 100%，且每台设备都能按确定性规则分到周期。
        Assert.Equal([500, 1_000, 2_000], small.PollIntervalDistribution.Select(x => x.IntervalMs));
        Assert.Equal([30, 50, 20], small.PollIntervalDistribution.Select(x => x.DevicePercent));
        Assert.Equal([1_000, 2_000, 5_000], medium.PollIntervalDistribution.Select(x => x.IntervalMs));
        Assert.Equal([2_000, 5_000, 10_000], large.PollIntervalDistribution.Select(x => x.IntervalMs));
        foreach (var baseline in new[] { small, medium }) Assert.Equal(100, baseline.PollIntervalDistribution.Sum(x => x.DevicePercent));
        Assert.Equal(100, large.PollIntervalDistribution.Sum(x => x.DevicePercent));

        // 负载指纹稳定、互不相同：指纹变化即表示口径变化，旧结果不得直接对比。
        Assert.Equal("9A52159B401D0B39", small.WorkloadFingerprint);
        Assert.Equal("E029A5C9D64BBE42", medium.WorkloadFingerprint);
        Assert.Equal("EA23F1E676EAC606", large.WorkloadFingerprint);
        Assert.Equal(3, new[] { small, medium, large }.Select(x => x.WorkloadFingerprint).Distinct().Count());

        // 理论归档写入速率由固定参数唯一决定（归档点数 × 变化率 × 加权采集频率）。
        Assert.Equal(120, small.HistoryRowsPerSecond, 3);
        Assert.Equal(560, medium.HistoryRowsPerSecond, 3);
        Assert.Equal(1_100, large.HistoryRowsPerSecond, 3);
    }

    [Fact]
    public void DevicePollIntervalsFollowTheFixedDistribution()
    {
        var small = EnduranceProfile.Create(EnduranceScale.Small);
        var smallCounts = Enumerable.Range(1, small.Devices).GroupBy(small.PollIntervalForDevice)
            .ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(3, smallCounts[500]);
        Assert.Equal(5, smallCounts[1_000]);
        Assert.Equal(2, smallCounts[2_000]);

        var medium = EnduranceProfile.Create(EnduranceScale.Medium);
        var mediumCounts = Enumerable.Range(1, medium.Devices).GroupBy(medium.PollIntervalForDevice)
            .ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(15, mediumCounts[1_000]);
        Assert.Equal(20, mediumCounts[2_000]);
        Assert.Equal(15, mediumCounts[5_000]);

        var large = EnduranceProfile.Create(EnduranceScale.Large);
        var largeCounts = Enumerable.Range(1, large.Devices).GroupBy(large.PollIntervalForDevice)
            .ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(40, largeCounts[2_000]);
        Assert.Equal(80, largeCounts[5_000]);
        Assert.Equal(80, largeCounts[10_000]);
    }

    [Fact]
    public void MonitorGatesUsePerScaleLimitsAndSplitCrashAndExceptionGates()
    {
        var small = EnduranceProfile.Create(EnduranceScale.Small);
        var metrics = EvaluateOnce(small, out var counters);

        var gates = metrics.Gates.ToDictionary(g => g.Name);
        Assert.Equal("0 次", gates["未处理异常"].Target);
        Assert.Equal("0 次", gates["进程崩溃"].Target);
        Assert.Equal("0 条", gates["非预期数据丢失"].Target);
        Assert.Equal("0 次", gates["非预期重复控制"].Target);
        Assert.Equal("≤ 10%", gates["稳态内存增长"].Target);
        Assert.Contains("平均 < 40%", gates["平均 CPU"].Target);
        Assert.Contains("小型档基准", gates["平均 CPU"].Target);

        // 报告计数器带固定负载指纹与全部固定负载参数。
        Assert.Equal(small.WorkloadFingerprint, counters["负载指纹"]);
        Assert.Equal(small.PollIntervalSummary, counters["采集周期分布"]);
        Assert.Equal("50", counters["历史存储比例 %"]);
        Assert.Equal("20", counters["测点变化率 %"]);
        Assert.Equal("0", counters["初始历史库行数"]);
        Assert.Equal("5", counters["模拟网络延迟 ms"]);

        var medium = EnduranceProfile.Create(EnduranceScale.Medium);
        var mediumMetrics = EvaluateOnce(medium, out _);
        Assert.Contains("平均 < 60%", mediumMetrics.Gates.Single(g => g.Name == "平均 CPU").Target);

        var large = EnduranceProfile.Create(EnduranceScale.Large);
        var largeMetrics = EvaluateOnce(large, out _);
        Assert.Contains("平均 < 70%", largeMetrics.Gates.Single(g => g.Name == "平均 CPU").Target);

        // 非正式验收（regression 冒烟）仍使用宽松 CPU 阈值，不冒充正式验收。
        var regression = EnduranceProfile.Create(EnduranceScale.Regression);
        using var temp = new TempDir("scada-endurance-baseline-");
        using var regMonitor = new EnduranceMonitor("BaselineGateProbe", regression, CreateStore(temp.Path));
        regMonitor.Evaluate(unexpectedDataLoss: 0, duplicateControl: 0, requireLatency: false);
        Assert.Contains("平均 < 85%", regMonitor.Metrics!.Gates.Single(g => g.Name == "平均 CPU").Target);
    }

    private static EnduranceMetrics EvaluateOnce(EnduranceProfile profile, out IReadOnlyDictionary<string, string> counters)
    {
        using var temp = new TempDir("scada-endurance-baseline-");
        using var monitor = new EnduranceMonitor("BaselineGateProbe", profile, CreateStore(temp.Path));
        monitor.Evaluate(unexpectedDataLoss: 0, duplicateControl: 0, requireLatency: false);
        counters = monitor.Metrics!.Counters;
        return monitor.Metrics;
    }

    [Fact]
    public void FrozenBaselineFileMatchesCode()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, ".git")))
            directory = directory.Parent;
        Assert.NotNull(directory);
        var path = Path.Combine(directory.FullName, "docs/quality/endurance/baseline-freeze.json");
        Assert.True(File.Exists(path), $"缺少固定基线文件：{path}");
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
        var scales = doc.RootElement.GetProperty("scales");
        foreach (var (scale, expected) in new[]
        {
            (EnduranceScale.Small, 10), (EnduranceScale.Medium, 50), (EnduranceScale.Large, 200)
        })
        {
            var name = scale.ToString().ToLowerInvariant();
            var frozen = scales.GetProperty(name);
            var baseline = EnduranceBaseline.For(scale);
            Assert.Equal(baseline.Devices, frozen.GetProperty("devices").GetInt32());
            Assert.Equal(baseline.Tags, frozen.GetProperty("tags").GetInt32());
            Assert.Equal(baseline.RealtimeClients, frozen.GetProperty("clients").GetInt32());
            Assert.Equal(baseline.CpuPercentLimit, frozen.GetProperty("cpuPercentLimit").GetDouble());
            Assert.Equal(baseline.PageRealtimeP95LimitMs, frozen.GetProperty("pageRealtimeP95LimitMs").GetDouble());
            Assert.Equal(baseline.WorkloadFingerprint, frozen.GetProperty("workloadFingerprint").GetString());
            Assert.Equal(expected, baseline.Devices);
        }
    }

    [Fact]
    public void MonitorFlagsSustainedMonotonicGrowthButIgnoresBoundedJitter()
    {
        var rising = Enumerable.Range(0, 48).Select(i => new EnduranceSample(
            i * 30_000L,
            100L * 1024 * 1024 + i * 1024L * 1024,
            10L * 1024 * 1024,
            10 + i / 4,
            500 + i * 4,
            i, i / 5, i / 20)).ToList();
        Assert.True(EnduranceMonitor.AnalyzeResourceTrend(rising, 48 * 30_000,
            x => x.WorkingSetBytes, 1024 * 1024, 0.02).SustainedMonotonicGrowth);
        Assert.True(EnduranceMonitor.AnalyzeResourceTrend(rising, 48 * 30_000,
            x => x.ThreadCount, 2, 0.10).SustainedMonotonicGrowth);
        Assert.True(EnduranceMonitor.AnalyzeResourceTrend(rising, 48 * 30_000,
            x => x.HandleCount, 20, 0.10).SustainedMonotonicGrowth);

        var jitter = Enumerable.Range(0, 48).Select(i => new EnduranceSample(
            i * 30_000L,
            100L * 1024 * 1024 + (i % 2 == 0 ? 0 : 3L * 1024 * 1024),
            10L * 1024 * 1024,
            20 + (i % 3 == 0 ? 1 : 0),
            500 + (i % 4) * 10,
            i, i / 5, i / 20)).ToList();
        Assert.False(EnduranceMonitor.AnalyzeResourceTrend(jitter, 48 * 30_000,
            x => x.WorkingSetBytes, 1024 * 1024, 0.02).SustainedMonotonicGrowth);
        Assert.False(EnduranceMonitor.AnalyzeResourceTrend(jitter, 48 * 30_000,
            x => x.ThreadCount, 2, 0.10).SustainedMonotonicGrowth);
        Assert.False(EnduranceMonitor.AnalyzeResourceTrend(jitter, 48 * 30_000,
            x => x.HandleCount, 20, 0.10).SustainedMonotonicGrowth);
    }

    private static EnduranceReportStore CreateStore(string reportDirectory) =>
        new(new EnduranceReportContext
        {
            ReportDirectory = reportDirectory,
            IsAcceptance = false,
            Commit = TestCommit,
            RunId = "baseline-test",
            Scale = "Small",
            ScaleName = "小型",
            PlannedDurationSeconds = 8 * 3600,
            StandardDurationSeconds = 8 * 3600,
            FaultCycles = 12,
            AcceptanceMode = "debug",
            AcceptanceLabel = "调试运行（非正式验收）",
            ExpectedScenarios = ["BaselineGateProbe"]
        });
}
