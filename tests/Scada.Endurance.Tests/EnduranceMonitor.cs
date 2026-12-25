using System.Diagnostics;
using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Xunit.Sdk;

namespace Scada.Endurance.Tests;

public sealed record EnduranceSample(
    long ElapsedMs,
    long WorkingSetBytes,
    long ManagedBytes,
    int ThreadCount,
    int HandleCount,
    int GcGen0,
    int GcGen1,
    int GcGen2);

public sealed record EnduranceGate(string Name, string Target, string Actual, bool Passed);

/// <summary>
/// 资源稳态趋势：同时给出中前段/末段（或前 24h/后 24h）增长比与分桶单调性，
/// 用于捕获“增长比例尚未超过 10% 但长期只升不降”的资源泄漏。
/// </summary>
public sealed record ResourceTrendAnalysis(
    double GrowthRatio,
    string Window,
    bool SustainedMonotonicGrowth,
    double FirstBucket,
    double LastBucket,
    double NonDecreasingRatio,
    int BucketCount);

/// <summary>
/// 长时运行与故障注入测试的统一观测器：采样进程资源、收集延迟与告警、记录注入/观察到的故障，
/// 并在用例结束时按验收指标表判定、输出可归档的报告。
/// 注意：指标是进程级的，所以本测试程序集禁用了并行执行（见 AssemblyInfo.cs）。
/// </summary>
public sealed class EnduranceMonitor : IDisposable
{
    private readonly EnduranceProfile _profile;
    private readonly EnduranceReportStore _reportStore;
    private readonly DateTime _startedAtUtc = DateTime.UtcNow;
    private readonly Process _process = Process.GetCurrentProcess();
    private readonly TimeSpan _startCpu;
    private readonly long _startWorkingSet;
    private readonly long _startTimestamp = Stopwatch.GetTimestamp();
    private readonly object _gate = new();
    private readonly List<EnduranceSample> _samples = [];
    // 每个延迟指标独立统计：全周期蓄水池抽样 + 最近 5 分钟滚动窗口 + 每小时趋势，均为固定内存。
    private readonly ConcurrentDictionary<EnduranceLatencyMetric, LatencyTracker> _latencyTrackers = new();
    private readonly List<string> _exceptions = [];
    private readonly List<string> _faultsInjected = [];
    private readonly List<string> _faultsTraced = [];
    private readonly List<EnduranceGate> _extraGates = [];
    private readonly Dictionary<string, string> _counters = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _samplingStop = new();
    private readonly Task _samplingTask;
    private readonly TimeSpan _sampleInterval;
    private readonly TimeSpan? _progressInterval;
    private long _nextProgressAtMs;
    private long _lastBeatTimestamp = Stopwatch.GetTimestamp();
    private int _deadlockCount;
    private bool _finished;

    public EnduranceMonitor(string testName, EnduranceProfile profile, EnduranceReportStore? reportStore = null)
    {
        TestName = testName;
        _profile = profile;
        _reportStore = reportStore ?? EnduranceReportStore.ResolveForEnvironment(profile);
        // 统一基准口径：每个场景报告都带上档位规模、固定负载参数与负载指纹，跨版本对比前先核对指纹。
        _counters["负载指纹"] = profile.WorkloadFingerprint;
        _counters["基准规模"] = $"{profile.Devices}设备/{profile.EffectiveTagCount}测点/{profile.WebClients}实时客户端/{profile.Duration.TotalHours:0.##}h";
        _counters["采集周期分布"] = profile.PollIntervalSummary;
        _counters["历史存储比例 %"] = profile.HistoryStoragePercent.ToString(CultureInfo.InvariantCulture);
        _counters["测点变化率 %"] = profile.ChangeRatePercent.ToString(CultureInfo.InvariantCulture);
        _counters["初始历史库行数"] = profile.HistoryDatabaseInitialRows.ToString(CultureInfo.InvariantCulture);
        _counters["模拟网络延迟 ms"] = profile.NetworkLatencyMs.ToString(CultureInfo.InvariantCulture);
        // 正式验收下报告目录不可写/缺少提交编号时立即失败；普通开发运行仅记录告警。
        _reportStore.BeginScenario(testName);
        _process.Refresh();
        _startCpu = _process.TotalProcessorTime;
        _startWorkingSet = _process.WorkingSet64;
        // 长时运行按半小时级采样即可覆盖 24h 窗口；短测按 250ms 采样以观察稳态。
        _sampleInterval = profile.Duration.TotalSeconds >= 3_600 ? TimeSpan.FromSeconds(30) : TimeSpan.FromMilliseconds(250);
        // 长时/正式验收运行每 5 分钟落盘一次阶段性指标快照，进程意外中断时仍保留最后一份数据。
        _progressInterval = EnduranceReport.ReportDirectory is not null && profile.Duration >= TimeSpan.FromMinutes(5)
            ? TimeSpan.FromMinutes(5)
            : null;
        _nextProgressAtMs = _progressInterval is null ? long.MaxValue : (long)_progressInterval.Value.TotalMilliseconds;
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

    /// <summary>
    /// 按指标分类记录一个毫秒延迟。每个分类独立使用标准蓄水池抽样（Algorithm R）保存全周期分布，
    /// 并以固定内存直方图维护最近 5 分钟与每小时趋势；不再用“随机槽位覆盖”导致早期样本被指数级遗忘。
    /// </summary>
    public void RecordLatency(EnduranceLatencyMetric metric, double milliseconds)
    {
        if (!double.IsFinite(milliseconds) || milliseconds < 0) return;
        var tracker = _latencyTrackers.GetOrAdd(metric, m => new LatencyTracker(seed: 20261222 + (int)m * 7919));
        var nowMs = (long)Stopwatch.GetElapsedTime(_startTimestamp).TotalMilliseconds;
        tracker.Record(milliseconds, nowMs);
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
        int injected, traced;
        int deadlock;
        List<string> exceptions;
        List<EnduranceGate> extra;
        Dictionary<string, string> counters;
        lock (_gate)
        {
            samples = [.. _samples];
            injected = _faultsInjected.Count;
            traced = _faultsTraced.Count;
            deadlock = _deadlockCount;
            exceptions = [.. _exceptions];
            extra = [.. _extraGates];
            counters = new Dictionary<string, string>(_counters, StringComparer.Ordinal);
        }

        var latencyNowMs = (long)Stopwatch.GetElapsedTime(_startTimestamp).TotalMilliseconds;
        var latencyReports = new List<LatencyMetricReport>();
        var latencySnapshots = new Dictionary<EnduranceLatencyMetric, LatencySnapshot>();
        // 端到端（页面实时延迟）目标按档位基准 300/500/1000ms，其余指标沿用统一目录目标。
        var endToEndTargetMs = _profile.PageRealtimeP95LimitMs;
        var endToEndTargetText = string.Create(CultureInfo.InvariantCulture, $"P95 < {endToEndTargetMs:F0} ms（{_profile.Name}档页面实时延迟基准）");
        foreach (var metric in EnduranceLatencyCatalog.ReportOrder)
        {
            if (!_latencyTrackers.TryGetValue(metric, out var tracker)) continue;
            var snapshot = tracker.Snapshot(latencyNowMs);
            if (!snapshot.Full.HasSamples) continue;
            latencySnapshots[metric] = snapshot;
            latencyReports.Add(new LatencyMetricReport(
                EnduranceLatencyCatalog.Name(metric),
                EnduranceLatencyCatalog.Scope(metric),
                metric == EnduranceLatencyMetric.EndToEnd ? endToEndTargetText : EnduranceLatencyCatalog.TargetText(metric),
                snapshot.Full,
                snapshot.Last5Minutes,
                snapshot.Hourly));
        }

        var peakWorkingSet = samples.Count == 0 ? endWorkingSet : samples.Max(x => x.WorkingSetBytes);
        peakWorkingSet = Math.Max(peakWorkingSet, endWorkingSet);
        var maxThreads = samples.Count == 0 ? _process.Threads.Count : samples.Max(x => x.ThreadCount);
        var memoryTrend = AnalyzeResourceTrend(samples, elapsedMs, x => x.WorkingSetBytes,
            minAbsoluteIncrease: 1024d * 1024d, minRelativeIncrease: 0.02);
        var memoryGrowthRatio = memoryTrend.GrowthRatio;
        var memoryGrowthWindow = memoryTrend.Window;
        var threadTrend = AnalyzeResourceTrend(samples, elapsedMs, x => x.ThreadCount,
            minAbsoluteIncrease: 2, minRelativeIncrease: 0.10);
        var handleTrend = AnalyzeResourceTrend(samples, elapsedMs, x => x.HandleCount,
            minAbsoluteIncrease: 20, minRelativeIncrease: 0.10);
        var endThreads = _process.Threads.Count;
        var endHandles = ReadHandleCount(_process);
        var peakThreads = samples.Count == 0 ? endThreads : Math.Max(endThreads, samples.Max(x => x.ThreadCount));
        var peakHandles = samples.Count == 0 ? endHandles : Math.Max(endHandles, samples.Max(x => x.HandleCount));
        var lastSample = samples.Count == 0 ? null : samples[^1];
        var endGc0 = lastSample?.GcGen0 ?? GC.CollectionCount(0);
        var endGc1 = lastSample?.GcGen1 ?? GC.CollectionCount(1);
        var endGc2 = lastSample?.GcGen2 ?? GC.CollectionCount(2);
        counters["最大线程数"] = peakThreads.ToString(CultureInfo.InvariantCulture);
        counters["结束线程数"] = endThreads.ToString(CultureInfo.InvariantCulture);
        counters["最大句柄数"] = peakHandles.ToString(CultureInfo.InvariantCulture);
        counters["结束句柄数"] = endHandles.ToString(CultureInfo.InvariantCulture);
        counters["GC Gen0/1/2"] = $"{endGc0}/{endGc1}/{endGc2}";

        var cpuLimit = _profile.FullAcceptance ? _profile.CpuPercentLimit : 85d;
        // 资源稳态/持续增长阈值只对真正跑满档位时长的场景生效；故障注入子场景只运行数秒到数分钟，
        // 其启动抖动不构成“长时资源增长”，但报告仍完整记录指标。正式验收主场景必须满足。
        var enforceSteadyState = _profile.FullAcceptance && elapsed >= _profile.Duration - TimeSpan.FromSeconds(1);
        var gates = new List<EnduranceGate>
        {
            new("未处理异常", "0 次", $"{exceptions.Count} 次", !requireZeroExceptions || exceptions.Count == 0),
            new("进程崩溃", "0 次", _process.HasExited ? "1 次" : "0 次", !_process.HasExited),
            new("非预期数据丢失", "0 条", $"{unexpectedDataLoss} 条", unexpectedDataLoss == 0),
            new("非预期重复控制", "0 次", $"{duplicateControl} 次", duplicateControl == 0),
            new("线程死锁", "0 次", $"{deadlock} 次", deadlock == 0),
            new("稳态内存增长", _profile.FullAcceptance ? "≤ 10%" : "仅记录（非正式验收运行，不判定稳态）",
                $"{memoryGrowthRatio * 100:F2}%（{memoryGrowthWindow}，峰值 {peakWorkingSet / 1024d / 1024d:F1} MB）",
                enforceSteadyState ? memoryGrowthRatio <= EnduranceBaseline.MaxSteadyMemoryGrowth : true),
            new("内存持续单调增长", "无持续单调增长", FormatTrend(memoryTrend, "字节"),
                !enforceSteadyState || !memoryTrend.SustainedMonotonicGrowth),
            new("线程数持续单调增长", "无持续单调增长",
                $"{FormatTrend(threadTrend, "线程")}；峰值 {peakThreads}，结束 {endThreads}",
                !enforceSteadyState || !threadTrend.SustainedMonotonicGrowth),
            new("文件句柄持续单调增长", "无持续单调增长",
                $"{FormatTrend(handleTrend, "句柄")}；峰值 {peakHandles}，结束 {endHandles}",
                !enforceSteadyState || !handleTrend.SustainedMonotonicGrowth),
            new("平均 CPU",
                _profile.FullAcceptance
                    ? string.Create(CultureInfo.InvariantCulture, $"平均 < {cpuLimit:F0}%（{_profile.Name}档基准）")
                    : string.Create(CultureInfo.InvariantCulture, $"平均 < {cpuLimit:F0}%（非正式验收宽松阈值，仅供调试/回归）"),
                $"{cpuPercent:F2}%（{Environment.ProcessorCount} 逻辑核）",
                !enforceSteadyState || cpuPercent < cpuLimit),
            new("关键异常可追踪", "全部可追踪", $"注入 {injected} / 观察到 {traced}", injected == traced)
        };
        var latencyGates = new List<EnduranceGate>();
        if (requireLatency)
        {
            // 阈值门按指标拆分：总线延迟 P95 < 50ms；推送/渲染/端到端由真实浏览器用例测量，
            // 只要存在样本同样按 200/100/500ms 判定（C# 进程内长时用例通常只有采集/总线样本）。
            foreach (var metric in new[]
                     {
                         EnduranceLatencyMetric.Bus, EnduranceLatencyMetric.Push,
                         EnduranceLatencyMetric.Render, EnduranceLatencyMetric.EndToEnd
                     })
            {
                var target = metric == EnduranceLatencyMetric.EndToEnd
                    ? endToEndTargetMs
                    : EnduranceLatencyCatalog.TargetP95Ms(metric)!.Value;
                var targetText = metric == EnduranceLatencyMetric.EndToEnd
                    ? endToEndTargetText
                    : EnduranceLatencyCatalog.TargetText(metric);
                if (!latencySnapshots.TryGetValue(metric, out var snapshot))
                {
                    if (metric == EnduranceLatencyMetric.Bus)
                        latencyGates.Add(new EnduranceGate($"{EnduranceLatencyCatalog.Name(metric)} P95",
                            targetText, "无样本", false));
                    continue;
                }
                latencyGates.Add(new EnduranceGate(
                    $"{EnduranceLatencyCatalog.Name(metric)} P95",
                    targetText,
                    FormatLatencyActual(snapshot),
                    snapshot.Full.P95Ms < target));
            }
        }
        if (latencySnapshots.TryGetValue(EnduranceLatencyMetric.Acquisition, out var acquisition))
        {
            // 采集延迟按协议制定阈值，本表只记录五类口径中的采集延迟，不设统一数值门。
            latencyGates.Add(new EnduranceGate("采集延迟（按协议记录）", EnduranceLatencyCatalog.TargetText(EnduranceLatencyMetric.Acquisition),
                FormatLatencyActual(acquisition), true));
        }
        gates.AddRange(latencyGates);
        gates.AddRange(extra);

        Metrics = new EnduranceMetrics(
            TestName, _profile.Scale.ToString(), _profile.Name, elapsed.TotalSeconds, cpuPercent,
            _startWorkingSet, peakWorkingSet, endWorkingSet, memoryGrowthRatio, memoryGrowthWindow,
            maxThreads, deadlock, exceptions.Count, injected, traced,
            !_process.HasExited, counters, latencyReports, gates,
            _profile.FullAcceptance,
            _profile.AcceptanceMode.ToString().ToLowerInvariant(),
            _profile.AcceptanceLabel,
            _profile.OverrideSummary,
            _profile.StandardDuration.TotalSeconds,
            _profile.Duration.TotalSeconds,
            EnduranceEnvironment.Commit,
            EnduranceEnvironment.RunId,
            EnduranceEnvironment.MachineName,
            EnduranceEnvironment.MachineConfig,
            false,
            EnduranceConclusion.Incomplete,
            false,
            _startedAtUtc.ToString("O"),
            "",
            "",
            threadTrend.GrowthRatio,
            handleTrend.GrowthRatio,
            peakThreads,
            peakHandles,
            endThreads,
            endHandles,
            memoryTrend.SustainedMonotonicGrowth,
            threadTrend.SustainedMonotonicGrowth,
            handleTrend.SustainedMonotonicGrowth);
        return gates;
    }

    private static string FormatTrend(ResourceTrendAnalysis trend, string unit)
    {
        if (trend.BucketCount == 0) return "样本不足";
        var start = string.Format(CultureInfo.InvariantCulture, "{0:F1}", trend.FirstBucket);
        var end = string.Format(CultureInfo.InvariantCulture, "{0:F1}", trend.LastBucket);
        return string.Create(CultureInfo.InvariantCulture,
            $"分桶均值 {start} → {end} {unit}，非递减比例 {trend.NonDecreasingRatio * 100:F0}%（{trend.BucketCount} 桶）");
    }

    private static string FormatLatencyActual(LatencySnapshot snapshot)
    {
        var full = snapshot.Full;
        var last5 = snapshot.Last5Minutes;
        var last5Text = last5.HasSamples
            ? string.Create(CultureInfo.InvariantCulture, $"P95 {last5.P95Ms:F1} ms（样本 {last5.TotalSamples}）")
            : "无样本";
        return string.Create(CultureInfo.InvariantCulture,
            $"全周期 P95 {full.P95Ms:F1} ms（P50 {full.P50Ms:F1} / P99 {full.P99Ms:F1} / 最大 {full.MaxMs:F1} ms，样本 {full.TotalSamples}/{full.SampledSamples}）；最近 5 分钟 {last5Text}");
    }

    private static string FormatLatencyBrief(EnduranceMetrics metrics)
    {
        if (metrics.Latencies.Count == 0) return "无延迟样本";
        return string.Join("；", metrics.Latencies.Select(x =>
            string.Create(CultureInfo.InvariantCulture, $"{x.Metric} P95 {x.FullPeriod.P95Ms:F1}ms（最近5分钟 {x.Last5Minutes.P95Ms:F1}ms）")));
    }

    public EnduranceMetrics? Metrics { get; private set; }

    /// <summary>评估、写报告并断言；任何一项门未通过都会带明细失败。</summary>
    public EnduranceMetrics FinishAndAssert(long unexpectedDataLoss = 0, long duplicateControl = 0,
        bool requireLatency = true, bool requireZeroExceptions = true)
    {
        if (_finished) return Metrics!;
        _finished = true;
        var gates = Evaluate(unexpectedDataLoss, duplicateControl, requireLatency, requireZeroExceptions);
        var failed = gates.Where(x => !x.Passed).ToList();
        var conclusion = failed.Count == 0 ? EnduranceConclusion.Passed : EnduranceConclusion.Failed;
        Metrics = Metrics! with
        {
            Conclusion = conclusion,
            Complete = true,
            Interrupted = false,
            StartedAtUtc = _startedAtUtc.ToString("O"),
            FinishedAtUtc = DateTime.UtcNow.ToString("O"),
            AbortReason = ""
        };
        var metrics = Metrics!;
        string? failureMessage = null;
        if (failed.Count > 0)
        {
            var builder = new StringBuilder();
            builder.AppendLine($"长时/故障注入校验未通过（{TestName}，档位 {_profile.Name}，{_profile.AcceptanceLabel}）：");
            foreach (var gate in failed) builder.AppendLine($"  - {gate.Name}：目标 {gate.Target}，实际 {gate.Actual}");
            builder.AppendLine($"耗时 {metrics.DurationSeconds:F1}s，CPU {metrics.CpuPercent:F2}%，内存增长 {metrics.SteadyStateMemoryGrowthRatio * 100:F2}%，{FormatLatencyBrief(metrics)}");
            failureMessage = builder.ToString();
        }

        var writeResult = _reportStore.CompleteScenario(TestName, metrics);
        if (!writeResult.Success)
        {
            if (_reportStore.Context.IsAcceptance)
            {
                // 正式验收：报告必须成功生成；报告失败不能覆盖原始验收门失败明细。
                var message = new StringBuilder();
                if (failureMessage is not null)
                {
                    message.AppendLine(failureMessage.TrimEnd());
                    message.AppendLine();
                }
                message.AppendLine($"正式验收报告生成失败，验收判定不通过（{TestName}）：{writeResult.Error}");
                throw new XunitException(message.ToString());
            }
            Console.WriteLine($"[endurance] 警告：报告写入失败（{TestName}，普通开发运行不改变用例断言）：{writeResult.Error}");
        }

        if (failureMessage is not null)
        {
            var message = writeResult.Success
                ? failureMessage
                : $"{failureMessage.TrimEnd()}\n（附：报告写入亦失败：{writeResult.Error}）";
            throw new XunitException(message);
        }
        Console.WriteLine($"[endurance] {TestName} 通过（{_profile.AcceptanceLabel}，结论 {conclusion}）：{metrics.DurationSeconds:F1}s，CPU {metrics.CpuPercent:F2}%，内存增长 {metrics.SteadyStateMemoryGrowthRatio * 100:F2}%，{FormatLatencyBrief(metrics)}，注入故障 {metrics.InjectedFaults}/{metrics.TracedFaults}");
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
                TryWriteProgressSnapshot();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void TryWriteProgressSnapshot()
    {
        if (_progressInterval is null) return;
        try
        {
            _process.Refresh();
            var elapsedMs = (long)Stopwatch.GetElapsedTime(_startTimestamp).TotalMilliseconds;
            if (elapsedMs < _nextProgressAtMs) return;
            _nextProgressAtMs = elapsedMs + (long)_progressInterval.Value.TotalMilliseconds;
            var elapsedSeconds = Math.Max(0.1, elapsedMs / 1000d);
            var cpuDelta = _process.TotalProcessorTime - _startCpu;
            var cpuPercent = cpuDelta.TotalMilliseconds / (elapsedMs * Math.Max(1, Environment.ProcessorCount)) * 100d;
            // 进度快照的延迟摘要取总线延迟全周期 P95；五类完整指标在最终报告中分列。
            var busSnapshot = _latencyTrackers.TryGetValue(EnduranceLatencyMetric.Bus, out var busTracker)
                ? busTracker.Snapshot(elapsedMs)
                : LatencySnapshot.Empty;
            lock (_gate)
            {
                var progress = new EnduranceProgress(
                    TestName, _profile.Scale.ToString(), _profile.Name,
                    _profile.AcceptanceMode.ToString().ToLowerInvariant(), _profile.AcceptanceLabel,
                    EnduranceEnvironment.Commit, EnduranceEnvironment.RunId, EnduranceEnvironment.MachineName,
                    DateTime.UtcNow, elapsedSeconds, _profile.Duration.TotalSeconds, _profile.StandardDuration.TotalSeconds,
                    "running", Math.Round(cpuPercent, 2), _process.WorkingSet64,
                    Math.Round(busSnapshot.Full.P95Ms, 2), (int)Math.Min(int.MaxValue, busSnapshot.Full.TotalSamples),
                _deadlockCount, _exceptions.Count, _faultsInjected.Count, _faultsTraced.Count,
                _process.Threads.Count, ReadHandleCount(_process), GC.GetTotalMemory(false),
                GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2));
                EnduranceReport.WriteProgress(progress);
            }
        }
        catch (Exception)
        {
            // 阶段性快照仅用于中断留痕，写入失败不打断被测流程。
        }
    }

    private void Sample()
    {
        try
        {
            _process.Refresh();
            var elapsed = (long)Stopwatch.GetElapsedTime(_startTimestamp).TotalMilliseconds;
            var sample = new EnduranceSample(
                elapsed,
                _process.WorkingSet64,
                GC.GetTotalMemory(false),
                _process.Threads.Count,
                ReadHandleCount(_process),
                GC.CollectionCount(0),
                GC.CollectionCount(1),
                GC.CollectionCount(2));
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

    private static int ReadHandleCount(Process process)
    {
        try
        {
            if (OperatingSystem.IsWindows()) return process.HandleCount;
            if (OperatingSystem.IsLinux())
            {
                var directory = $"/proc/{process.Id}/fd";
                return Directory.Exists(directory) ? Directory.EnumerateFileSystemEntries(directory).Count() : -1;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or UnauthorizedAccessException or IOException or System.ComponentModel.Win32Exception)
        {
            // 进程瞬时退出或平台不支持句柄计数时返回 -1，由趋势分析忽略该样本。
        }
        return -1;
    }

    internal static (double Ratio, string Window) ComputeSteadyStateGrowth(
        List<EnduranceSample> samples,
        double elapsedMs,
        Func<EnduranceSample, double>? selector = null)
    {
        if (samples.Count < 2) return (0, "样本不足");
        selector ??= x => x.WorkingSetBytes;
        var lastElapsed = samples[^1].ElapsedMs;
        if (lastElapsed <= 0) lastElapsed = (long)elapsedMs;
        double Average(IEnumerable<EnduranceSample> source)
        {
            double sum = 0; var count = 0;
            foreach (var sample in source)
            {
                var value = selector(sample);
                if (!double.IsFinite(value) || value < 0) continue;
                sum += value;
                count++;
            }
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

    internal static ResourceTrendAnalysis AnalyzeResourceTrend(
        List<EnduranceSample> samples,
        double elapsedMs,
        Func<EnduranceSample, double> selector,
        double minAbsoluteIncrease,
        double minRelativeIncrease)
    {
        var valid = samples
            .Where(x => double.IsFinite(selector(x)) && selector(x) >= 0)
            .ToList();
        if (valid.Count < 2)
            return new ResourceTrendAnalysis(0, "样本不足", false, 0, 0, 0, 0);

        var (ratio, window) = ComputeSteadyStateGrowth(valid, elapsedMs, selector);

        // 预热 20% 后按时间切成最多 12 个桶；桶均值可过滤单次 GC/线程池抖动，只保留持续方向性变化。
        var lastElapsed = valid[^1].ElapsedMs;
        if (lastElapsed <= 0) lastElapsed = (long)Math.Max(1, elapsedMs);
        var warmup = lastElapsed * 0.20;
        var steady = valid.Where(x => x.ElapsedMs >= warmup).ToList();
        if (steady.Count < 6) steady = valid;
        var bucketCount = steady.Count >= 24 ? 12 : Math.Max(2, Math.Min(6, steady.Count / 2));
        if (steady.Count < 4 || bucketCount < 2)
            return new ResourceTrendAnalysis(ratio, window, false, selector(steady[0]), selector(steady[^1]), 0, bucketCount);

        var startMs = steady[0].ElapsedMs;
        var spanMs = Math.Max(1d, steady[^1].ElapsedMs - startMs);
        var sums = new double[bucketCount];
        var counts = new int[bucketCount];
        foreach (var sample in steady)
        {
            var index = (int)Math.Clamp((sample.ElapsedMs - startMs) / spanMs * (bucketCount - 1), 0, bucketCount - 1);
            if (bucketCount > 1 && sample.ElapsedMs >= steady[^1].ElapsedMs) index = bucketCount - 1;
            sums[index] += selector(sample);
            counts[index]++;
        }
        var buckets = new List<double>(bucketCount);
        for (var i = 0; i < bucketCount; i++)
            if (counts[i] > 0) buckets.Add(sums[i] / counts[i]);
        if (buckets.Count < 4)
            return new ResourceTrendAnalysis(ratio, window, false,
                buckets.Count > 0 ? buckets[0] : 0, buckets.Count > 0 ? buckets[^1] : 0, 0, buckets.Count);

        var first = buckets[0];
        var last = buckets[^1];
        var min = buckets.Min();
        var max = buckets.Max();
        var tolerance = Math.Max(1e-9, (max - min) * 0.005);
        var nonDecreasing = 0;
        for (var i = 1; i < buckets.Count; i++)
            if (buckets[i] + tolerance >= buckets[i - 1]) nonDecreasing++;
        var nonDecreasingRatio = nonDecreasing / (double)(buckets.Count - 1);
        var increase = last - first;
        var relativeIncrease = first > 0 ? increase / first : 0;
        var sustained = buckets.Count >= 4
            && nonDecreasingRatio >= 0.80
            && increase >= minAbsoluteIncrease
            && relativeIncrease >= minRelativeIncrease;
        return new ResourceTrendAnalysis(ratio, window, sustained, first, last, nonDecreasingRatio, buckets.Count);
    }

    public void Dispose()
    {
        if (!_finished)
        {
            _finished = true;
            try
            {
                var gates = Evaluate(0, 0, requireLatency: false, requireZeroExceptions: false);
                if (Metrics is not null)
                {
                    // 用例在调用 FinishAndAssert 前退出（断言失败/异常/取消）：兜底指标必须标记为 Aborted 且不完整，
                    // 绝不能把异常退出时生成的兜底指标当作完整通过结果；报告失败也在释放路径吞掉，避免覆盖原始测试异常。
                    var abortReason = "测试在调用 FinishAndAssert 之前退出（断言失败、异常或取消），以下为兜底指标，不构成完整测试结果";
                    var fallbackGates = gates
                        .Concat([new EnduranceGate("场景完整执行", "完成全部用例逻辑并调用 FinishAndAssert 收尾", "测试中途退出（未完成正常收尾）", false)])
                        .ToList();
                    Metrics = Metrics with
                    {
                        Gates = fallbackGates,
                        Interrupted = true,
                        Conclusion = EnduranceConclusion.Aborted,
                        Complete = false,
                        StartedAtUtc = _startedAtUtc.ToString("O"),
                        FinishedAtUtc = DateTime.UtcNow.ToString("O"),
                        AbortReason = abortReason
                    };
                    var writeResult = _reportStore.AbortScenario(TestName, Metrics, abortReason);
                    if (!writeResult.Success)
                        Console.WriteLine($"[endurance] 警告：中断兜底报告写入失败（{TestName}）：{writeResult.Error}");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[endurance] 警告：中断兜底报告生成异常（{TestName}）：{ex.GetType().Name}: {ex.Message}");
            }
        }
        StopSampling();
        _samplingStop.Dispose();
        _process.Dispose();
    }
}

/// <summary>
/// 单个延迟指标的报告条目：指标名、测量范围、目标、全周期与最近 5 分钟摘要、每小时趋势。
/// 不同口径（采集/总线/推送/渲染/端到端）分条保存，报告据此明确区分总线延迟与页面延迟。
/// </summary>
public sealed record LatencyMetricReport(
    string Metric,
    string MeasurementScope,
    string Target,
    LatencySummary FullPeriod,
    LatencySummary Last5Minutes,
    IReadOnlyList<LatencyHourBucket> HourlyTrend);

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
    int MaxThreads,
    int DeadlockCount,
    int UnhandledExceptions,
    int InjectedFaults,
    int TracedFaults,
    bool ProcessAlive,
    IReadOnlyDictionary<string, string> Counters,
    IReadOnlyList<LatencyMetricReport> Latencies,
    IReadOnlyList<EnduranceGate> Gates,
    bool OfficialAcceptance = false,
    string AcceptanceMode = "regression",
    string AcceptanceLabel = "回归冒烟（非正式验收）",
    string OverrideSummary = "",
    double StandardDurationSeconds = 0,
    double PlannedDurationSeconds = 0,
    string Commit = "unknown",
    string RunId = "",
    string MachineName = "",
    string MachineConfig = "",
    bool Interrupted = false,
    string Conclusion = "Incomplete",
    bool Complete = false,
    string StartedAtUtc = "",
    string FinishedAtUtc = "",
    string AbortReason = "",
    double SteadyStateThreadGrowthRatio = 0,
    double SteadyStateHandleGrowthRatio = 0,
    int PeakThreadCount = 0,
    int PeakHandleCount = 0,
    int EndThreadCount = 0,
    int EndHandleCount = 0,
    bool SustainedMemoryGrowth = false,
    bool SustainedThreadGrowth = false,
    bool SustainedHandleGrowth = false);

/// <summary>长时运行期间每 5 分钟落盘的阶段性指标快照；进程意外中断时保留最后一份数据。</summary>
public sealed record EnduranceProgress(
    string TestName,
    string Scale,
    string ScaleName,
    string AcceptanceMode,
    string AcceptanceLabel,
    string Commit,
    string RunId,
    string MachineName,
    DateTime TimestampUtc,
    double ElapsedSeconds,
    double PlannedDurationSeconds,
    double StandardDurationSeconds,
    string Status,
    double CpuPercent,
    long WorkingSetBytes,
    double LatencyP95Ms,
    int LatencySamples,
    int DeadlockCount,
    int UnhandledExceptions,
    int InjectedFaults,
    int TracedFaults,
    int ThreadCount = 0,
    int HandleCount = 0,
    long ManagedBytes = 0,
    int GcGen0 = 0,
    int GcGen1 = 0,
    int GcGen2 = 0);

/// <summary>报告元数据：提交版本、运行 ID 与测试机器配置。脚本/工作流通过环境变量注入，本地运行给出可解释的回退值。</summary>
public static class EnduranceEnvironment
{
    public static string Commit => Read("SCADA_ENDURANCE_COMMIT") ?? "unknown";

    public static string RunId => Read("SCADA_ENDURANCE_RUN_ID") ?? "local";

    public static string MachineName => Environment.MachineName;

    public static string MachineConfig => Read("SCADA_ENDURANCE_MACHINE_CONFIG") ?? BuildFallbackMachineConfig();

    public static string? Read(string name)
    {
        var value = Environment.GetEnvironmentVariable(name)?.Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }

    private static string BuildFallbackMachineConfig()
    {
        var os = RuntimeInformation.OSDescription.Trim();
        var memoryBytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        var memory = memoryBytes > 0 ? $"{memoryBytes / 1024d / 1024d / 1024d:F1} GB" : "未知";
        return $"{os} | CPU {Environment.ProcessorCount} 逻辑核 | 内存 {memory} | {RuntimeInformation.FrameworkDescription}";
    }
}

/// <summary>
/// 用例报告目录与运行中进度快照：正式报告（JSON + Markdown + manifest.json）由 <see cref="EnduranceReportStore"/> 负责，
/// 先写临时文件再原子替换；设置 SCADA_ENDURANCE_REPORT_DIR 时落盘，未设置时只在控制台输出摘要（本地回归不产生仓库文件）。
/// </summary>
public static class EnduranceReport
{
    public static string? ReportDirectory =>
        Environment.GetEnvironmentVariable("SCADA_ENDURANCE_REPORT_DIR") is { Length: > 0 } dir ? dir : null;

    /// <summary>
    /// 每 5 分钟保存一份运行中进度快照：追加到 {Scale}-{TestName}.progress.jsonl（完整历史），
    /// 并覆盖 {Scale}-{TestName}.progress.json（最新一份）。进程被中断时已产生的数据仍在。
    /// </summary>
    public static void WriteProgress(EnduranceProgress progress)
    {
        var directory = ReportDirectory;
        if (string.IsNullOrWhiteSpace(directory)) return;
        try
        {
            Directory.CreateDirectory(directory);
            var line = JsonSerializer.Serialize(progress);
            File.AppendAllText(Path.Combine(directory, $"{progress.Scale}-{progress.TestName}.progress.jsonl"), line + Environment.NewLine);
            var path = Path.Combine(directory, $"{progress.Scale}-{progress.TestName}.progress.json");
            var json = JsonSerializer.Serialize(progress, new JsonSerializerOptions { WriteIndented = true });
            var temp = path + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception)
        {
            // 快照写失败不影响主流程。
        }
    }
}
