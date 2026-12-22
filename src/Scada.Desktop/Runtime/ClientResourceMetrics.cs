using System.Diagnostics;
using Microsoft.Web.WebView2.Core;

namespace Scada.Desktop.Runtime;

/// <summary>一次客户端资源采样：画面进程自身和工作集/私有内存/句柄/线程，以及 WebView2 各子进程（含 GPU 进程）占用。</summary>
internal sealed class ResourceSample
{
    public DateTime AtUtc { get; set; }
    public long ClientWorkingSetBytes { get; set; }
    public long ClientPrivateBytes { get; set; }
    public int ClientHandleCount { get; set; }
    public int ClientThreadCount { get; set; }
    public int WebViewProcessCount { get; set; }
    public int RendererProcessCount { get; set; }
    public int GpuProcessCount { get; set; }
    public long GpuWorkingSetBytes { get; set; }
    public long GpuPrivateBytes { get; set; }
    public int GpuHandleCount { get; set; }
    public long WebViewTotalWorkingSetBytes { get; set; }
    public int WebViewTotalHandleCount { get; set; }
    public int PageSwitches { get; set; }
}

internal sealed class MemoryTrendVerdict
{
    public bool Evaluated { get; set; }
    public bool Ok { get; set; }
    public double GrowthRatio { get; set; }
    public long BaselineBytes { get; set; }
    public long LatestBytes { get; set; }
    public string? Message { get; set; }
}

internal sealed class PageSwitchTrendVerdict
{
    public bool Evaluated { get; set; }
    public bool LinearGrowth { get; set; }
    public double SlopeBytesPerSwitch { get; set; }
    public double TotalGrowthRatio { get; set; }
    public double RSquared { get; set; }
    public string? Message { get; set; }
}

/// <summary>写入运行状态快照的资源统计摘要（最近若干条采样 + 稳态增长判断），不含敏感信息。</summary>
internal sealed class ResourceMetricsSnapshot
{
    public ResourceSample? Latest { get; set; }
    public int SampleCount { get; set; }
    public long? BaselineWorkingSetBytes { get; set; }
    public double? SteadyStateGrowthRatio { get; set; }
    public bool? SteadyStateGrowthOk { get; set; }
    public long? PeakClientWorkingSetBytes { get; set; }
    public int? PeakHandleCount { get; set; }
    public long? PeakGpuWorkingSetBytes { get; set; }
    public double? PageSwitchGrowthRatio { get; set; }
    public bool? PageSwitchLinearGrowth { get; set; }
    public string? TrendMessage { get; set; }
    public List<ResourceSample> RecentSamples { get; set; } = [];
}

/// <summary>
/// 内存趋势判断（纯逻辑）：
/// - 稳态增长：跳过预热期后，取预热后最初 3 个样本的中位数作基线、最近 3 个样本的中位数作当前值，增长不超过 10% 视为正常；
/// - 画面切换线性增长：对“累计切换次数 → 工作集”做最小二乘回归，R²≥0.75 且预测总增长超过基线 10% 判为持续线性增长。
/// </summary>
internal static class MemoryTrendAnalyzer
{
    public const double MaxSteadyGrowthRatio = 0.10;
    public const double LinearRSquaredThreshold = 0.75;
    public const int MinSteadySamples = 12;
    public const int MinSwitchSamples = 8;
    public const int MinPageSwitches = 50;
    public static readonly TimeSpan DefaultWarmup = TimeSpan.FromMinutes(10);

    public static MemoryTrendVerdict EvaluateSteadyState(
        IReadOnlyList<ResourceSample> samples,
        TimeSpan? warmup = null,
        double maxGrowthRatio = MaxSteadyGrowthRatio)
    {
        if (samples.Count < MinSteadySamples)
            return new MemoryTrendVerdict { Evaluated = false, Message = "样本不足，尚未评估稳态内存" };
        var started = samples[0].AtUtc;
        var skip = warmup ?? DefaultWarmup;
        var steady = samples.Where(sample => sample.AtUtc - started >= skip && sample.ClientWorkingSetBytes > 0).ToList();
        if (steady.Count < 6)
            return new MemoryTrendVerdict { Evaluated = false, Message = "磨合期未结束，尚未评估稳态内存" };

        var baseline = Median(steady.Take(3).Select(sample => sample.ClientWorkingSetBytes));
        var latest = Median(steady.TakeLast(3).Select(sample => sample.ClientWorkingSetBytes));
        if (baseline <= 0)
            return new MemoryTrendVerdict { Evaluated = false, Message = "基线内存无效" };
        var ratio = (double)(latest - baseline) / baseline;
        var ok = ratio <= maxGrowthRatio + 1e-6;
        return new MemoryTrendVerdict
        {
            Evaluated = true,
            Ok = ok,
            GrowthRatio = Math.Round(ratio, 4),
            BaselineBytes = baseline,
            LatestBytes = latest,
            Message = ok
                ? $"稳态内存增长 {ratio:P1}（阈值 {maxGrowthRatio:P0}）"
                : $"稳态内存增长 {ratio:P1} 超过阈值 {maxGrowthRatio:P0}"
        };
    }

    public static PageSwitchTrendVerdict EvaluatePageSwitches(
        IReadOnlyList<ResourceSample> samples,
        double maxGrowthRatio = MaxSteadyGrowthRatio)
    {
        // 同一累计切换次数可能对应多次采样，只保留最后一条，避免平台期样本拉低斜率。
        var points = new List<(double X, double Y)>();
        foreach (var sample in samples)
        {
            if (sample.PageSwitches <= 0 || sample.ClientWorkingSetBytes <= 0) continue;
            if (points.Count > 0 && (int)points[^1].X == sample.PageSwitches) points[^1] = (sample.PageSwitches, sample.ClientWorkingSetBytes);
            else points.Add((sample.PageSwitches, sample.ClientWorkingSetBytes));
        }
        if (points.Count < MinSwitchSamples || points[^1].X < MinPageSwitches)
            return new PageSwitchTrendVerdict { Evaluated = false, Message = "画面切换样本不足，尚未评估线性增长" };

        var count = points.Count;
        double meanX = points.Average(point => point.X);
        double meanY = points.Average(point => point.Y);
        double sxx = 0, sxy = 0, syy = 0;
        foreach (var (x, y) in points)
        {
            var dx = x - meanX;
            var dy = y - meanY;
            sxx += dx * dx;
            sxy += dx * dy;
            syy += dy * dy;
        }
        if (sxx <= 0) return new PageSwitchTrendVerdict { Evaluated = false, Message = "画面切换样本无变化" };

        var slope = sxy / sxx;
        var intercept = meanY - slope * meanX;
        var r2 = syy > 0 ? (sxy * sxy) / (sxx * syy) : 0;
        var totalSwitches = points[^1].X;
        var baseline = intercept > 0 ? intercept : meanY;
        var totalGrowthRatio = baseline > 0 ? slope * totalSwitches / baseline : 0;
        var linear = r2 >= LinearRSquaredThreshold && totalGrowthRatio > maxGrowthRatio;
        return new PageSwitchTrendVerdict
        {
            Evaluated = true,
            LinearGrowth = linear,
            SlopeBytesPerSwitch = slope,
            TotalGrowthRatio = Math.Round(totalGrowthRatio, 4),
            RSquared = Math.Round(r2, 4),
            Message = linear
                ? $"画面切换内存疑似线性增长：每 {Math.Round(totalSwitches):0} 次切换预计增长 {totalGrowthRatio:P1}（R²={r2:0.00}）"
                : $"画面切换 {Math.Round(totalSwitches):0} 次内存无持续线性增长（预计变化 {totalGrowthRatio:P1}，R²={r2:0.00}）"
        };
    }

    public static ResourceMetricsSnapshot Summarize(
        IReadOnlyList<ResourceSample> samples,
        int recentLimit = 30,
        TimeSpan? warmup = null)
    {
        var snapshot = new ResourceMetricsSnapshot
        {
            SampleCount = samples.Count,
            RecentSamples = samples.Skip(Math.Max(0, samples.Count - Math.Max(1, recentLimit))).ToList()
        };
        if (samples.Count == 0) return snapshot;

        snapshot.Latest = samples[^1];
        snapshot.PeakClientWorkingSetBytes = samples.Max(sample => sample.ClientWorkingSetBytes);
        snapshot.PeakHandleCount = samples.Max(sample => sample.ClientHandleCount);
        snapshot.PeakGpuWorkingSetBytes = samples.Max(sample => sample.GpuWorkingSetBytes);

        var steady = EvaluateSteadyState(samples, warmup);
        if (steady.Evaluated)
        {
            snapshot.BaselineWorkingSetBytes = steady.BaselineBytes;
            snapshot.SteadyStateGrowthRatio = steady.GrowthRatio;
            snapshot.SteadyStateGrowthOk = steady.Ok;
        }
        var switches = EvaluatePageSwitches(samples);
        if (switches.Evaluated)
        {
            snapshot.PageSwitchGrowthRatio = switches.TotalGrowthRatio;
            snapshot.PageSwitchLinearGrowth = switches.LinearGrowth;
        }
        var messages = new List<string>();
        if (!string.IsNullOrWhiteSpace(steady.Message)) messages.Add(steady.Message);
        if (!string.IsNullOrWhiteSpace(switches.Message)) messages.Add(switches.Message);
        snapshot.TrendMessage = messages.Count > 0 ? string.Join("；", messages) : null;
        return snapshot;
    }

    private static long Median(IEnumerable<long> values)
    {
        var ordered = values.OrderBy(value => value).ToList();
        if (ordered.Count == 0) return 0;
        return ordered[ordered.Count / 2];
    }
}

/// <summary>有界资源采样历史（默认 1440 条 = 1 分钟采样 24 小时），防止长时间运行后自身占用持续增长。</summary>
internal sealed class ResourceHistory
{
    public const int DefaultCapacity = 1440;
    private readonly List<ResourceSample> _samples = [];
    private readonly int _capacity;

    public ResourceHistory(int capacity = DefaultCapacity)
    {
        _capacity = Math.Max(16, capacity);
    }

    public int Count => _samples.Count;
    public IReadOnlyList<ResourceSample> Samples => _samples;

    public void Add(ResourceSample sample)
    {
        _samples.Add(sample);
        if (_samples.Count > _capacity) _samples.RemoveRange(0, _samples.Count - _capacity);
    }

    public ResourceMetricsSnapshot Summarize(int recentLimit = 30, TimeSpan? warmup = null) =>
        MemoryTrendAnalyzer.Summarize(_samples, recentLimit, warmup);

    public void Clear() => _samples.Clear();
}

/// <summary>
/// 读取当前进程与 WebView2 子进程资源。WebView2 通过 CoreWebView2.Environment.GetProcessInfos()
/// 获取浏览器/渲染/GPU 等进程 PID，进程已退出时忽略单个进程读取失败。
/// </summary>
internal static class ClientResourceSampler
{
    public static ResourceSample Capture(CoreWebView2? core, DateTime utcNow, int pageSwitches)
    {
        var sample = new ResourceSample { AtUtc = utcNow, PageSwitches = Math.Max(0, pageSwitches) };
        try
        {
            using var self = Process.GetCurrentProcess();
            sample.ClientWorkingSetBytes = self.WorkingSet64;
            sample.ClientPrivateBytes = self.PrivateMemorySize64;
            sample.ClientHandleCount = self.HandleCount;
            sample.ClientThreadCount = self.Threads.Count;
        }
        catch
        {
            // 进程信息读取失败不影响采样。
        }
        if (core is null) return sample;
        try
        {
            var infos = core.Environment.GetProcessInfos();
            foreach (var info in infos)
            {
                sample.WebViewProcessCount++;
                if (info.Kind == CoreWebView2ProcessKind.Renderer) sample.RendererProcessCount++;
                try
                {
                    using var process = Process.GetProcessById(info.ProcessId);
                    var workingSet = process.WorkingSet64;
                    var handles = process.HandleCount;
                    sample.WebViewTotalWorkingSetBytes += workingSet;
                    sample.WebViewTotalHandleCount += handles;
                    if (info.Kind == CoreWebView2ProcessKind.Gpu)
                    {
                        sample.GpuProcessCount++;
                        sample.GpuWorkingSetBytes += workingSet;
                        sample.GpuPrivateBytes += process.PrivateMemorySize64;
                        sample.GpuHandleCount += handles;
                    }
                }
                catch
                {
                    // 进程可能在枚举后退出，忽略该进程。
                }
            }
        }
        catch
        {
            // WebView2 正在重建或已释放时忽略子进程统计。
        }
        return sample;
    }
}