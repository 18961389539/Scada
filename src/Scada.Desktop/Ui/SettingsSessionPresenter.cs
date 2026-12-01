using Scada.Desktop.Api;
using Scada.Desktop.Configuration;

namespace Scada.Desktop.Ui;

internal enum LoginUiEffect
{
    SignedIn,
    MustChange,
    InvalidCredentials,
    InvalidAwaitingNewPassword,
    RateLimited,
    OtherFailure
}

internal readonly record struct LoginTransition(LoginUiEffect Effect, TimeSpan? Cooldown);

internal readonly record struct LoginPasswordResolution(string? Password, string? Error);

internal enum PasswordCipherChoice
{
    Omit,
    KeepExisting,
    ProtectPlain
}

internal enum SettingsSaveBlock
{
    None,
    Silent,
    Error,
    ConfirmMissingTargets
}

internal readonly record struct SettingsSaveDecision(
    SettingsSaveBlock Block,
    string? Error,
    bool MirrorOnLoginStatus,
    PasswordCipherChoice Cipher,
    string? PlainPassword)
{
    public static SettingsSaveDecision Silent() => new(SettingsSaveBlock.Silent, null, false, PasswordCipherChoice.Omit, null);
    public static SettingsSaveDecision Fail(string error, bool mirror = false) => new(SettingsSaveBlock.Error, error, mirror, PasswordCipherChoice.Omit, null);
    public static SettingsSaveDecision Confirm() => new(SettingsSaveBlock.ConfirmMissingTargets, null, false, PasswordCipherChoice.Omit, null);
    public static SettingsSaveDecision Ready(PasswordCipherChoice cipher, string? plain) => new(SettingsSaveBlock.None, null, false, cipher, plain);
}

internal readonly record struct SettingsActionState(
    bool Connect, bool Login, bool Save, bool ChangePassword, bool OpenBrowser, bool BrowserDone);

internal readonly record struct PasswordChangePanel(bool Fields, bool BrowserActions, bool BrowserDone, bool BrowserHint);

/// <summary>设置窗的登录、改密和保存判断。不碰控件，窗体只负责把结果显示出来。</summary>
internal sealed class SettingsSessionPresenter
{
    public bool Authenticated { get; private set; }
    public bool MustChangePending { get; private set; }
    public bool AwaitingNewPassword { get; private set; }
    public bool SavedCipherStale { get; private set; }
    public bool PasswordChanged { get; private set; }
    public bool RejectSavedCipher { get; private set; }
    public bool OpenedBrowser { get; private set; }
    public bool ServerPasswordUpdated { get; private set; }
    public string? PlainPassword { get; private set; }
    public string? LastToken { get; private set; }
    public SessionData? PendingSession { get; private set; }
    public DateTime LoginCooldownUntil { get; private set; } = DateTime.MinValue;

    public void NoteLaunchError(string? initialError) =>
        RejectSavedCipher = DesktopLaunchError.IsInvalidCredentials(initialError);

    public bool MarkConnectionEdited(bool urlChanged, bool userChanged, bool passwordTyped)
    {
        if (!Authenticated || (!urlChanged && !userChanged && !passwordTyped)) return false;
        Authenticated = false;
        return true;
    }

    public void RememberToken(string token) => LastToken = token;

    public void RememberPending(SessionData session)
    {
        PendingSession = session;
        if (!string.IsNullOrEmpty(session.Token)) LastToken = session.Token;
    }

    public void FailAuthentication() => Authenticated = false;

    public LoginPasswordResolution ResolveLoginPassword(string typedPassword, string userName, string? originalUserName, string? existingCipher)
    {
        if (typedPassword.Length > 0) return new(typedPassword, null);
        if (!DesktopSettingsCopy.CanReuseSavedCipher(SavedCipherStale, RejectSavedCipher || AwaitingNewPassword))
        {
            var error = AwaitingNewPassword ? DesktopSettingsCopy.AwaitingNewPasswordHint
                : SavedCipherStale || PasswordChanged ? DesktopSettingsCopy.SavedCipherStaleHint
                : DesktopSettingsCopy.CredentialsRejectedHint;
            return new(null, error);
        }
        if (!string.Equals(userName, originalUserName ?? string.Empty, StringComparison.Ordinal))
            return new(null, "用户名已修改，请重新输入密码");
        var saved = PasswordProtector.Unprotect(existingCipher) ?? string.Empty;
        return saved.Length == 0 ? new(null, "请输入密码") : new(saved, null);
    }

    public LoginTransition ApplyLogin(LoginResult result, string typedPassword, string passwordUsed)
    {
        switch (result.Status)
        {
            case LoginStatus.Success:
                var promote = AwaitingNewPassword || (OpenedBrowser && RejectSavedCipher);
                var replaceRejected = !promote && RejectSavedCipher && typedPassword.Length > 0;
                PlainPassword = passwordUsed;
                Authenticated = true;
                MustChangePending = false;
                PendingSession = result.Session;
                if (promote)
                {
                    PasswordChanged = true;
                    SavedCipherStale = true;
                    ServerPasswordUpdated = true;
                }
                else if (replaceRejected)
                {
                    PasswordChanged = true;
                    SavedCipherStale = true;
                }
                AwaitingNewPassword = false;
                return new(LoginUiEffect.SignedIn, null);
            case LoginStatus.MustChangePassword:
                EnterMustChange(result.Session, passwordUsed);
                return new(LoginUiEffect.MustChange, null);
            case LoginStatus.InvalidCredentials:
                Authenticated = false;
                RejectSavedCipher = true;
                var awaitNew = OpenedBrowser || MustChangePending || AwaitingNewPassword;
                if (awaitNew) EnterAwaitingNewPassword();
                return new(awaitNew ? LoginUiEffect.InvalidAwaitingNewPassword : LoginUiEffect.InvalidCredentials, TimeSpan.FromSeconds(5));
            case LoginStatus.RateLimited:
                Authenticated = false;
                return new(LoginUiEffect.RateLimited, result.RetryAfter ?? TimeSpan.FromMinutes(1));
            default:
                Authenticated = false;
                return new(LoginUiEffect.OtherFailure, null);
        }
    }

    public void EnterMustChange(SessionData? session, string password)
    {
        Authenticated = false;
        MustChangePending = true;
        AwaitingNewPassword = false;
        RejectSavedCipher = false;
        SavedCipherStale = false;
        PasswordChanged = false;
        PendingSession = session;
        if (session is not null) LastToken = session.Token;
        PlainPassword = password;
    }

    public void EnterAwaitingNewPassword()
    {
        Authenticated = false;
        MustChangePending = false;
        AwaitingNewPassword = true;
        SavedCipherStale = true;
        RejectSavedCipher = true;
        PlainPassword = null;
    }

    public void MarkBrowserOpened() => OpenedBrowser = true;

    public void ApplyPasswordChangeSuccess(SessionData session, string newPassword)
    {
        PendingSession = session;
        LastToken = session.Token;
        PlainPassword = newPassword;
        MustChangePending = false;
        AwaitingNewPassword = false;
        SavedCipherStale = true;
        PasswordChanged = true;
        ServerPasswordUpdated = true;
        Authenticated = true;
    }

    public void StartCooldown(DateTime utcNow, TimeSpan duration) => LoginCooldownUntil = utcNow + duration;

    public bool CooldownElapsed(DateTime utcNow) => utcNow >= LoginCooldownUntil;

    public string LoginButtonText(DateTime utcNow)
    {
        var remaining = LoginCooldownUntil - utcNow;
        if (remaining <= TimeSpan.Zero) return "登录并加载列表";
        return $"登录并加载列表（{Math.Max(1, (int)Math.Ceiling(remaining.TotalSeconds))}s）";
    }

    public SettingsActionState Actions(bool busy, DateTime utcNow) => new(
        !busy,
        !busy && CooldownElapsed(utcNow),
        !busy && !MustChangePending,
        !busy && MustChangePending && !AwaitingNewPassword,
        !busy,
        !busy && (MustChangePending || OpenedBrowser) && !PasswordChanged);

    public PasswordChangePanel PasswordPanel()
    {
        var fields = MustChangePending && !AwaitingNewPassword;
        return new(
            fields,
            fields || AwaitingNewPassword || OpenedBrowser,
            fields || (OpenedBrowser && !PasswordChanged && !AwaitingNewPassword),
            OpenedBrowser || AwaitingNewPassword);
    }

    public string ResolveCurrentPassword(string currentBox, string passwordBox, string userName, string? originalUserName, string? existingCipher)
    {
        if (currentBox.Length > 0) return currentBox;
        if (passwordBox.Length > 0) return passwordBox;
        if (!string.IsNullOrEmpty(PlainPassword)) return PlainPassword;
        if (DesktopSettingsCopy.CanReuseSavedCipher(SavedCipherStale, RejectSavedCipher)
            && string.Equals(userName.Trim(), originalUserName ?? string.Empty, StringComparison.Ordinal))
            return PasswordProtector.Unprotect(existingCipher) ?? string.Empty;
        return string.Empty;
    }

    public SettingsSaveDecision EvaluateSave(SettingsSaveDraft draft)
    {
        if (draft.Busy) return SettingsSaveDecision.Silent();
        if (MustChangePending) return SettingsSaveDecision.Fail(DesktopSettingsCopy.MustChangeLoginStatus, mirror: true);
        if (draft.UserName.Length == 0) return SettingsSaveDecision.Fail("请填写用户名");
        if (draft.MissingTargetsPending && !draft.MissingTargetsConfirmed) return SettingsSaveDecision.Confirm();
        if (draft.Kind == "screen" && draft.MonitorOnly && draft.WorkstationId is not null && draft.WorkstationAllowsControl)
            return SettingsSaveDecision.Fail("监视模式只能绑定只允许监视的工作站，请改选或先在服务器上将此工作站设为只监视。");

        var connectionChanged = !string.Equals(draft.Url, draft.OriginalUrl, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(draft.UserName, draft.OriginalUserName ?? string.Empty, StringComparison.Ordinal)
            || draft.TypedPassword.Length > 0;
        var targetChanged = draft.Kind != draft.OriginalKind
            || draft.Kind == "screen" && draft.ScreenId != draft.OriginalScreenId
            || draft.Kind == "layout" && draft.LayoutId != draft.OriginalLayoutId
            || draft.Kind == "playlist" && draft.PlaylistId != draft.OriginalPlaylistId
            || (draft.Kind == "workstation" || draft.Kind == "screen" && draft.MonitorOnly) && draft.WorkstationId != draft.OriginalWorkstationId;
        if ((connectionChanged || targetChanged) && !Authenticated)
            return SettingsSaveDecision.Fail("连接信息或显示目标已修改，请先登录并加载列表。");

        switch (draft.Kind)
        {
            case "screen" when draft.ScreenId is not > 0:
                return SettingsSaveDecision.Fail("请选择已发布的组态画面");
            case "layout" when draft.LayoutId is not > 0:
                return SettingsSaveDecision.Fail("请选择已发布的运行布局");
            case "playlist" when draft.PlaylistId is not > 0:
                return SettingsSaveDecision.Fail("请选择已保存的 Kiosk 播放列表");
            case "workstation" when draft.WorkstationId is null:
                return SettingsSaveDecision.Fail("请选择工作站");
            case "workstation" when draft.WorkstationLayoutId is null || !draft.WorkstationLayoutPublished:
                return SettingsSaveDecision.Fail("该工作站未绑定已发布的运行布局，请先在运行布局页面分配并发布布局。");
        }

        if (draft.TypedPassword.Length > 0) PlainPassword = draft.TypedPassword;
        if ((SavedCipherStale || PasswordChanged) && string.IsNullOrEmpty(PlainPassword))
            return SettingsSaveDecision.Fail(DesktopSettingsCopy.SavedCipherStaleHint, mirror: true);

        var choice = !draft.SavePassword
            ? PasswordCipherChoice.Omit
            : SavedCipherStale || PasswordChanged
                ? PasswordCipherChoice.ProtectPlain
                : string.IsNullOrEmpty(PlainPassword) ? PasswordCipherChoice.KeepExisting : PasswordCipherChoice.ProtectPlain;
        return SettingsSaveDecision.Ready(choice, PlainPassword);
    }
}

internal readonly record struct SettingsSaveDraft(
    bool Busy,
    string Url,
    string UserName,
    string Kind,
    int? ScreenId,
    int? LayoutId,
    int? PlaylistId,
    int? WorkstationId,
    bool WorkstationAllowsControl,
    int? WorkstationLayoutId,
    bool WorkstationLayoutPublished,
    bool MonitorOnly,
    string OriginalUrl,
    string? OriginalUserName,
    string OriginalKind,
    int? OriginalScreenId,
    int? OriginalLayoutId,
    int? OriginalPlaylistId,
    int? OriginalWorkstationId,
    string TypedPassword,
    bool SavePassword,
    bool MissingTargetsPending,
    bool MissingTargetsConfirmed);
