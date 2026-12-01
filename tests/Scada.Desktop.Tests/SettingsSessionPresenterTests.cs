using Scada.Desktop.Api;
using Scada.Desktop.Configuration;
using Scada.Desktop.Ui;

namespace Scada.Desktop.Tests;

public sealed class SettingsSessionPresenterTests
{
    [Fact]
    public void LaunchErrorRejectsTheSavedCipherUntilAPasswordIsTyped()
    {
        var session = new SettingsSessionPresenter();
        session.NoteLaunchError("用户名或密码错误");
        Assert.True(session.RejectSavedCipher);

        var blocked = session.ResolveLoginPassword("", "op", "op", PasswordProtector.Protect("secret"));
        Assert.Equal(DesktopSettingsCopy.CredentialsRejectedHint, blocked.Error);

        var typed = session.ResolveLoginPassword("secret", "op", "op", null);
        Assert.Null(typed.Error);
        Assert.Equal("secret", typed.Password);
    }

    [Fact]
    public void LoginReusesTheSavedCipherOnlyForTheSameUser()
    {
        var session = new SettingsSessionPresenter();
        var cipher = PasswordProtector.Protect("secret");
        var reused = session.ResolveLoginPassword("", "op", "op", cipher);
        Assert.Equal("secret", reused.Password);

        var renamed = session.ResolveLoginPassword("", "other", "op", cipher);
        Assert.Equal("用户名已修改，请重新输入密码", renamed.Error);
    }

    [Fact]
    public void AwaitingNewPasswordBlocksReuseAndALaterLoginMarksTheServerPasswordUpdated()
    {
        var session = new SettingsSessionPresenter();
        session.EnterAwaitingNewPassword();
        var blocked = session.ResolveLoginPassword("", "op", "op", PasswordProtector.Protect("old"));
        Assert.Equal(DesktopSettingsCopy.AwaitingNewPasswordHint, blocked.Error);

        var transition = session.ApplyLogin(Success("token-1"), "new-secret", "new-secret");
        Assert.Equal(LoginUiEffect.SignedIn, transition.Effect);
        Assert.True(session.Authenticated);
        Assert.True(session.ServerPasswordUpdated);
        Assert.True(session.PasswordChanged);
        Assert.True(session.SavedCipherStale);
        Assert.False(session.AwaitingNewPassword);
        Assert.Equal("new-secret", session.PlainPassword);
    }

    [Fact]
    public void RejectedCipherWithoutAwaitingDoesNotClaimTheServerPasswordChanged()
    {
        var session = new SettingsSessionPresenter();
        session.NoteLaunchError("用户名或密码错误");
        session.ApplyLogin(Success("token-1"), "typed", "typed");
        Assert.True(session.PasswordChanged);
        Assert.True(session.SavedCipherStale);
        Assert.False(session.ServerPasswordUpdated);
    }

    [Fact]
    public void InvalidCredentialsDuringMustChangeEntersAwaitingAndStartsAFiveSecondCooldown()
    {
        var session = new SettingsSessionPresenter();
        session.EnterMustChange(Session("must"), "initial");
        var transition = session.ApplyLogin(Result(LoginStatus.InvalidCredentials, "用户名或密码错误"), "initial", "initial");
        Assert.Equal(LoginUiEffect.InvalidAwaitingNewPassword, transition.Effect);
        Assert.Equal(TimeSpan.FromSeconds(5), transition.Cooldown);
        Assert.True(session.AwaitingNewPassword);
        Assert.False(session.MustChangePending);
        Assert.Null(session.PlainPassword);
    }

    [Fact]
    public void RateLimitKeepsAZeroRetryAfterAndSubstitutesAMinuteOnlyWhenMissing()
    {
        var session = new SettingsSessionPresenter();
        var zero = session.ApplyLogin(Result(LoginStatus.RateLimited, "稍后再试", TimeSpan.Zero), "", "");
        Assert.Equal(TimeSpan.Zero, zero.Cooldown);

        var missing = session.ApplyLogin(Result(LoginStatus.RateLimited, "稍后再试"), "", "");
        Assert.Equal(TimeSpan.FromMinutes(1), missing.Cooldown);

        var given = session.ApplyLogin(Result(LoginStatus.RateLimited, "稍后再试", TimeSpan.FromSeconds(30)), "", "");
        Assert.Equal(TimeSpan.FromSeconds(30), given.Cooldown);
    }

    [Fact]
    public void MustChangeShowsPasswordFieldsAndDisablesSaveUntilTheBrowserStepHidesThem()
    {
        var session = new SettingsSessionPresenter();
        var now = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc);
        session.EnterMustChange(Session("must"), "initial");
        var waiting = session.Actions(false, now);
        Assert.False(waiting.Save);
        Assert.True(waiting.ChangePassword);
        Assert.True(session.PasswordPanel().Fields);

        var blocked = session.EvaluateSave(Draft());
        Assert.Equal(SettingsSaveBlock.Error, blocked.Block);
        Assert.Equal(DesktopSettingsCopy.MustChangeLoginStatus, blocked.Error);
        Assert.True(blocked.MirrorOnLoginStatus);

        session.MarkBrowserOpened();
        session.EnterAwaitingNewPassword();
        var panel = session.PasswordPanel();
        Assert.False(panel.Fields);
        Assert.False(panel.BrowserDone);
        Assert.True(panel.BrowserHint);
        Assert.False(session.Actions(false, now).ChangePassword);
    }

    [Fact]
    public void SaveRejectsAControlWorkstationInMonitorModeAndAnUnauthenticatedTargetChange()
    {
        var monitor = new SettingsSessionPresenter();
        var rejected = monitor.EvaluateSave(Draft(kind: "screen", monitorOnly: true, workstationId: 4, allowsControl: true));
        Assert.Contains("只允许监视", rejected.Error);

        var changed = new SettingsSessionPresenter();
        var unauthenticated = changed.EvaluateSave(Draft(kind: "layout", layoutId: 9, originalKind: "screen"));
        Assert.Equal("连接信息或显示目标已修改，请先登录并加载列表。", unauthenticated.Error);
    }

    [Fact]
    public void StaleCipherBlocksSaveAndABlankUnchangedPasswordKeepsTheExistingCipher()
    {
        var stale = new SettingsSessionPresenter();
        stale.EnterAwaitingNewPassword();
        var blocked = stale.EvaluateSave(Draft());
        Assert.Equal(DesktopSettingsCopy.SavedCipherStaleHint, blocked.Error);
        Assert.True(blocked.MirrorOnLoginStatus);

        var keep = new SettingsSessionPresenter();
        var ready = keep.EvaluateSave(Draft(savePassword: true));
        Assert.Equal(SettingsSaveBlock.None, ready.Block);
        Assert.Equal(PasswordCipherChoice.KeepExisting, ready.Cipher);
    }

    [Fact]
    public void TypedPasswordIsProtectedAndABusySaveStaysSilent()
    {
        var session = new SettingsSessionPresenter();
        session.ApplyLogin(Success("token-1"), "secret", "secret");
        var ready = session.EvaluateSave(Draft(typedPassword: "secret", savePassword: true));
        Assert.Equal(PasswordCipherChoice.ProtectPlain, ready.Cipher);
        Assert.Equal("secret", ready.PlainPassword);

        var busy = session.EvaluateSave(Draft(busy: true, typedPassword: "other"));
        Assert.Equal(SettingsSaveBlock.Silent, busy.Block);
        Assert.Equal("secret", session.PlainPassword);
    }

    [Fact]
    public void CooldownTextAndConnectionEditFollowTheSessionFlags()
    {
        var session = new SettingsSessionPresenter();
        var now = new DateTime(2026, 11, 30, 8, 0, 0, DateTimeKind.Utc);
        session.StartCooldown(now, TimeSpan.FromSeconds(5));
        Assert.Equal("登录并加载列表（5s）", session.LoginButtonText(now));
        Assert.False(session.Actions(false, now).Login);
        Assert.True(session.CooldownElapsed(now.AddSeconds(5)));
        Assert.Equal("登录并加载列表", session.LoginButtonText(now.AddSeconds(5)));

        session.ApplyLogin(Success("token-1"), "secret", "secret");
        Assert.False(session.MarkConnectionEdited(false, false, false));
        Assert.True(session.Authenticated);
        Assert.True(session.MarkConnectionEdited(true, false, false));
        Assert.False(session.Authenticated);
        Assert.False(session.MarkConnectionEdited(true, true, true));
    }

    [Fact]
    public void MissingTargetsAreConfirmedBeforeTheKindCheck()
    {
        var session = new SettingsSessionPresenter();
        session.ApplyLogin(Success("token-1"), "", "secret");
        var confirm = session.EvaluateSave(Draft(screenId: null, missingPending: true));
        Assert.Equal(SettingsSaveBlock.ConfirmMissingTargets, confirm.Block);

        var missing = session.EvaluateSave(Draft(screenId: null, missingPending: true, missingConfirmed: true));
        Assert.Equal("请选择已发布的组态画面", missing.Error);
    }

    private static LoginResult Success(string token) => new(LoginStatus.Success, Session(token), "ok");

    private static LoginResult Result(LoginStatus status, string message, TimeSpan? retryAfter = null) =>
        new(status, status == LoginStatus.Success ? Session("token") : null, message, retryAfter);

    private static SessionData Session(string token) => new(token, "2099-01-01T00:00:00Z", "{}", "zh-CN", false);

    private static SettingsSaveDraft Draft(
        bool busy = false,
        string kind = "screen",
        int? screenId = 1,
        int? layoutId = null,
        bool monitorOnly = false,
        int? workstationId = null,
        bool allowsControl = false,
        string originalKind = "screen",
        string typedPassword = "",
        bool savePassword = false,
        bool missingPending = false,
        bool missingConfirmed = false) =>
        new(busy, "http://127.0.0.1:5080", "op", kind, screenId, layoutId, null, workstationId, allowsControl,
            3, true, monitorOnly, "http://127.0.0.1:5080", "op", originalKind, 1, null, null, null,
            typedPassword, savePassword, missingPending, missingConfirmed);
}
