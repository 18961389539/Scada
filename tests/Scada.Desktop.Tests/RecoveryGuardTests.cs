using Scada.Desktop.Configuration;
using Scada.Desktop.Runtime;
using Xunit;

namespace Scada.Desktop.Tests;

public class RecoveryGuardTests
{
    private static readonly DesktopSettings Settings = new()
    {
        ServerUrl = "http://127.0.0.1:5080",
        UserName = "kiosk01",
        ClientId = "11111111-2222-3333-4444-555555555555",
        PasswordCipher = "DPAPI-CIPHER",
        Target = new DesktopTarget { Kind = "screen", ScreenId = 1, TargetName = "总览" }
    };

    [Theory]
    [InlineData("POST", "/api/commands", true)]
    [InlineData("post", "http://127.0.0.1:5080/api/commands", true)]
    [InlineData("POST", "/api/commands/12/cancel?force=1", true)]
    [InlineData("POST", "/api/screens/12/actions/node3", true)]
    [InlineData("PUT", "/api/screens/3/actions/btn-reset", true)]
    [InlineData("POST", "/api/control/requests/5/approve", true)]
    [InlineData("POST", "/api/control/requests/5/reject", true)]
    [InlineData("POST", "/api/control/sequences/2/start", true)]
    [InlineData("POST", "/api/control/runs/9/abort", true)]
    [InlineData("POST", "/api/control/lockouts", true)]
    [InlineData("POST", "/api/control/points/3/write", true)]
    [InlineData("PUT", "/api/control/modes/2", true)]
    [InlineData("POST", "/api/control/momentary", true)]
    [InlineData("POST", "/api/recipes/4/download", true)]
    [InlineData("POST", "http://127.0.0.1:5080/api/recipes/4/downloads", true)]
    [InlineData("GET", "/api/commands", false)]
    [InlineData("GET", "/api/control/requests", false)]
    [InlineData("POST", "/api/control/check", false)]
    [InlineData("POST", "/api/control/check-text", false)]
    [InlineData("POST", "/hubs/realtime/negotiate", false)]
    [InlineData("GET", "/api/recipes/4", false)]
    [InlineData("OPTIONS", "/api/commands", false)]
    [InlineData("POST", "", false)]
    [InlineData("POST", "not-a-path", false)]
    public void IsControlWriteMatchesControlSubmissionRoutesOnly(string method, string url, bool expected)
    {
        Assert.Equal(expected, RecoveryGuard.IsControlWrite(method, url));
    }

    [Fact]
    public void InlineScriptOnlyActsWhenRecoveryMarkerExistsAndGuardsFetchAndXhrWithoutUserGesture()
    {
        var script = RecoveryGuard.BuildInlineScript();

        Assert.Contains("sessionStorage.getItem(\"__scada_desktop_recovery\")", script);
        Assert.Contains("if(__rgRaw){", script);
        Assert.Contains("window.__scadaDesktopRecoveryGuard=__rgState", script);
        Assert.Contains("navigator.userActivation", script);
        Assert.Contains("ua.isActive", script);
        Assert.Contains("window.fetch=function", script);
        Assert.Contains("XMLHttpRequest", script);
        Assert.Contains("commands", script);
        Assert.Contains("screens", script);
        Assert.Contains("control", script);
        Assert.Contains("blocked++", script);
        Assert.DoesNotContain("/api/auth/login", script);
    }

    [Fact]
    public void RecoveryBuildWritesMarkerAndInstallsGuardBeforeBootGuardEarlyReturn()
    {
        var marker = new RecoveryMarker(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), "RenderProcessExited", 1, PageRecoveryStrategy.Reload);

        var script = InjectionScript.Build(Settings, null, "BOOT-ID-123", recovery: marker);

        var markerIndex = script.IndexOf("sessionStorage.setItem(\"__scada_desktop_recovery\"", StringComparison.Ordinal);
        var guardIndex = script.IndexOf("window.__scadaDesktopRecoveryGuard=__rgState", StringComparison.Ordinal);
        var bootGuardIndex = script.IndexOf("\"BOOT-ID-123\"", StringComparison.Ordinal);
        Assert.True(markerIndex >= 0);
        Assert.True(guardIndex >= 0);
        Assert.True(bootGuardIndex >= 0);
        Assert.True(markerIndex < bootGuardIndex, "恢复标记必须在“已注入过”的提前返回之前写入，否则重载后前端看不到恢复提示");
        Assert.True(guardIndex < bootGuardIndex, "恢复守卫必须在“已注入过”的提前返回之前安装");
        Assert.Contains("submitBlocked", script);
        Assert.Contains("RenderProcessExited", script);
        Assert.Contains("Reload", script);
    }

    [Fact]
    public void NormalBuildDoesNotIncludeRecoveryMarkerOrGuard()
    {
        var normal = InjectionScript.Build(Settings, null, "BOOT-ID-123");
        var forced = InjectionScript.Build(Settings, null, "BOOT-ID-123", force: true);

        Assert.DoesNotContain("__scada_desktop_recovery", normal);
        Assert.DoesNotContain("__scadaDesktopRecoveryGuard", normal);
        Assert.DoesNotContain("__scada_desktop_recovery", forced);
        Assert.DoesNotContain("getItem", forced);
    }

    [Fact]
    public void RecoveryMarkerNeverCarriesCredentialsAndFrontendContractKeyMatchesGuardKey()
    {
        var marker = new RecoveryMarker(DateTime.UtcNow, "page unresponsive", 2, PageRecoveryStrategy.RecreateWebView);
        var json = marker.ToSessionJson();

        Assert.Equal("__scada_desktop_recovery", FrontendContract.RecoveryKey);
        Assert.Equal(FrontendContract.RecoveryKey, RecoveryGuard.MarkerKey);
        Assert.Contains(RecoveryGuard.MarkerKey, RecoveryGuard.BuildInlineScript());
        var script = InjectionScript.Build(Settings, null, "BOOT", recovery: marker);
        Assert.DoesNotContain("DPAPI-CIPHER", script);
        Assert.DoesNotContain("password", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RecoveryPathScriptsNeverIssueControlSubmissions()
    {
        // 恢复流程只包含：会话/标记注入、恢复守卫、页面心跳、网络恢复 nudge。均不得包含控制提交 API 调用。
        var recoveryScripts = new[]
        {
            InjectionScript.Build(Settings, null, "BOOT", recovery: new RecoveryMarker(DateTime.UtcNow, "x", 1, PageRecoveryStrategy.Reload)),
            PageHeartbeatScript.Build(),
            ConnectivityScript.RealtimeNudge
        };

        foreach (var script in recoveryScripts)
        {
            Assert.DoesNotContain("fetch('/api/commands", script);
            Assert.DoesNotContain("fetch(\"/api/commands", script);
            Assert.DoesNotContain("XMLHttpRequest.prototype.send('/api/commands", script);
        }
        Assert.DoesNotContain("POST", PageHeartbeatScript.Build());
        Assert.DoesNotContain("POST", ConnectivityScript.RealtimeNudge);
        Assert.DoesNotContain("/api/control/", ConnectivityScript.RealtimeNudge);
    }
}