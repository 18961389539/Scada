using Scada.Desktop.Runtime;
using Xunit;

namespace Scada.Desktop.Tests;

public class ClientResourceMetricsTests
{
    private const long Mb = 1024L * 1024L;
    private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static ResourceSample Sample(DateTime at, long workingSet, int pageSwitches = 0) => new()
    {
        AtUtc = at,
        ClientWorkingSetBytes = workingSet,
        ClientPrivateBytes = workingSet * 3 / 4,
        ClientHandleCount = 900,
        ClientThreadCount = 24,
        WebViewProcessCount = 5,
        RendererProcessCount = 1,
        GpuProcessCount = 1,
        GpuWorkingSetBytes = 64 * Mb,
        GpuPrivateBytes = 50 * Mb,
        GpuHandleCount = 420,
        PageSwitches = pageSwitches
    };

    [Fact]
    public void ResourceHistoryIsBoundedAndKeepsMostRecentSamples()
    {
        var history = new ResourceHistory(capacity: 16);
        for (var i = 0; i < 100; i++) history.Add(Sample(T0.AddMinutes(i), 180 * Mb, i));

        Assert.Equal(16, history.Count);
        Assert.Equal(84, history.Samples[0].PageSwitches);
        Assert.Equal(99, history.Samples[^1].PageSwitches);
    }

    [Fact]
    public void SteadyStateEvaluationRequiresEnoughSamplesAfterWarmup()
    {
        var few = Enumerable.Range(0, 5).Select(i => Sample(T0.AddMinutes(i), 180 * Mb)).ToList();
        var notEvaluated = MemoryTrendAnalyzer.EvaluateSteadyState(few, TimeSpan.FromMinutes(10));
        Assert.False(notEvaluated.Evaluated);

        var warmingUp = Enumerable.Range(0, 20).Select(i => Sample(T0.AddSeconds(i * 30), 180 * Mb)).ToList();
        var stillWarming = MemoryTrendAnalyzer.EvaluateSteadyState(warmingUp, TimeSpan.FromMinutes(10));
        Assert.False(stillWarming.Evaluated);
        Assert.Contains("磨合期", stillWarming.Message);
    }

    [Fact]
    public void SteadyStateGrowthWithinTenPercentPassesAcrossA168HourRun()
    {
        var samples = new List<ResourceSample>();
        for (var minute = 0; minute < 168 * 60; minute++)
        {
            // 前 30 分钟预热从 205MB 回落到 185MB，之后围绕 185MB 做 GC 锯齿波动。
            var workingSet = minute < 30
                ? (205 - minute) * Mb
                : 185 * Mb + ((minute % 10) - 5) * 1 * Mb;
            samples.Add(Sample(T0.AddMinutes(minute), workingSet, minute));
        }

        var verdict = MemoryTrendAnalyzer.EvaluateSteadyState(samples);

        Assert.True(verdict.Evaluated);
        Assert.True(verdict.Ok, verdict.Message);
        Assert.InRange(verdict.GrowthRatio, -0.10, 0.10);
        Assert.Contains("稳态内存增长", verdict.Message);
    }

    [Fact]
    public void SteadyStateGrowthAboveTenPercentIsFlagged()
    {
        var samples = new List<ResourceSample>();
        for (var minute = 0; minute < 168 * 60; minute++)
        {
            // 每分钟泄漏 0.02MB（约 1.2MB/小时），168 小时累计约 201MB，远超 10%。
            var workingSet = 185 * Mb + minute * (long)(0.02 * Mb);
            samples.Add(Sample(T0.AddMinutes(minute), workingSet));
        }

        var verdict = MemoryTrendAnalyzer.EvaluateSteadyState(samples);

        Assert.True(verdict.Evaluated);
        Assert.False(verdict.Ok);
        Assert.True(verdict.GrowthRatio > 0.10);
        Assert.Contains("超过阈值", verdict.Message);
    }

    [Fact]
    public void OneThousandPageSwitchesWithSawtoothMemoryShowNoSustainedLinearGrowth()
    {
        var samples = new List<ResourceSample>();
        for (var i = 0; i <= 400; i++)
        {
            var switches = Math.Min(1000, i * 5 / 2);
            var workingSet = 185 * Mb + ((i % 7) - 3) * 2 * Mb;
            samples.Add(Sample(T0.AddMinutes(i * 3), workingSet, switches));
        }
        Assert.Equal(1000, samples[^1].PageSwitches);

        var verdict = MemoryTrendAnalyzer.EvaluatePageSwitches(samples);

        Assert.True(verdict.Evaluated);
        Assert.False(verdict.LinearGrowth, verdict.Message);
        Assert.Contains("无持续线性增长", verdict.Message);
        Assert.True(Math.Abs(verdict.TotalGrowthRatio) < 0.10);
    }

    [Fact]
    public void LinearGrowthPerPageSwitchIsDetected()
    {
        var samples = new List<ResourceSample>();
        for (var i = 0; i <= 400; i++)
        {
            var switches = Math.Min(1000, i * 5 / 2);
            // 每次画面切换泄漏约 40KB：1000 次约 40MB，占 185MB 基线的 21.6%。
            var workingSet = 185 * Mb + switches * 40L * 1024L + ((i % 7) - 3) * 1 * Mb;
            samples.Add(Sample(T0.AddMinutes(i * 3), workingSet, switches));
        }

        var verdict = MemoryTrendAnalyzer.EvaluatePageSwitches(samples);

        Assert.True(verdict.Evaluated);
        Assert.True(verdict.LinearGrowth, verdict.Message);
        Assert.True(verdict.RSquared >= MemoryTrendAnalyzer.LinearRSquaredThreshold);
        Assert.True(verdict.TotalGrowthRatio > 0.10);
        Assert.Contains("疑似线性增长", verdict.Message);
    }

    [Fact]
    public void PageSwitchEvaluationNeedsEnoughDistinctSwitchSamples()
    {
        var samples = Enumerable.Range(0, 20).Select(i => Sample(T0.AddMinutes(i), 185 * Mb, 10)).ToList();
        var verdict = MemoryTrendAnalyzer.EvaluatePageSwitches(samples);

        Assert.False(verdict.Evaluated);
        Assert.Contains("样本不足", verdict.Message);
    }

    [Fact]
    public void SummarizeBuildsBoundedRecentSamplesPeaksAndTrendMessages()
    {
        var samples = new List<ResourceSample>();
        for (var i = 0; i < 60; i++)
            samples.Add(Sample(T0.AddMinutes(i * 2), (170 + i % 8) * Mb, i * 20));

        var snapshot = MemoryTrendAnalyzer.Summarize(samples, recentLimit: 30);

        Assert.Equal(60, snapshot.SampleCount);
        Assert.Equal(30, snapshot.RecentSamples.Count);
        Assert.Equal(samples[^1].AtUtc, snapshot.RecentSamples[^1].AtUtc);
        Assert.Equal(samples.Max(sample => sample.ClientWorkingSetBytes), snapshot.PeakClientWorkingSetBytes);
        Assert.Equal(900, snapshot.PeakHandleCount);
        Assert.Equal(64 * Mb, snapshot.PeakGpuWorkingSetBytes);
        Assert.True(snapshot.SteadyStateGrowthOk);
        Assert.False(snapshot.PageSwitchLinearGrowth);
        Assert.Contains("稳态内存增长", snapshot.TrendMessage);
        Assert.Contains("画面切换", snapshot.TrendMessage);
    }

    [Fact]
    public void CaptureWithoutWebViewStillRecordsClientMemoryHandlesAndThreads()
    {
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        var sample = ClientResourceSampler.Capture(null, T0, pageSwitches: 7);

        Assert.Equal(T0, sample.AtUtc);
        Assert.Equal(7, sample.PageSwitches);
        Assert.Equal(self.WorkingSet64 > 0, sample.ClientWorkingSetBytes > 0);
        Assert.True(sample.ClientPrivateBytes > 0);
        Assert.True(sample.ClientHandleCount > 0);
        Assert.True(sample.ClientThreadCount > 0);
        Assert.Equal(0, sample.WebViewProcessCount);
        Assert.Equal(0, sample.GpuWorkingSetBytes);
    }

    [Fact]
    public void CaptureClampsNegativePageSwitchCount()
    {
        var sample = ClientResourceSampler.Capture(null, T0, pageSwitches: -5);
        Assert.Equal(0, sample.PageSwitches);
    }
}