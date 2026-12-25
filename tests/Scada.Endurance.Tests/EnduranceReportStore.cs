using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Scada.Endurance.Tests;

/// <summary>独立于验收门的测试结论：只有完整执行且全部验收门通过才为 Passed。</summary>
public static class EnduranceConclusion
{
    public const string Passed = "Passed";
    public const string Failed = "Failed";
    public const string Aborted = "Aborted";
    public const string Incomplete = "Incomplete";
}

public sealed record EnduranceReportWriteResult(bool Success, string? Error)
{
    public static readonly EnduranceReportWriteResult Ok = new(true, null);
    public static EnduranceReportWriteResult Fail(string error) => new(false, error);
}

/// <summary>
/// 正式验收必需的长时/故障注入测试场景清单。
/// 与 tools/ci/verify-endurance-report.ps1 共用同一份 endurance-scenarios.json，防止测试程序集漏跑场景。
/// </summary>
public static class EnduranceScenarioCatalog
{
    private static readonly Lazy<IReadOnlyList<string>> LazyNames = new(Load);

    public static IReadOnlyList<string> RequiredScenarioNames => LazyNames.Value;

    private static IReadOnlyList<string> Load()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "endurance-scenarios.json");
        if (!File.Exists(path))
            throw new FileNotFoundException($"缺少长时测试场景清单：{path}", path);
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        if (!document.RootElement.TryGetProperty("scenarios", out var array) || array.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException($"长时测试场景清单格式无效（缺少 scenarios 数组）：{path}");
        var names = new List<string>();
        foreach (var item in array.EnumerateArray())
        {
            var name = item.GetString()?.Trim();
            if (string.IsNullOrEmpty(name)) continue;
            if (names.Contains(name, StringComparer.Ordinal))
                throw new InvalidDataException($"长时测试场景清单存在重复项：{name}");
            names.Add(name);
        }
        if (names.Count == 0) throw new InvalidDataException($"长时测试场景清单为空：{path}");
        return names;
    }
}

/// <summary>一次测试运行（单个 dotnet test 进程）的报告上下文：目录、运行模式、提交/运行标识与必需场景。</summary>
public sealed record EnduranceReportContext
{
    public string? ReportDirectory { get; init; }

    /// <summary>是否正式验收运行（正式档位 small/medium/large 且未覆盖时长/故障循环）。</summary>
    public bool IsAcceptance { get; init; }

    public string Mode => IsAcceptance ? "Acceptance" : "Development";

    public string Commit { get; init; } = "unknown";

    public string RunId { get; init; } = "local";

    public string RunAttempt { get; init; } = "0";

    public string Ref { get; init; } = "local";

    public string Workflow { get; init; } = "local";

    public string Scale { get; init; } = "Regression";

    public string ScaleName { get; init; } = "回归冒烟";

    public double PlannedDurationSeconds { get; init; }

    public double StandardDurationSeconds { get; init; }

    public int FaultCycles { get; init; }

    public string AcceptanceMode { get; init; } = "regression";

    public string AcceptanceLabel { get; init; } = "回归冒烟（非正式验收）";

    public string OverrideSummary { get; init; } = "";

    public DateTime StartedAtUtc { get; init; } = DateTime.UtcNow;

    public IReadOnlyList<string> ExpectedScenarios { get; init; } = [];

    public static EnduranceReportContext FromEnvironment(EnduranceProfile profile)
    {
        var commit = EnduranceEnvironment.Commit;
        if (string.IsNullOrWhiteSpace(commit) || string.Equals(commit, "unknown", StringComparison.OrdinalIgnoreCase))
            commit = EnduranceReportStore.TryResolveGitCommit() ?? "unknown";
        var runId = EnduranceEnvironment.RunId;
        if (string.IsNullOrWhiteSpace(runId)) runId = "local";
        return new EnduranceReportContext
        {
            ReportDirectory = EnduranceReport.ReportDirectory,
            IsAcceptance = profile.AcceptanceMode == EnduranceAcceptanceMode.Official,
            Commit = commit,
            RunId = runId,
            RunAttempt = EnduranceEnvironment.Read("SCADA_ENDURANCE_RUN_ATTEMPT") ?? "0",
            Ref = EnduranceEnvironment.Read("SCADA_ENDURANCE_REF") ?? "local",
            Workflow = EnduranceEnvironment.Read("SCADA_ENDURANCE_WORKFLOW") ?? "local",
            Scale = profile.Scale.ToString(),
            ScaleName = profile.Name,
            PlannedDurationSeconds = profile.Duration.TotalSeconds,
            StandardDurationSeconds = profile.StandardDuration.TotalSeconds,
            FaultCycles = profile.FaultCycles,
            AcceptanceMode = profile.AcceptanceMode.ToString().ToLowerInvariant(),
            AcceptanceLabel = profile.AcceptanceLabel,
            OverrideSummary = profile.OverrideSummary,
            StartedAtUtc = DateTime.UtcNow,
            ExpectedScenarios = EnduranceScenarioCatalog.RequiredScenarioNames
        };
    }
}

/// <summary>
/// 长时测试报告存储：按运行维护 manifest.json，每个场景报告（JSON + Markdown）先写临时文件再原子替换。
/// 正式验收（Acceptance）下报告目录不可用/清单写入失败/场景报告缺失均抛出并判失败；
/// 普通开发运行不因报告失败改变用例断言，但仍记录告警供脚本/工作流校验。
/// </summary>
public sealed class EnduranceReportStore
{
    private static readonly Lazy<EnduranceReportStore> LazyCurrent = new(() =>
        new EnduranceReportStore(EnduranceReportContext.FromEnvironment(EnduranceProfile.Current)));

    private static readonly object StoresGate = new();
    private static readonly Dictionary<string, EnduranceReportStore> Stores = new(StringComparer.OrdinalIgnoreCase);

    private static readonly Lazy<string?> LazyGitCommit = new(ResolveGitCommitCore);

    private static readonly JsonSerializerOptions ReportJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly JsonSerializerOptions ManifestJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly object _gate = new();
    private readonly List<ScenarioState> _scenarios;
    private readonly List<string> _errors = [];
    private bool _initialized;
    private string? _initializationError;

    public EnduranceReportStore(EnduranceReportContext context)
    {
        Context = context ?? throw new ArgumentNullException(nameof(context));
        if (context.ExpectedScenarios.Count == 0)
            throw new ArgumentException("ExpectedScenarios 不能为空", nameof(context));
        _scenarios = [];
        foreach (var name in context.ExpectedScenarios)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("ExpectedScenarios 不能包含空场景名", nameof(context));
            if (_scenarios.Any(x => x.Name == name)) throw new ArgumentException($"ExpectedScenarios 存在重复项：{name}", nameof(context));
            _scenarios.Add(new ScenarioState(name));
        }
    }

    public static EnduranceReportStore Current => LazyCurrent.Value;

    /// <summary>
    /// 按当前进程环境变量解析报告存储（同一报告目录/验收模式复用同一份清单）。
    /// 若运行期临时改写了 SCADA_ENDURANCE_REPORT_DIR（例如隔离的报告格式自测），则使用独立报告目录的清单，避免污染正式清单。
    /// </summary>
    public static EnduranceReportStore ResolveForEnvironment(EnduranceProfile profile)
    {
        var raw = EnduranceReport.ReportDirectory;
        string? directory = null;
        if (!string.IsNullOrWhiteSpace(raw))
        {
            try { directory = Path.GetFullPath(raw); } catch { directory = raw; }
        }
        var key = $"{directory ?? "<none>"}|{(int)profile.AcceptanceMode}";
        lock (StoresGate)
        {
            if (Stores.TryGetValue(key, out var existing)) return existing;
            var context = EnduranceReportContext.FromEnvironment(profile) with
            {
                ReportDirectory = directory,
                IsAcceptance = profile.AcceptanceMode == EnduranceAcceptanceMode.Official
            };
            var store = new EnduranceReportStore(context);
            Stores[key] = store;
            return store;
        }
    }

    public EnduranceReportContext Context { get; }

    public bool Enabled => !string.IsNullOrWhiteSpace(Context.ReportDirectory);

    public string? DirectoryPath => string.IsNullOrWhiteSpace(Context.ReportDirectory) ? null : Context.ReportDirectory;

    public static string? TryResolveGitCommit() => LazyGitCommit.Value;

    private static string? ResolveGitCommitCore()
    {
        try
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, ".git")))
                directory = directory.Parent;
            if (directory is null) return null;
            var startInfo = new ProcessStartInfo("git")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            startInfo.ArgumentList.Add("-C");
            startInfo.ArgumentList.Add(directory.FullName);
            startInfo.ArgumentList.Add("rev-parse");
            startInfo.ArgumentList.Add("HEAD");
            using var process = Process.Start(startInfo);
            if (process is null) return null;
            var output = process.StandardOutput.ReadToEnd().Trim();
            if (!process.WaitForExit(3000))
            {
                try { process.Kill(true); } catch { }
                return null;
            }
            if (process.ExitCode != 0) return null;
            return output.Length == 40 && output.All(Uri.IsHexDigit) ? output : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>用例开始时登记：正式验收下初始化报告目录/清单（不可写立即失败）；开发运行失败只记录告警。</summary>
    public void BeginScenario(string testName)
    {
        lock (_gate)
        {
            InitializeLocked();
            var state = GetOrAddScenarioLocked(testName);
            if (state.Started) return;
            state.Started = true;
            state.StartedAtUtc = DateTime.UtcNow.ToString("O");
            state.Conclusion = EnduranceConclusion.Incomplete;
            state.Complete = false;
            if (!Enabled || _initializationError is not null) return;
            try
            {
                WriteManifestLocked();
            }
            catch (Exception ex)
            {
                if (Context.IsAcceptance)
                    throw new InvalidOperationException($"正式验收报告清单初始化失败（{DirectoryPath}）：{ex.GetType().Name}: {ex.Message}", ex);
                _initializationError = $"报告清单写入失败：{ex.GetType().Name}: {ex.Message}";
                Console.WriteLine($"[endurance] 警告：{_initializationError}（普通开发运行继续）");
            }
        }
    }

    /// <summary>用例正常收尾：原子写入 JSON + Markdown 并更新 manifest；返回报告是否成功落盘。</summary>
    public EnduranceReportWriteResult CompleteScenario(string testName, EnduranceMetrics metrics)
    {
        lock (_gate)
        {
            if (!Enabled)
            {
                return Context.IsAcceptance
                    ? EnduranceReportWriteResult.Fail("正式验收必须设置 SCADA_ENDURANCE_REPORT_DIR 报告目录")
                    : EnduranceReportWriteResult.Ok;
            }
            if (_initializationError is not null) return EnduranceReportWriteResult.Fail(_initializationError);
            var state = GetOrAddScenarioLocked(testName);
            var normalized = NormalizeMetadata(metrics);
            var jsonPath = Path.Combine(DirectoryPath!, FileName(normalized.Scale, testName, ".json"));
            var markdownPath = Path.Combine(DirectoryPath!, FileName(normalized.Scale, testName, ".md"));
            try
            {
                var json = JsonSerializer.Serialize(normalized, ReportJsonOptions);
                var markdown = BuildMarkdown(normalized);
                WritePairAtomic(jsonPath, json, markdownPath, markdown);
                state.Conclusion = normalized.Conclusion;
                state.Complete = normalized.Complete;
                state.FinishedAtUtc = DateTime.UtcNow.ToString("O");
                state.DurationSeconds = normalized.DurationSeconds;
                state.ReportJson = Path.GetFileName(jsonPath);
                state.ReportMarkdown = Path.GetFileName(markdownPath);
                state.JsonSha256 = Sha256Hex(json);
                state.MarkdownSha256 = Sha256Hex(markdown);
                state.Error = null;
                WriteManifestLocked();
                return EnduranceReportWriteResult.Ok;
            }
            catch (Exception ex)
            {
                TryDelete(jsonPath);
                TryDelete(markdownPath);
                state.Conclusion = EnduranceConclusion.Incomplete;
                state.Complete = false;
                state.FinishedAtUtc = DateTime.UtcNow.ToString("O");
                state.ReportJson = null;
                state.ReportMarkdown = null;
                state.JsonSha256 = null;
                state.MarkdownSha256 = null;
                state.Error = $"报告写入失败：{ex.GetType().Name}: {ex.Message}";
                try { WriteManifestLocked(); } catch { }
                return EnduranceReportWriteResult.Fail($"{state.Error}（目录 {DirectoryPath}）");
            }
        }
    }

    /// <summary>用例中途退出（断言失败/异常/取消）的兜底快照：结论固定为 Aborted，绝不抛出覆盖原始异常。</summary>
    public EnduranceReportWriteResult AbortScenario(string testName, EnduranceMetrics metrics, string reason)
    {
        try
        {
            lock (_gate)
            {
                if (!Enabled)
                {
                    return Context.IsAcceptance
                        ? EnduranceReportWriteResult.Fail("正式验收必须设置 SCADA_ENDURANCE_REPORT_DIR 报告目录")
                        : EnduranceReportWriteResult.Ok;
                }
                if (_initializationError is not null) return EnduranceReportWriteResult.Fail(_initializationError);
                var state = GetOrAddScenarioLocked(testName);
                var normalized = NormalizeMetadata(metrics with
                {
                    Conclusion = EnduranceConclusion.Aborted,
                    Complete = false,
                    Interrupted = true,
                    AbortReason = reason
                });
                var jsonPath = Path.Combine(DirectoryPath!, FileName(normalized.Scale, testName, ".json"));
                var markdownPath = Path.Combine(DirectoryPath!, FileName(normalized.Scale, testName, ".md"));
                try
                {
                    var json = JsonSerializer.Serialize(normalized, ReportJsonOptions);
                    var markdown = BuildMarkdown(normalized);
                    WritePairAtomic(jsonPath, json, markdownPath, markdown);
                    state.Conclusion = EnduranceConclusion.Aborted;
                    state.Complete = false;
                    state.FinishedAtUtc = DateTime.UtcNow.ToString("O");
                    state.DurationSeconds = normalized.DurationSeconds;
                    state.ReportJson = Path.GetFileName(jsonPath);
                    state.ReportMarkdown = Path.GetFileName(markdownPath);
                    state.JsonSha256 = Sha256Hex(json);
                    state.MarkdownSha256 = Sha256Hex(markdown);
                    state.Error = reason;
                    WriteManifestLocked();
                    return EnduranceReportWriteResult.Ok;
                }
                catch (Exception ex)
                {
                    TryDelete(jsonPath);
                    TryDelete(markdownPath);
                    state.Conclusion = EnduranceConclusion.Incomplete;
                    state.Complete = false;
                    state.FinishedAtUtc = DateTime.UtcNow.ToString("O");
                    state.ReportJson = null;
                    state.ReportMarkdown = null;
                    state.Error = reason;
                    _errors.Add($"{testName}: 中断兜底报告写入失败：{ex.GetType().Name}: {ex.Message}");
                    try { WriteManifestLocked(); } catch { }
                    return EnduranceReportWriteResult.Fail($"{ex.GetType().Name}: {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            return EnduranceReportWriteResult.Fail($"{ex.GetType().Name}: {ex.Message}");
        }
    }

    private void InitializeLocked()
    {
        if (_initialized) return;
        _initialized = true;
        if (Context.IsAcceptance)
        {
            if (!Enabled)
                throw new InvalidOperationException("正式验收必须设置可写报告目录（SCADA_ENDURANCE_REPORT_DIR / run-endurance.ps1 -ReportDir）");
            if (string.IsNullOrWhiteSpace(Context.Commit) || string.Equals(Context.Commit, "unknown", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("正式验收报告必须记录可识别的提交编号（由 run-endurance.ps1 -Commit / SCADA_ENDURANCE_COMMIT / GITHUB_SHA 注入）");
        }
        if (!Enabled) return;
        try
        {
            Directory.CreateDirectory(DirectoryPath!);
            ResetStaleFilesLocked();
            ProbeWritableLocked();
        }
        catch (Exception ex)
        {
            if (Context.IsAcceptance)
                throw new InvalidOperationException($"正式验收报告目录不可写或无法初始化：{DirectoryPath}（{ex.GetType().Name}: {ex.Message}）", ex);
            _initializationError = $"报告目录不可用：{ex.GetType().Name}: {ex.Message}";
            Console.WriteLine($"[endurance] 警告：{_initializationError}（普通开发运行继续；带报告门禁的脚本将判失败）");
        }
    }

    private void ResetStaleFilesLocked()
    {
        var directory = DirectoryPath!;
        // 清除上次运行的清单与当前档位旧报告，防止旧结果冒充本次结果。
        var manifest = Path.Combine(directory, "manifest.json");
        if (File.Exists(manifest)) File.Delete(manifest);
        foreach (var file in Directory.EnumerateFiles(directory, $"{Context.Scale}-*")) File.Delete(file);
        foreach (var file in Directory.EnumerateFiles(directory, "*.tmp")) File.Delete(file);
    }

    private void ProbeWritableLocked()
    {
        var probe = Path.Combine(DirectoryPath!, $".endurance-write-probe-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.WriteByte(0x20);
                stream.Flush(flushToDisk: true);
            }
        }
        finally
        {
            TryDelete(probe);
        }
    }

    private ScenarioState GetOrAddScenarioLocked(string testName)
    {
        if (string.IsNullOrWhiteSpace(testName)) throw new ArgumentException("场景名不能为空", nameof(testName));
        var state = _scenarios.FirstOrDefault(x => x.Name == testName);
        if (state is null)
        {
            state = new ScenarioState(testName);
            _scenarios.Add(state);
        }
        return state;
    }

    private EnduranceMetrics NormalizeMetadata(EnduranceMetrics metrics)
    {
        // 存储上下文由脚本/工作流显式创建时是本次归档的权威提交与运行号；环境变量默认值只在上下文未指定时兜底，
        // 避免同一进程里残留的 SCADA_ENDURANCE_COMMIT 把自检/子场景报告写成错误的提交号。
        var contextCommitValid = !string.IsNullOrWhiteSpace(Context.Commit) && !string.Equals(Context.Commit, "unknown", StringComparison.OrdinalIgnoreCase);
        var commit = contextCommitValid ? Context.Commit
            : !string.IsNullOrWhiteSpace(metrics.Commit) && !string.Equals(metrics.Commit, "unknown", StringComparison.OrdinalIgnoreCase) ? metrics.Commit : Context.Commit;
        var contextRunValid = !string.IsNullOrWhiteSpace(Context.RunId) && !string.Equals(Context.RunId, "local", StringComparison.Ordinal);
        var runId = contextRunValid ? Context.RunId
            : !string.IsNullOrWhiteSpace(metrics.RunId) && !string.Equals(metrics.RunId, "local", StringComparison.Ordinal) ? metrics.RunId : Context.RunId;
        return metrics with { Commit = commit, RunId = runId };
    }

    private string ComputeOverallLocked()
    {
        if (_scenarios.Any(s => s.Conclusion == EnduranceConclusion.Failed)) return EnduranceConclusion.Failed;
        if (_scenarios.Any(s => s.Conclusion == EnduranceConclusion.Aborted || (s.Started && s.FinishedAtUtc is null)))
            return EnduranceConclusion.Aborted;
        if (_scenarios.Any(s => s.Conclusion != EnduranceConclusion.Passed || !s.Complete)) return EnduranceConclusion.Incomplete;
        return EnduranceConclusion.Passed;
    }

    private void WriteManifestLocked()
    {
        var overall = ComputeOverallLocked();
        var terminal = _scenarios.All(s => s.Conclusion != EnduranceConclusion.Incomplete && s.FinishedAtUtc is not null);
        string? finishedAt = terminal && overall is EnduranceConclusion.Passed or EnduranceConclusion.Failed
            ? _scenarios.Max(s => s.FinishedAtUtc)
            : null;
        var commit = Context.Commit;
        var document = new ManifestDocument(
            SchemaVersion: 1,
            RunId: Context.RunId,
            CommitSha: commit,
            CommitShort: commit.Length > 12 ? commit[..12] : commit,
            RunAttempt: Context.RunAttempt,
            Ref: Context.Ref,
            Workflow: Context.Workflow,
            Scale: Context.Scale,
            ScaleName: Context.ScaleName,
            Mode: Context.Mode,
            IsAcceptance: Context.IsAcceptance,
            AcceptanceMode: Context.AcceptanceMode,
            AcceptanceLabel: Context.AcceptanceLabel,
            OverrideSummary: Context.OverrideSummary,
            PlannedDurationSeconds: Context.PlannedDurationSeconds,
            StandardDurationSeconds: Context.StandardDurationSeconds,
            FaultCycles: Context.FaultCycles,
            StartedAtUtc: Context.StartedAtUtc.ToString("O"),
            UpdatedAtUtc: DateTime.UtcNow.ToString("O"),
            FinishedAtUtc: finishedAt,
            ExpectedScenarios: Context.ExpectedScenarios.ToArray(),
            OverallConclusion: overall,
            Scenarios: _scenarios.Select(s => new ManifestScenario(
                Name: s.Name,
                State: !s.Started ? "Pending" : s.FinishedAtUtc is null ? "Running" : s.Conclusion == EnduranceConclusion.Aborted ? "Aborted" : "Finished",
                Conclusion: s.Conclusion,
                Complete: s.Complete,
                StartedAtUtc: s.StartedAtUtc,
                FinishedAtUtc: s.FinishedAtUtc,
                DurationSeconds: s.DurationSeconds,
                ReportJson: s.ReportJson,
                ReportMarkdown: s.ReportMarkdown,
                JsonSha256: s.JsonSha256,
                MarkdownSha256: s.MarkdownSha256,
                Error: s.Error)).ToArray(),
            Errors: _errors.ToArray());
        var json = JsonSerializer.Serialize(document, ManifestJsonOptions);
        WriteTextAtomic(Path.Combine(DirectoryPath!, "manifest.json"), json);
    }

    private static string BuildMarkdown(EnduranceMetrics metrics)
    {
        var markdown = new StringBuilder();
        markdown.AppendLine($"# {metrics.TestName}（{metrics.ScaleName} / {metrics.Scale}）");
        markdown.AppendLine();
        markdown.AppendLine($"- 测试结论：{metrics.Conclusion}");
        var integrity = metrics.Complete
            ? "完整（已执行完全部用例逻辑并完成验收断言）"
            : $"不完整（{CleanLine(metrics.AbortReason) ?? "测试中途退出或未完成断言"}；兜底指标不构成完整测试结果）";
        markdown.AppendLine($"- 完整性：{integrity}");
        markdown.AppendLine($"- 运行模式：{(metrics.OfficialAcceptance ? "Acceptance（正式验收）" : "Development（普通开发/调试，非正式验收）")}");
        markdown.AppendLine($"- 验收分类：{metrics.AcceptanceLabel}（official={metrics.OfficialAcceptance.ToString().ToLowerInvariant()}，mode={metrics.AcceptanceMode}）");
        if (!string.IsNullOrEmpty(metrics.OverrideSummary))
            markdown.AppendLine($"- 调试覆盖：{CleanLine(metrics.OverrideSummary)}");
        markdown.AppendLine($"- 提交编号：{CleanLine(metrics.Commit) ?? "unknown"}");
        markdown.AppendLine($"- 运行编号：{CleanLine(metrics.RunId) ?? "local"}");
        markdown.AppendLine($"- 测试档位：{metrics.ScaleName}（{metrics.Scale}），标准连续时长 {metrics.StandardDurationSeconds / 3600d:F1} h，本次计划时长 {metrics.PlannedDurationSeconds / 3600d:F1} h");
        markdown.AppendLine($"- 实际运行时长：{metrics.DurationSeconds:F1} s（{metrics.DurationSeconds / 3600d:F2} h）");
        markdown.AppendLine($"- 测试机器：{metrics.MachineName} — {metrics.MachineConfig}");
        markdown.AppendLine($"- CPU 平均：{metrics.CpuPercent:F2}%");
        markdown.AppendLine($"- 工作集：起始 {metrics.WorkingSetStartBytes / 1024d / 1024d:F1} MB，峰值 {metrics.WorkingSetPeakBytes / 1024d / 1024d:F1} MB，结束 {metrics.WorkingSetEndBytes / 1024d / 1024d:F1} MB");
        markdown.AppendLine($"- 稳态内存增长：{metrics.SteadyStateMemoryGrowthRatio * 100:F2}%（{metrics.SteadyStateMemoryWindow}）");
        markdown.AppendLine($"- 线程数：峰值 {metrics.PeakThreadCount}，结束 {metrics.EndThreadCount}，稳态增长 {metrics.SteadyStateThreadGrowthRatio * 100:F2}%（持续单调增长={metrics.SustainedThreadGrowth.ToString().ToLowerInvariant()}）");
        markdown.AppendLine($"- 文件句柄：峰值 {metrics.PeakHandleCount}，结束 {metrics.EndHandleCount}，稳态增长 {metrics.SteadyStateHandleGrowthRatio * 100:F2}%（持续单调增长={metrics.SustainedHandleGrowth.ToString().ToLowerInvariant()}）");
        markdown.AppendLine($"- 内存持续单调增长：{metrics.SustainedMemoryGrowth.ToString().ToLowerInvariant()}");
        markdown.AppendLine($"- 延迟指标：{metrics.Latencies.Count} 类（口径拆分见下表；总线延迟仅覆盖 RealtimeBus 发布→订阅消费，不等同于经过 SignalR/浏览器/渲染的页面延迟）");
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
        if (metrics.Latencies.Count > 0)
        {
            markdown.AppendLine();
            markdown.AppendLine("## 延迟指标（全周期 / 最近 5 分钟）");
            markdown.AppendLine();
            markdown.AppendLine("> 总线延迟 = RealtimeBus 发布→订阅端消费（不含 SignalR、浏览器与渲染）；页面延迟由真实浏览器用例单独测量并分列（推送延迟/渲染延迟/端到端延迟）。");
            markdown.AppendLine();
            markdown.AppendLine("| 指标 | 测量范围 | 目标 | 全周期 P50/P95/P99/最大 (ms) | 全周期样本（总/抽样） | 最近 5 分钟 P50/P95/P99/最大 (ms) | 最近 5 分钟样本 |");
            markdown.AppendLine("|---|---|---|---|---|---|---|");
            foreach (var latency in metrics.Latencies)
            {
                var full = latency.FullPeriod;
                var last5 = latency.Last5Minutes;
                var fullText = full.HasSamples
                    ? string.Create(CultureInfo.InvariantCulture, $"{full.P50Ms:F1} / {full.P95Ms:F1} / {full.P99Ms:F1} / {full.MaxMs:F1}")
                    : "--";
                var last5Text = last5.HasSamples
                    ? string.Create(CultureInfo.InvariantCulture, $"{last5.P50Ms:F1} / {last5.P95Ms:F1} / {last5.P99Ms:F1} / {last5.MaxMs:F1}")
                    : "--";
                markdown.AppendLine(string.Create(CultureInfo.InvariantCulture,
                    $"| {latency.Metric} | {latency.MeasurementScope} | {latency.Target} | {fullText} | {full.TotalSamples}/{full.SampledSamples} | {last5Text} | {last5.TotalSamples} |"));
            }
            var trendRows = new List<LatencyHourBucket>();
            var trendMetrics = new List<LatencyMetricReport>();
            foreach (var latency in metrics.Latencies)
            {
                foreach (var bucket in latency.HourlyTrend)
                {
                    trendRows.Add(bucket);
                    trendMetrics.Add(latency);
                }
            }
            if (trendRows.Count > 0)
            {
                markdown.AppendLine();
                markdown.AppendLine("## 每小时延迟趋势");
                markdown.AppendLine();
                markdown.AppendLine("| 指标 | 小时 | 时间段 (s) | 样本数 | P50 (ms) | P95 (ms) | P99 (ms) | 最大 (ms) |");
                markdown.AppendLine("|---|---|---|---|---|---|---|---|");
                for (var i = 0; i < trendRows.Count; i++)
                {
                    var bucket = trendRows[i];
                    markdown.AppendLine(string.Create(CultureInfo.InvariantCulture,
                        $"| {trendMetrics[i].Metric} | 第 {bucket.HourIndex + 1} 小时 | {bucket.StartSeconds:F0}–{bucket.EndSeconds:F0} | {bucket.TotalSamples} | {bucket.P50Ms:F1} | {bucket.P95Ms:F1} | {bucket.P99Ms:F1} | {bucket.MaxMs:F1} |"));
                }
            }
        }
        return markdown.ToString();

        static string? CleanLine(string? value) =>
            string.IsNullOrWhiteSpace(value) ? null : value.Replace('\r', ' ').Replace('\n', ' ').Trim();
    }

    private static void WritePairAtomic(string jsonPath, string json, string markdownPath, string markdown)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(jsonPath)!);
        var jsonTemp = TempPath(jsonPath);
        var markdownTemp = TempPath(markdownPath);
        try
        {
            WriteTempFile(jsonTemp, json);
            WriteTempFile(markdownTemp, markdown);
            File.Move(jsonTemp, jsonPath, overwrite: true);
            File.Move(markdownTemp, markdownPath, overwrite: true);
        }
        catch
        {
            TryDelete(jsonTemp);
            TryDelete(markdownTemp);
            throw;
        }
    }

    private static void WriteTextAtomic(string path, string content)
    {
        var temp = TempPath(path);
        try
        {
            WriteTempFile(temp, content);
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    private static string TempPath(string path) =>
        Path.Combine(Path.GetDirectoryName(path)!, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");

    private static void WriteTempFile(string tempPath, string content)
    {
        var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content);
        using var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush(flushToDisk: true);
    }

    private static string Sha256Hex(string content)
    {
        var hash = SHA256.HashData(new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static string FileName(string scale, string testName, string extension) => $"{scale}-{testName}{extension}";

    private sealed class ScenarioState(string name)
    {
        public string Name { get; } = name;
        public string Conclusion { get; set; } = EnduranceConclusion.Incomplete;
        public bool Complete { get; set; }
        public bool Started { get; set; }
        public string? StartedAtUtc { get; set; }
        public string? FinishedAtUtc { get; set; }
        public double? DurationSeconds { get; set; }
        public string? ReportJson { get; set; }
        public string? ReportMarkdown { get; set; }
        public string? JsonSha256 { get; set; }
        public string? MarkdownSha256 { get; set; }
        public string? Error { get; set; }
    }

    private sealed record ManifestDocument(
        int SchemaVersion,
        string RunId,
        string CommitSha,
        string CommitShort,
        string RunAttempt,
        string Ref,
        string Workflow,
        string Scale,
        string ScaleName,
        string Mode,
        bool IsAcceptance,
        string AcceptanceMode,
        string AcceptanceLabel,
        string OverrideSummary,
        double PlannedDurationSeconds,
        double StandardDurationSeconds,
        int FaultCycles,
        string StartedAtUtc,
        string UpdatedAtUtc,
        string? FinishedAtUtc,
        IReadOnlyList<string> ExpectedScenarios,
        string OverallConclusion,
        IReadOnlyList<ManifestScenario> Scenarios,
        IReadOnlyList<string> Errors);

    private sealed record ManifestScenario(
        string Name,
        string State,
        string Conclusion,
        bool Complete,
        string? StartedAtUtc,
        string? FinishedAtUtc,
        double? DurationSeconds,
        string? ReportJson,
        string? ReportMarkdown,
        string? JsonSha256,
        string? MarkdownSha256,
        string? Error);
}
