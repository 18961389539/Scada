using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Scada.Desktop.Configuration;
using Scada.Desktop.Runtime;
using Xunit;

namespace Scada.Desktop.Tests;

public class DesktopFaultPackageTests
{
    private static readonly DateTime Now = new(2026, 12, 20, 9, 30, 0, DateTimeKind.Utc);

    private static string TempRoot() => Path.Combine(Path.GetTempPath(), "scada-desktop-fault-" + Guid.NewGuid().ToString("N"));

    private static DesktopSettings Settings() => new()
    {
        ServerUrl = "http://standby.local:5080",
        UserName = "kiosk01",
        ClientId = "11111111-2222-3333-4444-555555555555",
        PasswordCipher = "DPAPI-CIPHER-MUST-NOT-LEAK",
        ConfigScope = "machine",
        Target = new DesktopTarget { Kind = "screen", ScreenId = 7, TargetName = "总览" }
    };

    private static void SeedRuntimeStatus(DesktopPaths paths)
    {
        DesktopRuntimeStatusStore.Update(paths.RuntimeStatusFile, status =>
        {
            status.WebView2Version = "131.0.2903.86";
            status.EffectiveServerUrl = "http://primary.local:5080";
            status.SiteName = "一号站";
            status.FailureCode = FailureCodes.PageRecoveryFailed;
            status.FailureReason = "页面心跳连续 2 次超时";
            status.Stability = new StabilitySnapshot
            {
                StartedUtc = Now.AddHours(-30),
                UptimeSeconds = 30 * 3600,
                UnhandledExceptionCount = 1,
                RendererFailures = 2,
                PageProcessFailures = 2,
                RecoveryAttempts = 2,
                RecoverySucceeded = 1,
                RecoveryFailed = 1,
                DegradedCount = 1,
                IsDegraded = true,
                PageHeartbeatTimeouts = 3,
                PageSwitches = 1000,
                NetworkOutages = 2,
                IsNetworkOnline = true,
                LastNetworkOutageSeconds = 12,
                RecoveryBlockedSubmissions = 1,
                RecentEvents =
                [
                    new StabilityEventRecord { AtUtc = Now.AddMinutes(-5), Kind = StabilityEventKinds.Degraded, Detail = "RenderProcessExited", Attempt = 3 }
                ]
            };
            status.Resources = new ResourceMetricsSnapshot
            {
                SampleCount = 30,
                BaselineWorkingSetBytes = 190L * 1024 * 1024,
                SteadyStateGrowthRatio = 0.03,
                SteadyStateGrowthOk = true,
                PageSwitchLinearGrowth = false,
                TrendMessage = "稳态内存增长 3.0%（阈值 10%）",
                Latest = new ResourceSample
                {
                    AtUtc = Now.AddMinutes(-1),
                    ClientWorkingSetBytes = 195L * 1024 * 1024,
                    ClientPrivateBytes = 150L * 1024 * 1024,
                    ClientHandleCount = 912,
                    ClientThreadCount = 26,
                    WebViewProcessCount = 5,
                    RendererProcessCount = 1,
                    GpuProcessCount = 1,
                    GpuWorkingSetBytes = 70L * 1024 * 1024,
                    GpuHandleCount = 430
                }
            };
        }, Now);
    }

    [Fact]
    public void ExportCreatesZipWithManifestSummaryStabilityStatusAndBoundedRecentLogs()
    {
        var root = TempRoot();
        try
        {
            var paths = new DesktopPaths(Path.Combine(root, "user"), Path.Combine(root, "machine"));
            paths.EnsureCreated();
            SeedRuntimeStatus(paths);
            Directory.CreateDirectory(paths.LogsDirectory);

            // 7 个桌面日志：只打包最近 5 个；另外写入非桌面日志不应被打包。
            for (var i = 1; i <= 7; i++)
            {
                var file = Path.Combine(paths.LogsDirectory, $"desktop-{i}.log");
                File.WriteAllText(file, $"log-{i}-content", Encoding.UTF8);
                File.SetLastWriteTimeUtc(file, Now.AddMinutes(-10 + i));
            }
            File.WriteAllText(Path.Combine(paths.LogsDirectory, "other.log"), "not-a-desktop-log", Encoding.UTF8);
            var bigFile = Path.Combine(paths.LogsDirectory, "desktop-big.log");
            var bigContent = new string('A', DesktopFaultPackage.MaxLogBytesPerFile + 2048) + "TAIL-MARKER";
            File.WriteAllText(bigFile, bigContent, Encoding.UTF8);
            File.SetLastWriteTimeUtc(bigFile, Now);

            var manifest = DesktopDiagnostics.Capture(paths, Settings(),
                webView: new WebViewRuntimeInfo(true, "131.0.2903.86", null, null), utcNow: Now);
            var path = DesktopFaultPackage.Export(paths, manifest, Now);

            Assert.True(File.Exists(path));
            Assert.Equal(Path.Combine(paths.DiagnosticsDirectory, "desktop-fault-20261220-093000.zip"), path);
            Assert.Contains("稳定性：", DesktopDiagnostics.FormatSummary(manifest));
            Assert.Contains("资源：", DesktopDiagnostics.FormatSummary(manifest));
            Assert.Contains(DesktopRemediation.PageRecoveryFailedAdvice, manifest.Advice);

            using var zip = ZipFile.OpenRead(path);
            var names = zip.Entries.Select(entry => entry.FullName).ToList();
            Assert.Contains("diagnostics.json", names);
            Assert.Contains("summary.txt", names);
            Assert.Contains("stability.json", names);
            Assert.Contains("runtime-status.json", names);
            Assert.Contains("logs/desktop-big.log", names);
            Assert.Contains("logs/desktop-4.log", names);
            Assert.Contains("logs/desktop-7.log", names);
            Assert.DoesNotContain("logs/desktop-1.log", names);
            Assert.DoesNotContain("logs/desktop-2.log", names);
            Assert.DoesNotContain("logs/desktop-3.log", names);
            Assert.DoesNotContain("logs/other.log", names);

            var diagnosticsText = ReadEntry(zip, "diagnostics.json");
            var diagnostics = JsonSerializer.Deserialize<DesktopDiagnosticsManifest>(diagnosticsText, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            Assert.NotNull(diagnostics);
            Assert.Equal(1, diagnostics!.Stability!.UnhandledExceptionCount);
            Assert.Equal(1000, diagnostics.Stability.PageSwitches);
            Assert.True(diagnostics.Stability.IsDegraded);
            Assert.Equal(0.03, diagnostics.Resources!.SteadyStateGrowthRatio);
            Assert.Equal(912, diagnostics.Resources.Latest!.ClientHandleCount);
            Assert.Equal(70L * 1024 * 1024, diagnostics.Resources.Latest.GpuWorkingSetBytes);

            var summary = ReadEntry(zip, "summary.txt");
            Assert.Contains("已运行 30 小时 0 分", summary);
            Assert.Contains("未处理异常 1 次", summary);
            Assert.Contains("降级 1 次", summary);
            Assert.Contains("画面切换 1000 次", summary);
            Assert.Contains("GPU 1 个 / 70.0 MB / 句柄 430", summary);

            var stabilityText = ReadEntry(zip, "stability.json");
            Assert.Contains("\"recoveryBlockedSubmissions\": 1", stabilityText);
            Assert.Contains("\"steadyStateGrowthRatio\": 0.03", stabilityText);

            var statusText = ReadEntry(zip, "runtime-status.json");
            Assert.Contains("http://primary.local:5080", statusText);

            var bigEntry = zip.GetEntry("logs/desktop-big.log")!;
            Assert.True(bigEntry.Length <= DesktopFaultPackage.MaxLogBytesPerFile + 256);
            var bigText = ReadEntry(zip, "logs/desktop-big.log");
            Assert.Contains("TAIL-MARKER", bigText);
            Assert.Contains("截断", bigText);

            var allText = string.Join("\n", new[] { "diagnostics.json", "summary.txt", "stability.json", "runtime-status.json" }.Select(name => ReadEntry(zip, name)));
            Assert.DoesNotContain("DPAPI-CIPHER-MUST-NOT-LEAK", allText);
            Assert.DoesNotContain("passwordCipher", allText, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("\"token\"", allText, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("session", allText, StringComparison.OrdinalIgnoreCase);

            // 同一秒再次导出不覆盖旧诊断包，而是追加序号。
            var second = DesktopFaultPackage.Export(paths, manifest, Now);
            Assert.Equal(Path.Combine(paths.DiagnosticsDirectory, "desktop-fault-20261220-093000-1.zip"), second);
            Assert.True(File.Exists(second));
            Assert.Empty(Directory.EnumerateFiles(paths.DiagnosticsDirectory, "*.tmp-*"));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ExportToFileWritesZipAtExplicitPathEvenWithoutRuntimeStatus()
    {
        var root = TempRoot();
        try
        {
            var paths = new DesktopPaths(Path.Combine(root, "user"), Path.Combine(root, "machine"));
            paths.EnsureCreated();
            var manifest = DesktopDiagnostics.Capture(paths, Settings(),
                webView: new WebViewRuntimeInfo(true, "131.0.2903.86", null, null), utcNow: Now);
            var target = Path.Combine(root, "out", "fault-package.zip");

            DesktopFaultPackage.ExportToFile(target, paths, manifest, Now);

            Assert.True(File.Exists(target));
            using var zip = ZipFile.OpenRead(target);
            var names = zip.Entries.Select(entry => entry.FullName).ToList();
            Assert.Contains("diagnostics.json", names);
            Assert.Contains("summary.txt", names);
            Assert.Contains("stability.json", names);
            Assert.DoesNotContain("runtime-status.json", names);
            Assert.DoesNotContain(names, name => name.StartsWith("logs/", StringComparison.Ordinal));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void DiagnosticsCommandRecognisesAndExportsFaultPackage()
    {
        var root = TempRoot();
        var originalOut = Console.Out;
        try
        {
            var paths = new DesktopPaths(Path.Combine(root, "user"), Path.Combine(root, "machine"));
            paths.EnsureCreated();
            SeedRuntimeStatus(paths);
            var outDir = Path.Combine(root, "exports");
            Directory.CreateDirectory(outDir);

            Assert.True(DiagnosticsCommand.IsRequested(["--export-fault-package"]));
            Assert.True(DiagnosticsCommand.IsFaultPackageRequested(["--export-fault-package", "--output", outDir]));
            Assert.False(DiagnosticsCommand.IsFaultPackageRequested(["--export-diagnostics"]));
            Assert.False(DiagnosticsCommand.IsRequested(["--help"]));

            using var writer = new StringWriter();
            Console.SetOut(writer);
            var exit = DiagnosticsCommand.Run(["--export-fault-package", "--output", outDir + Path.DirectorySeparatorChar], paths);
            Assert.Equal(0, exit);

            var zipPath = Directory.GetFiles(outDir, "desktop-fault-*.zip").Single();
            using (var zip = ZipFile.OpenRead(zipPath))
                Assert.Contains("diagnostics.json", zip.Entries.Select(entry => entry.FullName));

            var explicitFile = Path.Combine(root, "explicit", "fault.zip");
            Assert.Equal(0, DiagnosticsCommand.Run(["--export-fault-package", "--output=" + explicitFile], paths));
            Assert.True(File.Exists(explicitFile));

            var output = writer.ToString();
            Assert.Contains("已运行 30 小时 0 分", output);
        }
        finally
        {
            Console.SetOut(originalOut);
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void RecordUnhandledExceptionPersistsIncrementedCountAndEventWithoutBreakingStatus()
    {
        var root = TempRoot();
        try
        {
            var paths = new DesktopPaths(Path.Combine(root, "user"), Path.Combine(root, "machine"));
            paths.EnsureCreated();
            DesktopRuntimeStatusStore.Update(paths.RuntimeStatusFile, status => status.EffectiveServerUrl = "http://primary.local:5080");

            DesktopStabilityLedger.RecordUnhandledException(paths, "界面线程：InvalidOperationException：boom", Now);
            DesktopStabilityLedger.RecordUnhandledException(paths, "进程：NullReferenceException：x", Now.AddSeconds(5));

            var status = DesktopRuntimeStatusStore.Load(paths.RuntimeStatusFile);
            Assert.Equal("http://primary.local:5080", status.EffectiveServerUrl);
            Assert.NotNull(status.Stability);
            Assert.Equal(2, status.Stability!.UnhandledExceptionCount);
            Assert.Equal(2, status.Stability.RecentEvents.Count);
            Assert.All(status.Stability.RecentEvents, item => Assert.Equal(StabilityEventKinds.UnhandledException, item.Kind));
            Assert.Contains("InvalidOperationException", status.Stability.RecentEvents[0].Detail);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static string ReadEntry(ZipArchive zip, string name)
    {
        var entry = zip.GetEntry(name) ?? throw new InvalidOperationException("missing zip entry: " + name);
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }
}