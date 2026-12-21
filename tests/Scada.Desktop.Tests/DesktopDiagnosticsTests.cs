using System.Text.Json;
using Scada.Desktop.Configuration;
using Scada.Desktop.Runtime;

namespace Scada.Desktop.Tests;

public sealed class DesktopDiagnosticsTests
{
    [Fact]
    public void RuntimeStatusStoreRoundTripsAndKeepsOnlyRecentHeartbeats()
    {
        var root = TempRoot();
        try
        {
            var path = Path.Combine(root, "runtime-status.json");
            for (var i = 0; i < 7; i++)
            {
                var ok = i % 2 == 0;
                var at = new DateTime(2026, 12, 20, 8, 0, i, DateTimeKind.Utc);
                DesktopRuntimeStatusStore.Update(path, status => DesktopRuntimeStatusStore.AppendHeartbeat(
                    status, at, ok, ok ? "Primary" : "Standby", ok ? null : "心跳失败-" + i), at);
            }

            var status = DesktopRuntimeStatusStore.Load(path);
            Assert.Equal(5, status.RecentHeartbeats.Count);
            Assert.Equal(new DateTime(2026, 12, 20, 8, 0, 2, DateTimeKind.Utc), status.RecentHeartbeats[0].AtUtc);
            Assert.Equal(new DateTime(2026, 12, 20, 8, 0, 6, DateTimeKind.Utc), status.RecentHeartbeats[^1].AtUtc);
            Assert.True(status.LastHeartbeatOk);
            Assert.Null(status.LastHeartbeatError);
            Assert.Equal(6, status.LastHeartbeatSuccessUtc!.Value.Second);

            File.WriteAllText(path, "{broken");
            var fallback = DesktopRuntimeStatusStore.Load(path);
            Assert.Null(fallback.LastHeartbeatOk);
            Assert.Empty(fallback.RecentHeartbeats);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CaptureListsClientWebViewSiteRoleHeartbeatAndFailureAdviceWithoutSecrets()
    {
        var root = TempRoot();
        try
        {
            var paths = new DesktopPaths(Path.Combine(root, "user"), Path.Combine(root, "machine"));
            paths.EnsureCreated();
            File.WriteAllText(paths.UserInstallManifestFile,
                """{"version":"2.3.0","scope":"CurrentUser","installRoot":"C:\\Apps\\Scada","managedAutostart":"none"}""");
            var now = new DateTime(2026, 12, 20, 9, 30, 0, DateTimeKind.Utc);
            DesktopRuntimeStatusStore.Update(paths.RuntimeStatusFile, status =>
            {
                status.WebView2Version = "131.0.2903.86";
                status.EffectiveServerUrl = "http://primary.local:5080";
                status.SiteName = "一号站";
                status.HaNode = "node-a";
                status.HaRole = "Primary";
                status.HeartbeatIntervalSeconds = 30;
                DesktopRuntimeStatusStore.AppendHeartbeat(status, now.AddMinutes(-1), true, "Primary", null);
                status.Policy = new DesktopPolicySnapshot { MinimumVersion = "1.0.0", LatestVersion = "1.2.0", UpdateAvailable = true };
                status.FailureCode = FailureCodes.HaFailoverFailed;
                status.FailureReason = "主机拒绝连接";
            });
            var settings = new DesktopSettings
            {
                ServerUrl = "http://standby.local:5080",
                UserName = "kiosk01",
                ClientId = "11111111-2222-3333-4444-555555555555",
                PasswordCipher = "DPAPI-CIPHER-MUST-NOT-LEAK",
                ConfigScope = "machine",
                Target = new DesktopTarget { Kind = "screen", ScreenId = 7, TargetName = "总览" }
            };

            var manifest = DesktopDiagnostics.Capture(paths, settings,
                webView: new WebViewRuntimeInfo(true, "131.0.2903.86", null, null),
                environment: new DesktopDiagnosticsEnvironment
                {
                    MachineName = "PC-1",
                    WindowsUser = "operator",
                    IsElevated = false,
                    OsVersion = "Windows 11",
                    ProcessPath = @"C:\Apps\Scada\Scada.Desktop.exe"
                },
                utcNow: now);

            Assert.Equal(now, manifest.GeneratedAtUtc);
            Assert.Equal("kiosk01", manifest.Client.UserName);
            Assert.Equal("PC-1", manifest.Client.MachineName);
            Assert.True(manifest.Client.IsStandardUser);
            Assert.Equal("screen", manifest.Client.TargetKind);
            Assert.Equal(7, manifest.Client.TargetId);
            Assert.Equal("总览", manifest.Client.TargetName);
            Assert.Equal("2.3.0", manifest.Client.InstallVersion);
            Assert.Equal("CurrentUser", manifest.Client.InstallScope);
            Assert.Equal("131.0.2903.86", manifest.WebView2.Version);
            Assert.True(manifest.WebView2.Available);
            Assert.Equal("http://standby.local:5080", manifest.Server.ConfiguredUrl);
            Assert.Equal("http://primary.local:5080", manifest.Server.EffectiveUrl);
            Assert.Equal("一号站", manifest.Server.SiteName);
            Assert.Equal("node-a", manifest.Server.HaNode);
            Assert.Contains("主机", manifest.Server.RoleLabel);
            Assert.Equal(30, manifest.Heartbeat.IntervalSeconds);
            Assert.True(manifest.Heartbeat.Ok);
            Assert.Single(manifest.Heartbeat.Recent);
            Assert.Equal("1.2.0", manifest.Heartbeat.Policy!.LatestVersion);
            Assert.Equal(FailureCodes.HaFailoverFailed, manifest.Failure.Code);
            Assert.Equal("主机拒绝连接", manifest.Failure.Reason);
            Assert.Contains("主机", manifest.Failure.Advice);
            Assert.Contains(manifest.Advice, item => item.Contains("主机"));

            var json = JsonSerializer.Serialize(manifest, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            Assert.DoesNotContain("DPAPI-CIPHER-MUST-NOT-LEAK", json);
            Assert.DoesNotContain("passwordCipher", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("\"token\"", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("session", json, StringComparison.OrdinalIgnoreCase);

            var summary = DesktopDiagnostics.FormatSummary(manifest);
            Assert.Contains("kiosk01", summary);
            Assert.Contains("operator@PC-1", summary);
            Assert.Contains("标准用户", summary);
            Assert.Contains("一号站", summary);
            Assert.Contains("主机", summary);
            Assert.Contains("主机拒绝连接", summary);
            Assert.Contains("处理建议", summary);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CaptureFallsBackToMissingWebViewConfigAndAdvice()
    {
        var root = TempRoot();
        try
        {
            var paths = new DesktopPaths(Path.Combine(root, "user"), Path.Combine(root, "machine"));
            paths.EnsureCreated();
            var missing = DesktopDiagnostics.Capture(paths, null, loadError: "尚未配置桌面客户端",
                webView: new WebViewRuntimeInfo(false, null, "Runtime 未安装", null),
                environment: new DesktopDiagnosticsEnvironment(),
                utcNow: new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc));

            Assert.Equal(FailureCodes.WebViewMissing, missing.Failure.Code);
            Assert.Equal("Runtime 未安装", missing.Failure.Reason);
            Assert.Contains("每用户安装", missing.Failure.Advice);
            Assert.Contains(WebViewRuntimeCheck.DownloadUrl, missing.Failure.Advice);

            var noWebView = DesktopDiagnostics.Capture(paths, null, loadError: "尚未配置桌面客户端",
                webView: new WebViewRuntimeInfo(true, "131.0.0.0", null, null),
                environment: new DesktopDiagnosticsEnvironment(),
                utcNow: new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc));
            Assert.Equal(FailureCodes.ConfigInvalid, noWebView.Failure.Code);
            Assert.Equal("尚未配置桌面客户端", noWebView.Failure.Reason);
            Assert.Contains("设置", noWebView.Failure.Advice);

            var launch = DesktopDiagnostics.Capture(paths, new DesktopSettings(),
                webView: new WebViewRuntimeInfo(true, "131.0.0.0", null, null),
                environment: new DesktopDiagnosticsEnvironment(),
                utcNow: new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc));
            Assert.Null(launch.Failure.Code);
            Assert.Null(launch.Failure.Reason);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ExportWritesTimestampedJsonWithoutOverwriting()
    {
        var root = TempRoot();
        try
        {
            var manifest = new DesktopDiagnosticsManifest
            {
                GeneratedAtUtc = new DateTime(2026, 12, 20, 10, 11, 12, DateTimeKind.Utc),
                Client = new DiagnosticsClient { AppVersion = "1.1.0", MachineName = "PC-1" }
            };
            var directory = Path.Combine(root, "diagnostics");
            var first = DesktopDiagnostics.Export(manifest, directory);
            var second = DesktopDiagnostics.Export(manifest, directory);

            Assert.True(File.Exists(first));
            Assert.True(File.Exists(second));
            Assert.NotEqual(first, second);
            Assert.Equal("desktop-diagnostics-20261220-101112.json", Path.GetFileName(first));
            Assert.Equal("desktop-diagnostics-20261220-101112-1.json", Path.GetFileName(second));
            using var document = JsonDocument.Parse(File.ReadAllText(first));
            Assert.Equal(1, document.RootElement.GetProperty("format").GetInt32());
            Assert.Equal("PC-1", document.RootElement.GetProperty("client").GetProperty("machineName").GetString());
            Assert.True(document.RootElement.TryGetProperty("webView2", out _));
            Assert.True(document.RootElement.TryGetProperty("heartbeat", out _));
            Assert.True(document.RootElement.TryGetProperty("failure", out _));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void DiagnosticsCommandExportsFromLocalStateWithoutOpeningUi()
    {
        var root = TempRoot();
        try
        {
            var paths = new DesktopPaths(Path.Combine(root, "user"), Path.Combine(root, "machine"));
            paths.EnsureCreated();
            new SettingsStore(paths.SettingsFile).Save(new DesktopSettings
            {
                ServerUrl = "http://standby.local:5080",
                UserName = "kiosk01",
                ClientId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
                PasswordCipher = "SECRET-CIPHER",
                Target = new DesktopTarget { Kind = "screen", ScreenId = 3, TargetName = "罐区" }
            });
            DesktopRuntimeStatusStore.Update(paths.RuntimeStatusFile, status =>
            {
                status.EffectiveServerUrl = "http://standby.local:5080";
                status.SiteName = "二号站";
                status.HaNode = "node-b";
                status.HaRole = "Standby";
                status.FailureCode = FailureCodes.Offline;
                status.FailureReason = "无法连接服务器";
            });

            var explicitFile = Path.Combine(root, "out", "diag.json");
            var exit = DiagnosticsCommand.Run(["--export-diagnostics", "--output", explicitFile], paths);
            Assert.Equal(0, exit);
            Assert.True(File.Exists(explicitFile));
            var text = File.ReadAllText(explicitFile);
            Assert.Contains("kiosk01", text);
            Assert.Contains("二号站", text);
            Assert.Contains("Standby", text);
            Assert.Contains("无法连接服务器", text);
            Assert.Contains("检查本机网线", text);
            Assert.DoesNotContain("SECRET-CIPHER", text);

            var exitDefault = DiagnosticsCommand.Run(["--export-diagnostics"], paths);
            Assert.Equal(0, exitDefault);
            Assert.Single(Directory.GetFiles(paths.DiagnosticsDirectory, "desktop-diagnostics-*.json"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(FailureCodes.WebViewMissing)]
    [InlineData(FailureCodes.WebViewInitFailed)]
    [InlineData(FailureCodes.WebViewProcessFailed)]
    [InlineData(FailureCodes.Offline)]
    [InlineData(FailureCodes.HaFailoverFailed)]
    [InlineData(FailureCodes.VersionBlocked)]
    [InlineData(FailureCodes.LicenseBlocked)]
    [InlineData(FailureCodes.AuthFailed)]
    [InlineData(FailureCodes.ConfigInvalid)]
    [InlineData(FailureCodes.NavigationFailed)]
    public void EveryDocumentedFailureCodeHasActionableAdvice(string code)
    {
        Assert.False(string.IsNullOrWhiteSpace(DesktopRemediation.Advise(code)));
        Assert.Empty(DesktopRemediation.Advise(null));
    }

    [Fact]
    public void WebViewMissingMessageCarriesAdviceDownloadUrlAndDiagnosticError()
    {
        var message = WebViewRuntimeCheck.MissingMessage(new WebViewRuntimeInfo(false, null, "0x80070002 找不到文件", null));
        Assert.Contains("标准用户", message);
        Assert.Contains("每用户安装", message);
        Assert.Contains(WebViewRuntimeCheck.DownloadUrl, message);
        Assert.Contains("0x80070002", message);
    }

    private static string TempRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "scada-desktop-diag-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }
}