using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Xunit.Sdk;

namespace Scada.Endurance.Tests;

public sealed record EnduranceSample(long ElapsedMs, long WorkingSetBytes, long ManagedBytes, int ThreadCount);

public sealed record EnduranceGate(string Name, string Target, string Actual, bool Passed);

/// <summary>
/// 长时运行与故障注入测试的统一观测器：采样进程资源、收集延迟与告警、记录注入/观察到的故障，
/// 并在用例结束时按验收指标表判定、输出可归档的报告。
/// 注意：指标是进程级的，所以本测试程序集禁用了并行执行（见 AssemblyInfo.cs）。
/// </summary>
public sealed class EnduranceMonitor : IDisposable
{
    private readonly EnduranceProfile _profile;
    private readonly Process _process = Process.GetCurrentProcess();
    private readonly TimeSpan _startCpu;
    private readonly long _startWorkingSet;
    private readonly long _startTimestamp = Stopwatch.GetTimestamp();
    private readonly object _gate = new();
    private readonly List<EnduranceSample> _samples = [];
    private readonly List<double> _latencies = [];
    private readonly List<string> _exceptions = [];
    private readonly List<string> _faultsInjected = [];
    private readonly List<string> _faultsTraced = [];
    private readonly List<EnduranceGate> _extraGates = [];
    private readonly Dictionary<string, string> _counters = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _samplingStop = new();
    private readonly Task _samplingTask;
    private readonly TimeSpan _sampleInterval;
    private long _lastBeatTimestamp = Stopwatch.GetTimestamp();
    private int _deadlockCount;
    private bool _finished;

    public EnduranceMonitor(string testName, EnduranceProfile profile)
    {
        TestName = testName;
        _profile = profile;
        _process.Refresh();
        _startCpu = _process.TotalProcessorTime;
        _startWorkingSet = _process.WorkingSet64;
        // 长时运行按半小时级采样即可覆盖 24h 窗口；短测按 250ms 采样以观察稳态。
        _sampleInterval = profile.Duration.TotalSeconds >= 3_600 ? TimeSpan.FromSeconds(30) : TimeSpan.FromMilliseconds(250);
        _samplingTask = Task.Run(SampleLoopAsync);
    }

    public string TestName { get; }

    public EnduranceProfile Profile => _profile;

    /// <summary>标记主循环仍在推进；用于精确计算停滞时间。</summary>
    public void Beat()
    {
        lock (_gate) _lastBeatTimestamp = Stopwatch.GetTimestamp();
    }

    /// <summary>主循环每一轮调用：若两次推进间隔超过阈值，计一次疑似阻塞/死锁。</summary>
    public void CheckStall(TimeSpan? limit = null)
    {
        var threshold = limit ?? TimeSpan.FromSeconds(15);
        long last;
        lock (_gate)
        {
            last = _lastBeatTimestamp;
            _lastBeatTimestamp = Stopwatch.GetTimestamp();
        }
        var elapsed = Stopwatch.GetElapsedTime(last);
        if (elapsed > threshold)
        {
            lock (_gate) _deadlockCount++;
        }
    }

    public void RecordDeadlock(string context)
    {
        lock (_gate)
        {
            _deadlockCount++;
            _exceptions.Add($"疑似死锁/等待超时：{context}");
        }
    }

    public void TrackException(Exception ex, string context)
    {
        lock (_gate) _exceptions.Add($"{context}: {ex.GetType().Name}: {ex.Message}");
    }

    public void RecordLatency(double milliseconds)
    {
        if (!double.IsFinite(milliseconds) || milliseconds < 0) return;
        lock (_gate)
        {
            const int capacity = 200_000;
            if (_latencies.Count < capacity) _latencies.Add(milliseconds);
            else _latencies[(int)(Random.Shared.NextInt64(capacity))] = milliseconds;
        }
    }

    public void FaultInjected(string name)
    {
        lock (_gate) _faultsInjected.Add(name);
    }

    public void FaultTraced(string name)
    {
        lock (_gate) _faultsTraced.Add(name);
    }

    public void Counter(string name, object? value)
    {
        lock (_gate) _counters[name] = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
    }

    /// <summary>用例自定义验收门（例如“数据库恢复=自动完成”“网络恢复=自动重连”）。</summary>
    public void Gate(string name, string target, string actual, bool passed)
    {
        lock (_gate) _extraGates.Add(new EnduranceGate(name, target, actual, passed));
    }

    public IReadOnlyList<EnduranceGate> Evaluate(long unexpectedDataLoss, long duplicateControl, bool requireLatency = true, bool requireZeroExceptions = true)
    {
        StopSampling();
        _process.Refresh();
        var elapsed = Stopwatch.GetElapsedTime(_startTimestamp);
        var elapsedMs = Math.Max(1, elapsed.TotalMilliseconds);
        var cpuDelta = _process.TotalProcessorTime - _startCpu;
        var cpuPercent = cpuDelta.TotalMilliseconds / (elapsedMs * Math.Max(1, Environment.ProcessorCount)) * 100d;
        var endWorkingSet = _process.WorkingSet64;

        List<EnduranceSample> samples;
        double p95;
        int latencyCount;
        long injected, traced;
        int deadlock;
        List<string> exceptions;
        List<EnduranceGate> extra;
        Dictionary<string, string> counters;
        lock (_gate)
        {
            samples = [.. _samples];
            p95 = Percentile(_latencies, 0.95);
            latencyCount = _latencies.Count;
            injected = _faultsInjected.Count;
            traced = _faultsTraced.Count;
            deadlock = _deadlockCount;
            exceptions = [.. _exceptions];
            extra = [.. _extraGates];
            counters = new Dictionary<string, string>(_counters, StringComparer.Ordinal);
        }

        var peakWorkingSet = samples.Count == 0 ? endWorkingSet : samples.Max(x => x.WorkingSetBytes);
        peakWorkingSet = Math.Max(peakWorkingSet, endWorkingSet);
        var maxThreads = samples.Count == 0 ? _process.Threads.Count : samples.Max(x => x.ThreadCount);
        var (growthRatio, growthWindow) = ComputeSteadyStateGrowth(samples, elapsedMs);

        var gates = new List<EnduranceGate>
        {
            new("进程异常退出", "0 次", $"{(_process.HasExited ? 1 : 0) + exceptions.Count} 次（未处理异常/异常等待 {exceptions.Count}）",
                !_process.HasExited && (!requireZeroExceptions || exceptions.Count == 0)),
            new("非预期数据丢失", "0 条", $"{unexpectedDataLoss} 条", unexpectedDataLoss == 0),
            new("非预期重复控制", "0 次", $"{duplicateControl} 次", duplicateControl == 0),
            new("线程死锁", "0 次", $"{deadlock} 次", deadlock == 0),
            new("稳态内存增长", _profile.FullAcceptance ? "≤ 10%" : "≤ 25%（冒烟档宽松阈值，仅供回归）",
                $"{growthRatio * 100:F2}%（{growthWindow}，峰值 {peakWorkingSet / 1024d / 1024d:F1} MB）",
                _profile.FullAcceptance
                    ? growthRatio <= 0.10
                    : growthRatio <= 0.25 || Math.Abs(endWorkingSet - _startWorkingSet) <= 16L * 1024 * 1024),
            new("正常负载 CPU", _profile.FullAcceptance ? "平均 < 60%" : "平均 < 85%（冒烟档宽松阈值，仅供回归）",
                $"{cpuPercent:F2}%（{Environment.ProcessorCount} 逻辑核）",
                _profile.FullAcceptance ? cpuPercent < 60 : cpuPercent < 85),
            new("关键异常可追踪", "全部可追踪", $"注入 {injected} / 观察到 {traced}", injected == traced)
        };
        if (requireLatency)
        {
            gates.Add(new EnduranceGate("页面实时数据延迟 P95", "P95 < 500 ms",
                latencyCount == 0 ? "无样本" : $"{p95:F1} ms（样本 {latencyCount}）",
                latencyCount > 0 && p95 < 500));
        }
        gates.AddRange(extra);

        Metrics = new EnduranceMetrics(
            TestName, _profile.Scale.ToString(), _profile.Name, elapsed.TotalSeconds, cpuPercent,
            _startWorkingSet, peakWorkingSet, endWorkingSet, growthRatio, growthWindow,
            p95, latencyCount, maxThreads, deadlock, exceptions.Count, injected, traced,
            !_process.HasExited, counters, gates);
        return gates;
    }

    public EnduranceMetrics? Metrics { get; private set; }

    /// <summary>评估、写报告并断言；任何一项门未通过都会带明细失败。</summary>
    public EnduranceMetrics FinishAndAssert(long unexpectedDataLoss = 0, long duplicateControl = 0,
        bool requireLatency = true, bool requireZeroExceptions = true)
    {
        if (_finished) return Metrics!;
        _finished = true;
        var gates = Evaluate(unexpectedDataLoss, duplicateControl, requireLatency, requireZeroExceptions);
        var metrics = Metrics!;
        EnduranceReport.Write(metrics);
        var failed = gates.Where(x => !x.Passed).ToList();
        if (failed.Count > 0)
        {
            var message = new StringBuilder();
            message.AppendLine($"长时/故障注入验收未通过（{TestName}，档位 {_profile.Name}）：");
            foreach (var gate in failed) message.AppendLine($"  - {gate.Name}：目标 {gate.Target}，实际 {gate.Actual}");
            message.AppendLine($"耗时 {metrics.DurationSeconds:F1}s，CPU {metrics.CpuPercent:F2}%，内存增长 {metrics.SteadyStateMemoryGrowthRatio * 100:F2}%，P95 {metrics.LatencyP95Ms:F1}ms");
            throw new XunitException(message.ToString());
        }
        Console.WriteLine($"[endurance] {TestName} 通过：{metrics.DurationSeconds:F1}s，CPU {metrics.CpuPercent:F2}%，内存增长 {metrics.SteadyStateMemoryGrowthRatio * 100:F2}%，P95 {metrics.LatencyP95Ms:F1}ms，注入故障 {metrics.InjectedFaults}/{metrics.TracedFaults}");
        return metrics;
    }

    private async Task SampleLoopAsync()
    {
        try
        {
            while (!_samplingStop.IsCancellationRequested)
            {
                await Task.Delay(_sampleInterval, _samplingStop.Token);
                Sample();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void Sample()
    {
        try
        {
            _process.Refresh();
            var elapsed = (long)Stopwatch.GetElapsedTime(_startTimestamp).TotalMilliseconds;
            var sample = new EnduranceSample(elapsed, _process.WorkingSet64, GC.GetTotalMemory(false), _process.Threads.Count);
            lock (_gate)
            {
                if (_samples.Count < 500_000) _samples.Add(sample);
                else _samples[(int)(elapsed % _samples.Count)] = sample;
            }
        }
        catch (Exception)
        {
            // 采样只服务观测，不因进程指标瞬时不可读而打断被测流程。
        }
    }

    private void StopSampling()
    {
        try { _samplingStop.Cancel(); } catch (ObjectDisposedException) { }
        try { _samplingTask.Wait(TimeSpan.FromSeconds(5)); } catch { /* 采样退出失败不影响断言 */ }
    }

    private static double Percentile(List<double> values, double percentile)
    {
        if (values.Count == 0) return 0;
        var copy = values.ToArray();
        Array.Sort(copy);
        var index = (int)Math.Ceiling(percentile * copy.Length) - 1;
        return copy[Math.Clamp(index, 0, copy.Length - 1)];
    }

    private static (double Ratio, string Window) ComputeSteadyStateGrowth(List<EnduranceSample> samples, double elapsedMs)
    {
        if (samples.Count < 2) return (0, "样本不足");
        var lastElapsed = samples[^1].ElapsedMs;
        if (lastElapsed <= 0) lastElapsed = (long)elapsedMs;
        double Average(IEnumerable<EnduranceSample> source)
        {
            double sum = 0; var count = 0;
            foreach (var sample in source) { sum += sample.WorkingSetBytes; count++; }
            return count == 0 ? 0 : sum / count;
        }

        var total = (double)lastElapsed;
        if (total >= TimeSpan.FromHours(48).TotalMilliseconds)
        {
            var last24 = Average(samples.Where(x => x.ElapsedMs >= total - TimeSpan.FromHours(24).TotalMilliseconds));
            var previous24 = Average(samples.Where(x => x.ElapsedMs >= total - TimeSpan.FromHours(48).TotalMilliseconds
                && x.ElapsedMs < total - TimeSpan.FromHours(24).TotalMilliseconds));
            if (previous24 > 0)
                return (Math.Max(0, (last24 - previous24) / previous24), "最后 24h 均值 vs 前 24h 均值");
        }

        // 不足 48h（含 8h 小型档与冒烟档）：预热后取中前段与末段各 25% 窗口比较，避免启动分配干扰。
        var middle = Average(samples.Where(x => x.ElapsedMs >= total * 0.25 && x.ElapsedMs < total * 0.5));
        var late = Average(samples.Where(x => x.ElapsedMs >= total * 0.75));
        if (middle <= 0) return (0, "预热后样本不足");
        return (Math.Max(0, (late - middle) / middle), "末段 25% 均值 vs 中前段 25% 均值");
    }

    public void Dispose()
    {
        if (!_finished)
        {
            _finished = true;
            try { Evaluate(0, 0, requireLatency: false, requireZeroExceptions: false); } catch { /* 仅释放路径 */ }
            if (Metrics is not null) EnduranceReport.Write(Metrics);
        }
        StopSampling();
        _samplingStop.Dispose();
        _process.Dispose();
    }
}

public sealed record EnduranceMetrics(
    string TestName,
    string Scale,
    string ScaleName,
    double DurationSeconds,
    double CpuPercent,
    long WorkingSetStartBytes,
    long WorkingSetPeakBytes,
    long WorkingSetEndBytes,
    double SteadyStateMemoryGrowthRatio,
    string SteadyStateMemoryWindow,
    double LatencyP95Ms,
    int LatencySamples,
    int MaxThreads,
    int DeadlockCount,
    int UnhandledExceptions,
    int InjectedFaults,
    int TracedFaults,
    bool ProcessAlive,
    IReadOnlyDictionary<string, string> Counters,
    IReadOnlyList<EnduranceGate> Gates);

/// <summary>
/// 用例报告输出：设置 SCADA_ENDURANCE_REPORT_DIR 时写 JSON + Markdown，供夜间/发布前长测归档；
/// 未设置时只在控制台输出摘要（本地回归不产生仓库文件）。
/// </summary>
public static class EnduranceReport
{
    public static string? ReportDirectory =>
        Environment.GetEnvironmentVariable("SCADA_ENDURANCE_REPORT_DIR") is { Length: > 0 } dir ? dir : null;

    public static void Write(EnduranceMetrics metrics)
    {
        var directory = ReportDirectory;
        if (string.IsNullOrWhiteSpace(directory)) return;
        try
        {
            Directory.CreateDirectory(directory);
            var baseName = $"{metrics.Scale}-{metrics.TestName}";
            var json = JsonSerializer.Serialize(metrics, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(Path.Combine(directory, baseName + ".json"), json);
            var markdown = new StringBuilder();
            markdown.AppendLine($"# {metrics.TestName}（{metrics.ScaleName} / {metrics.Scale}）");
            markdown.AppendLine();
            markdown.AppendLine($"- 运行时长：{metrics.DurationSeconds:F1} s");
            markdown.AppendLine($"- CPU 平均：{metrics.CpuPercent:F2}%");
            markdown.AppendLine($"- 工作集：起始 {metrics.WorkingSetStartBytes / 1024d / 1024d:F1} MB，峰值 {metrics.WorkingSetPeakBytes / 1024d / 1024d:F1} MB，结束 {metrics.WorkingSetEndBytes / 1024d / 1024d:F1} MB");
            markdown.AppendLine($"- 稳态内存增长：{metrics.SteadyStateMemoryGrowthRatio * 100:F2}%（{metrics.SteadyStateMemoryWindow}）");
            markdown.AppendLine($"- 延迟 P95：{metrics.LatencyP95Ms:F1} ms（样本 {metrics.LatencySamples}）");
            markdown.AppendLine($"- 线程死锁：{metrics.DeadlockCount}，未处理异常：{metrics.UnhandledExceptions}，注入/观察故障：{metrics.InjectedFaults}/{metrics.TracedFaults}");
            markdown.AppendLine();
            markdown.AppendLine("| 验收项 | 目标 | 实际 | 结果 |");
            markdown.AppendLine("|---|---|---|---|");
            foreach (var gate in metrics.Gates)
                markdown.AppendLine($"| {gate.Name} | {gate.Target} | {gate.Actual} | {(gate.Passed ? "通过" : "失败")} |");
            if (metrics.Counters.Count > 0)
            {
                markdown.AppendLine();
                markdown.AppendLine("## 计数明细");
                markdown.AppendLine();
                foreach (var (key, value) in metrics.Counters)
                    markdown.AppendLine($"- {key}: {value}");
            }
            File.WriteAllText(Path.Combine(directory, baseName + ".md"), markdown.ToString());
        }
        catch (Exception)
        {
            // 报告输出失败不覆盖用例本身的成败判断。
        }
    }
}