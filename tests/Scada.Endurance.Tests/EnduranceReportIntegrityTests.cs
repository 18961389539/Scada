using System.Text.Json;
using Xunit.Sdk;

namespace Scada.Endurance.Tests;

/// <summary>
/// 报告完整性校验的自测：独立结论、manifest.json、缺少场景不通过、原子写入、
/// 正式验收报告目录不可写即失败、报告失败不覆盖原始测试异常、中断兜底指标不得被当作完整结果。
/// </summary>
public sealed class EnduranceReportIntegrityTests
{
    private const string TestCommit = "0123456789abcdef0123456789abcdef01234567";
    private const string ScenarioA = "ScenarioA";
    private const string ScenarioB = "ScenarioB";

    [Fact]
    public void ScenarioCatalogListsAllSixteenFormalEnduranceScenarios()
    {
        var names = EnduranceScenarioCatalog.RequiredScenarioNames;
        Assert.Equal(16, names.Count);
        Assert.Equal(names.Count, names.Distinct(StringComparer.Ordinal).Count());
        Assert.Contains(nameof(LongRunningAcquisitionTests.ContinuousAcquisitionStaysStableWithNoLossAndBoundedResources), names);
        Assert.Contains("RestartRecoversPersistedLeaseAndReleasesExactlyOnce", names);
        Assert.Contains(nameof(PowerLossFaultTests.PlcPowerLossIsolatesFaultyDeviceWhileOtherDevicesContinue), names);
        Assert.Contains(nameof(StorageFaultTests.HistoryDatabaseLockSpoolsUntilUnlocked), names);
        Assert.Contains(nameof(StorageFaultTests.DiskFullRaisesAlarmAndDegradesInControlledFashion), names);
        Assert.Contains(nameof(AlarmFloodEnduranceTests.ThousandAlarmsWithinTenSeconds_AreAllTraceableAndSurviveFloodAnalysis), names);
        Assert.Contains(nameof(BackupEnduranceTests.BackupAndRestoreStayVerifiableDuringContinuousHistoryWrites), names);
        Assert.Contains(nameof(HaHeartbeatEnduranceTests.HeartbeatLeasePreventsDualPrimaryAcrossRepeatedFailovers), names);
    }

    [Fact]
    public void AcceptanceReport_WritesAtomicFilesAndPassedManifest()
    {
        using var temp = new TempDir("scada-endurance-report-");
        var store = CreateStore(temp.Path, acceptance: true, ScenarioA);
        var profile = EnduranceProfile.Create(EnduranceScale.Small);

        using (var monitor = new EnduranceMonitor(ScenarioA, profile, store))
        {
            var metrics = monitor.FinishAndAssert(requireLatency: false);
            Assert.Equal(EnduranceConclusion.Passed, metrics.Conclusion);
            Assert.True(metrics.Complete);
        }

        Assert.True(File.Exists(Path.Combine(temp.Path, "manifest.json")));
        Assert.Empty(Directory.GetFiles(temp.Path, "*.tmp"));
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(temp.Path, "manifest.json")));
        var root = manifest.RootElement;
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("Acceptance", root.GetProperty("mode").GetString());
        Assert.True(root.GetProperty("isAcceptance").GetBoolean());
        Assert.Equal(TestCommit, root.GetProperty("commitSha").GetString());
        Assert.Equal("Passed", root.GetProperty("overallConclusion").GetString());
        var scenario = root.GetProperty("scenarios")[0];
        Assert.Equal("Passed", scenario.GetProperty("conclusion").GetString());
        Assert.True(scenario.GetProperty("complete").GetBoolean());
        var jsonName = scenario.GetProperty("reportJson").GetString()!;
        var mdName = scenario.GetProperty("reportMarkdown").GetString()!;
        Assert.Equal("Small-ScenarioA.json", jsonName);
        Assert.Equal("Small-ScenarioA.md", mdName);
        Assert.True(File.Exists(Path.Combine(temp.Path, jsonName)));
        Assert.True(File.Exists(Path.Combine(temp.Path, mdName)));

        using var report = JsonDocument.Parse(File.ReadAllText(Path.Combine(temp.Path, jsonName)));
        Assert.Equal("Passed", report.RootElement.GetProperty("Conclusion").GetString());
        Assert.True(report.RootElement.GetProperty("Complete").GetBoolean());
        Assert.Equal(TestCommit, report.RootElement.GetProperty("Commit").GetString());
        Assert.Contains("- 测试结论：Passed", File.ReadAllText(Path.Combine(temp.Path, mdName)));
    }

    [Fact]
    public void AcceptanceReport_UnwritableDirectory_FailsAcceptanceAtStart()
    {
        using var temp = new TempDir("scada-endurance-report-");
        var blocked = Path.Combine(temp.Path, "reports");
        File.WriteAllText(blocked, "not a directory");
        var store = CreateStore(blocked, acceptance: true, ScenarioA);
        var profile = EnduranceProfile.Create(EnduranceScale.Small);

        var error = Assert.Throws<InvalidOperationException>(() => new EnduranceMonitor(ScenarioA, profile, store));
        Assert.Contains("报告目录不可写", error.Message);
    }

    [Fact]
    public void AcceptanceReport_WriteFailure_DoesNotOverwriteOriginalGateFailure()
    {
        using var temp = new TempDir("scada-endurance-report-");
        var reportDir = Path.Combine(temp.Path, "reports");
        var store = CreateStore(reportDir, acceptance: true, ScenarioA);
        var profile = EnduranceProfile.Create(EnduranceScale.Small);
        using var monitor = new EnduranceMonitor(ScenarioA, profile, store);

        // 用例开始后破坏报告目录：后续报告写入必然失败。
        Directory.Delete(reportDir, recursive: true);
        File.WriteAllText(reportDir, "blocked");

        var error = Assert.Throws<XunitException>(() =>
            monitor.FinishAndAssert(unexpectedDataLoss: 0, duplicateControl: 1, requireLatency: false));
        Assert.Contains("非预期重复控制", error.Message);
        Assert.Contains("正式验收报告生成失败", error.Message);
        Assert.Contains("报告写入失败", error.Message);
    }

    [Fact]
    public void AbortedRun_FallbackMetricsAreMarkedAbortedAndNotComplete()
    {
        using var temp = new TempDir("scada-endurance-report-");
        var store = CreateStore(temp.Path, acceptance: true, ScenarioA);
        var profile = EnduranceProfile.Create(EnduranceScale.Small);

        using (var monitor = new EnduranceMonitor(ScenarioA, profile, store))
        {
            // 模拟断言失败/异常中途退出：不调用 FinishAndAssert，由 Dispose 生成兜底快照。
        }

        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(temp.Path, "manifest.json")));
        var root = manifest.RootElement;
        Assert.Equal("Aborted", root.GetProperty("overallConclusion").GetString());
        var scenario = root.GetProperty("scenarios")[0];
        Assert.Equal("Aborted", scenario.GetProperty("conclusion").GetString());
        Assert.False(scenario.GetProperty("complete").GetBoolean());
        Assert.Equal("Aborted", scenario.GetProperty("state").GetString());

        var jsonPath = Path.Combine(temp.Path, scenario.GetProperty("reportJson").GetString()!);
        var mdPath = Path.Combine(temp.Path, scenario.GetProperty("reportMarkdown").GetString()!);
        using var report = JsonDocument.Parse(File.ReadAllText(jsonPath));
        Assert.Equal("Aborted", report.RootElement.GetProperty("Conclusion").GetString());
        Assert.False(report.RootElement.GetProperty("Complete").GetBoolean());
        Assert.True(report.RootElement.GetProperty("Interrupted").GetBoolean());
        Assert.Contains(report.RootElement.GetProperty("Gates").EnumerateArray(),
            gate => gate.GetProperty("Name").GetString() == "场景完整执行" && !gate.GetProperty("Passed").GetBoolean());
        var markdown = File.ReadAllText(mdPath);
        Assert.Contains("- 测试结论：Aborted", markdown);
        Assert.Contains("兜底指标不构成完整测试结果", markdown);
    }

    [Fact]
    public void MissingRequiredScenario_LeavesOverallConclusionIncomplete()
    {
        using var temp = new TempDir("scada-endurance-report-");
        var store = CreateStore(temp.Path, acceptance: true, ScenarioA, ScenarioB);
        var profile = EnduranceProfile.Create(EnduranceScale.Small);

        using (var monitor = new EnduranceMonitor(ScenarioA, profile, store))
        {
            monitor.FinishAndAssert(requireLatency: false);
        }

        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(temp.Path, "manifest.json")));
        var root = manifest.RootElement;
        Assert.Equal("Incomplete", root.GetProperty("overallConclusion").GetString());
        var scenarios = root.GetProperty("scenarios").EnumerateArray().ToArray();
        Assert.Equal("Passed", scenarios.Single(x => x.GetProperty("name").GetString() == ScenarioA).GetProperty("conclusion").GetString());
        var missing = scenarios.Single(x => x.GetProperty("name").GetString() == ScenarioB);
        Assert.Equal("Incomplete", missing.GetProperty("conclusion").GetString());
        Assert.Equal("Pending", missing.GetProperty("state").GetString());
    }

    [Fact]
    public void AllExpectedScenariosPassed_OverallConclusionPassedAndManifestFinalized()
    {
        using var temp = new TempDir("scada-endurance-report-");
        var store = CreateStore(temp.Path, acceptance: true, ScenarioA, ScenarioB);
        var profile = EnduranceProfile.Create(EnduranceScale.Small);

        foreach (var scenario in new[] { ScenarioA, ScenarioB })
        {
            using var monitor = new EnduranceMonitor(scenario, profile, store);
            var metrics = monitor.FinishAndAssert(requireLatency: false);
            Assert.Equal(EnduranceConclusion.Passed, metrics.Conclusion);
        }

        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(temp.Path, "manifest.json")));
        var root = manifest.RootElement;
        Assert.Equal("Passed", root.GetProperty("overallConclusion").GetString());
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("finishedAtUtc").GetString()));
        var scenarios = root.GetProperty("scenarios").EnumerateArray().ToArray();
        Assert.Equal(2, scenarios.Length);
        Assert.All(scenarios, scenario =>
        {
            Assert.Equal("Passed", scenario.GetProperty("conclusion").GetString());
            Assert.True(scenario.GetProperty("complete").GetBoolean());
            Assert.Equal("Finished", scenario.GetProperty("state").GetString());
            Assert.True(File.Exists(Path.Combine(temp.Path, scenario.GetProperty("reportJson").GetString()!)));
            Assert.True(File.Exists(Path.Combine(temp.Path, scenario.GetProperty("reportMarkdown").GetString()!)));
        });
    }

    [Fact]
    public void DevelopmentRun_UnwritableDirectory_DoesNotChangeTestOutcome()
    {
        using var temp = new TempDir("scada-endurance-report-");
        var blocked = Path.Combine(temp.Path, "reports");
        File.WriteAllText(blocked, "not a directory");
        var store = CreateStore(blocked, acceptance: false, ScenarioA);
        var profile = EnduranceProfile.Create(EnduranceScale.Regression);

        using var monitor = new EnduranceMonitor(ScenarioA, profile, store);
        var metrics = monitor.FinishAndAssert(requireLatency: false);
        Assert.Equal(EnduranceConclusion.Passed, metrics.Conclusion);
        Assert.True(metrics.Complete);
    }

    private static EnduranceReportStore CreateStore(string reportDirectory, bool acceptance, params string[] scenarios) =>
        new(new EnduranceReportContext
        {
            ReportDirectory = reportDirectory,
            IsAcceptance = acceptance,
            Commit = TestCommit,
            RunId = "test-run",
            Scale = "Small",
            ScaleName = "小型",
            PlannedDurationSeconds = 8 * 3600,
            StandardDurationSeconds = 8 * 3600,
            FaultCycles = 12,
            AcceptanceMode = acceptance ? "official" : "debug",
            AcceptanceLabel = acceptance ? "正式验收" : "调试运行（非正式验收）",
            ExpectedScenarios = scenarios
        });
}
