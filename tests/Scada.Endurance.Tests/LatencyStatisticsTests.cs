using System.Text.Json;
using Xunit;

namespace Scada.Endurance.Tests;

/// <summary>
/// 评审项 07 的统计方法验收用例：
/// 1) 100 万条已知分布数据验证 P95 相对误差 ≤5%；
/// 2) 前半段注入高延迟后最终全周期报告仍能反映异常（蓄水池不再遗忘早期样本）；
/// 3) 最近 5 分钟、每小时趋势与固定内存有界；
/// 4) 报告明确区分总线延迟与页面延迟五类口径。
/// </summary>
public sealed class LatencyStatisticsTests
{
    [Fact]
    public void OneMillionKnownDistributionSamplesKeepP95RelativeErrorWithinFivePercent()
    {
        const int total = 1_000_000;
        const double theoreticalP50 = 500, theoreticalP95 = 950, theoreticalP99 = 990;
        // 已知分布：均匀分布 U(0, 1000) ms，理论分位点 P50=500、P95=950、P99=990。
        var tracker = new LatencyTracker(fullCapacity: 200_000, maxHourlyBuckets: 8, seed: 12345);
        var random = new Random(20261222);
        var exactMax = 0d;
        for (var i = 0; i < total; i++)
        {
            var value = random.NextDouble() * 1000d;
            if (value > exactMax) exactMax = value;
            // 每 10ms 一条，共覆盖约 2.8 小时，同时覆盖多小时趋势桶。
            tracker.Record(value, i * 10L);
        }

        var snapshot = tracker.Snapshot(total * 10L);
        var full = snapshot.Full;
        Assert.Equal(total, full.TotalSamples);
        Assert.Equal(200_000, full.SampledSamples);
        Assert.Equal(exactMax, full.MaxMs);
        Assert.True(RelativeError(full.P50Ms, theoreticalP50) <= 0.05, $"P50 相对误差过大：{full.P50Ms:F2} vs {theoreticalP50}");
        Assert.True(RelativeError(full.P95Ms, theoreticalP95) <= 0.05, $"P95 相对误差过大：{full.P95Ms:F2} vs {theoreticalP95}");
        Assert.True(RelativeError(full.P99Ms, theoreticalP99) <= 0.05, $"P99 相对误差过大：{full.P99Ms:F2} vs {theoreticalP99}");

        // 最近 5 分钟固定桶直方图同样满足 5% 误差（桶宽 1% + 窗口样本抽样波动）。
        Assert.True(snapshot.Last5Minutes.TotalSamples > 0);
        Assert.True(RelativeError(snapshot.Last5Minutes.P95Ms, theoreticalP95) <= 0.05,
            $"最近 5 分钟 P95 相对误差过大：{snapshot.Last5Minutes.P95Ms:F2} vs {theoreticalP95}");
        Assert.Equal(snapshot.Last5Minutes.TotalSamples, snapshot.Last5Minutes.SampledSamples);

        // 每小时趋势：3 个小时桶，P95 均在 5% 误差内。
        Assert.Equal(3, snapshot.Hourly.Count);
        Assert.Equal(0, snapshot.Hourly[0].HourIndex);
        foreach (var hour in snapshot.Hourly)
            Assert.True(RelativeError(hour.P95Ms, theoreticalP95) <= 0.05, $"第 {hour.HourIndex} 小时趋势 P95 误差过大：{hour.P95Ms:F2}");
    }

    [Fact]
    public void HighLatencyInjectedInFirstHalfStaysVisibleInFinalFullPeriodReport()
    {
        // 小容量蓄水池放大早期样本保留率差异：旧的“随机槽位覆盖”在后续 45 万条低延迟样本后会指数级遗忘前半段。
        var tracker = new LatencyTracker(fullCapacity: 2_000, maxHourlyBuckets: 8, seed: 7);
        const int half = 50_000;
        const int later = 450_000;
        var clock = 0L;
        for (var i = 0; i < half; i++)
        {
            clock += 40; // 前半段约 33 分钟（第 0 小时），注入高延迟 200ms
            tracker.Record(200, clock);
        }
        for (var i = 0; i < later; i++)
        {
            clock += 20; // 后半段约 2.5 小时，正常延迟约 1ms
            tracker.Record(1 + (i % 100) * 0.001, clock);
        }

        var snapshot = tracker.Snapshot(clock);
        var full = snapshot.Full;
        Assert.Equal(half + later, full.TotalSamples);
        Assert.Equal(2_000, full.SampledSamples);
        Assert.Equal(200, full.MaxMs);
        // 高延迟占总体 10%，P95 必然落在高延迟区间；旧算法下这里会退化到约 1ms。
        Assert.True(full.P95Ms is >= 190 and <= 210, $"全周期 P95 未反映前半段高延迟异常：{full.P95Ms:F2} ms");
        Assert.True(full.P50Ms < 10, $"P50 应保持正常水平：{full.P50Ms:F2} ms");

        // 最近 5 分钟只包含后半段低延迟样本，与全周期结论分开呈现。
        Assert.True(snapshot.Last5Minutes.TotalSamples > 0);
        Assert.True(snapshot.Last5Minutes.P95Ms < 5, $"最近 5 分钟 P95 不应包含早期异常：{snapshot.Last5Minutes.P95Ms:F2} ms");

        // 每小时趋势第一小时（含注入高延迟）与后续小时区分明显。
        Assert.True(snapshot.Hourly.Count >= 2);
        Assert.Equal(0, snapshot.Hourly[0].HourIndex);
        Assert.True(snapshot.Hourly[0].P95Ms is >= 190 and <= 210, $"第 1 小时趋势未反映注入异常：{snapshot.Hourly[0].P95Ms:F2} ms");
        Assert.True(snapshot.Hourly[^1].P95Ms < 5, $"后续小时趋势应恢复低延迟：{snapshot.Hourly[^1].P95Ms:F2} ms");
    }

    [Fact]
    public void LongRunningLatencyStorageIsFixedMemoryAndBoundedAcrossHours()
    {
        const int capacity = 1_024;
        const int maxHours = 8;
        var tracker = new LatencyTracker(fullCapacity: capacity, maxHourlyBuckets: maxHours, seed: 99);
        // 同一小时/同一个 10 秒滚动槽内连续记录 100 万条：稳态路径不应产生随样本增长的堆分配。
        for (var i = 0; i < 1_000; i++) tracker.Record(i % 100, 5_000);
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1_000_000; i++) tracker.Record((i % 500) + 0.25, 5_000);
        var allocatedDuring = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        Assert.True(allocatedDuring < 8 * 1024, $"稳态记录路径出现随样本增长的分配：{allocatedDuring} 字节");

        // 跨 400 小时继续记录：小时桶数量被上限截断，蓄水池容量固定，内存不会随时长无限增长。
        var clock = 3_600_000L;
        for (var hour = 1; hour <= 400; hour++)
        {
            for (var i = 0; i < 10; i++) tracker.Record(hour + i, clock + i);
            clock += 3_600_000L;
        }

        var snapshot = tracker.Snapshot(clock - 3_600_000 + 1_000);
        Assert.Equal(1_001_000 + 4_000, snapshot.Full.TotalSamples);
        Assert.Equal(capacity, snapshot.Full.SampledSamples);
        Assert.True(snapshot.Hourly.Count <= maxHours, $"小时趋势桶未截断：{snapshot.Hourly.Count}");
        Assert.Equal(400, snapshot.Hourly[^1].HourIndex);
        Assert.Equal(400, snapshot.Hourly[^1].StartSeconds / 3600d);
        // 最近 5 分钟窗口只包含最后一个小时附近的 10 条记录，不会累积全天样本。
        Assert.Equal(10, snapshot.Last5Minutes.TotalSamples);
    }

    [Fact]
    public void EnduranceReportSeparatesBusLatencyFromPageLatencyAndIncludesHourlyTrend()
    {
        var previous = Environment.GetEnvironmentVariable("SCADA_ENDURANCE_REPORT_DIR");
        var directory = Path.Combine(Path.GetTempPath(), "scada-endurance-report-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        Environment.SetEnvironmentVariable("SCADA_ENDURANCE_REPORT_DIR", directory);
        try
        {
            var profile = EnduranceProfile.Create(EnduranceScale.Regression);
            using var monitor = new EnduranceMonitor("latency-report-shape", profile);
            monitor.RecordLatency(EnduranceLatencyMetric.Acquisition, 3.0);
            monitor.RecordLatency(EnduranceLatencyMetric.Bus, 4.5);
            monitor.RecordLatency(EnduranceLatencyMetric.Push, 25.0);
            monitor.RecordLatency(EnduranceLatencyMetric.Render, 8.0);
            monitor.RecordLatency(EnduranceLatencyMetric.EndToEnd, 70.0);
            var metrics = monitor.FinishAndAssert(unexpectedDataLoss: 0, duplicateControl: 0, requireLatency: true);

            Assert.Equal(5, metrics.Latencies.Count);
            Assert.Contains(metrics.Latencies, x => x.Metric == "采集延迟" && x.FullPeriod.TotalSamples == 1);
            var bus = Assert.Single(metrics.Latencies, x => x.Metric == "总线延迟");
            Assert.Contains("RealtimeBus", bus.MeasurementScope);
            Assert.Contains("不含 SignalR/浏览器", bus.MeasurementScope);
            Assert.Equal("P95 < 50 ms", bus.Target);
            Assert.Equal(1, bus.FullPeriod.TotalSamples);
            Assert.Equal(1, bus.FullPeriod.SampledSamples);
            Assert.Equal(1, bus.Last5Minutes.TotalSamples);
            Assert.Single(bus.HourlyTrend);
            Assert.Contains(metrics.Latencies, x => x.Metric == "推送延迟" && x.Target == "P95 < 200 ms");
            Assert.Contains(metrics.Latencies, x => x.Metric == "渲染延迟" && x.Target == "P95 < 100 ms");
            Assert.Contains(metrics.Latencies, x => x.Metric == "端到端延迟" && x.Target.StartsWith("P95 < 500 ms", StringComparison.Ordinal));

            var busGate = Assert.Single(metrics.Gates, x => x.Name == "总线延迟 P95");
            Assert.True(busGate.Passed);
            Assert.Equal("P95 < 50 ms", busGate.Target);
            Assert.Contains("全周期 P95", busGate.Actual);
            Assert.Contains("最近 5 分钟", busGate.Actual);
            Assert.DoesNotContain(metrics.Gates, x => x.Name.Contains("页面实时数据延迟"));

            var baseName = $"{metrics.Scale}-{metrics.TestName}";
            var markdown = File.ReadAllText(Path.Combine(directory, baseName + ".md"));
            Assert.Contains("总线延迟", markdown);
            Assert.Contains("推送延迟", markdown);
            Assert.Contains("渲染延迟", markdown);
            Assert.Contains("端到端延迟", markdown);
            Assert.Contains("全周期样本（总/抽样）", markdown);
            Assert.Contains("最近 5 分钟", markdown);
            Assert.Contains("每小时延迟趋势", markdown);
            Assert.Contains("不等同于经过 SignalR/浏览器/渲染的页面延迟", markdown);
            Assert.DoesNotContain("页面实时数据延迟 P95", markdown);

            using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, baseName + ".json")));
            var latencies = json.RootElement.GetProperty("Latencies").EnumerateArray().ToList();
            Assert.Equal(5, latencies.Count);
            var busJson = latencies.Single(x => x.GetProperty("Metric").GetString() == "总线延迟");
            Assert.Equal(1, busJson.GetProperty("FullPeriod").GetProperty("TotalSamples").GetInt64());
            Assert.Equal(1, busJson.GetProperty("FullPeriod").GetProperty("SampledSamples").GetInt64());
            Assert.Equal(1, busJson.GetProperty("Last5Minutes").GetProperty("TotalSamples").GetInt64());
            Assert.Equal(0, busJson.GetProperty("HourlyTrend")[0].GetProperty("HourIndex").GetInt32());
        }
        finally
        {
            Environment.SetEnvironmentVariable("SCADA_ENDURANCE_REPORT_DIR", previous);
            try { Directory.Delete(directory, recursive: true); } catch { /* 清理失败不影响结果 */ }
        }
    }

    private static double RelativeError(double actual, double expected) => Math.Abs(actual - expected) / expected;
}