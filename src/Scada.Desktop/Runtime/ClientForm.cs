using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Scada.Desktop.Api;
using Scada.Desktop.App;
using Scada.Desktop.Configuration;
using Scada.Desktop.Ui;

namespace Scada.Desktop.Runtime;

/// <summary>
/// 实际显示组态画面的窗口。窗口本身只负责登录、注入会话、全屏和崩溃恢复，
/// 画面导航、权限和实时数据全部交给现有 Web 前端。
/// </summary>
internal sealed class ClientForm : Form
{
    private const int WmHotKey = 0x0312;
    private const int ExitHotKeyId = 0x5C01;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;

    private readonly DesktopSettings _settings;
    private readonly DesktopPaths _paths;
    private readonly SettingsStore _userStore;
    private readonly int _parentProcessId;
    private readonly string _bootId = Guid.NewGuid().ToString("N");
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Panel _overlay = new();
    private readonly Label _overlayTitle = new();
    private readonly Label _overlayDetail = new();
    private readonly LinkLabel _overlayLink = new();
    private readonly Panel _popupBanner = new();
    private readonly Label _popupDetail = new();
    private readonly Button _popupOpenHere = new();
    private readonly Button _popupCopy = new();
    private readonly Button _popupClose = new();
    private string? _popupUrl;
    private readonly LinkLabel _toast = new();
    private readonly Panel _connectivityBanner = new();
    private readonly Label _connectivityText = new();
    private readonly HaFailoverCoordinator _failover = new();
    private readonly PageHeartbeatTracker _pageHeartbeat = new(timeoutThreshold: 2);
    private readonly PageRecoveryPolicy _recoveryPolicy = new();
    private readonly ConnectivityTracker _connectivity = new();
    private readonly DesktopStabilityLedger _stability = new(DateTime.UtcNow);
    private readonly ResourceHistory _resources = new();

    private WebView2? _webView;
    private CoreWebView2? _core;
    private ServerApiClient? _api;
    private SessionData? _session;
    private ClientHeartbeat? _heartbeat;
    private string? _documentScriptId;
    private string _effectiveServerUrl;
    private string? _clientId;
    private string? _webViewVersion;
    private string? _blockedReason;
    private System.Windows.Forms.Timer? _parentTimer;
    private System.Windows.Forms.Timer? _keepAwakeTimer;
    private System.Windows.Forms.Timer? _haTimer;
    private System.Windows.Forms.Timer? _toastTimer;
    private System.Windows.Forms.Timer? _pageHeartbeatTimer;
    private System.Windows.Forms.Timer? _connectivityTimer;
    private System.Windows.Forms.Timer? _stabilityTimer;
    private System.Windows.Forms.Timer? _degradeRetryTimer;
    private DateTime _lastLoginAttemptUtc = DateTime.MinValue;
    private bool _allowClose;
    private bool _shuttingDown;
    private bool _reloginInProgress;
    private bool _switching;
    private bool _demoMode;
    private string? _fatalMessage;
    private Uri? _lastViewUri;
    private string? _pendingFailoverFrom;
    private int _pageProbeBusy;
    private int _connectivityBusy;
    private int _pageGeneration;
    private bool _recovering;
    private bool _awaitingRecoveryConfirmation;
    private DateTime _recoveryStartedUtc;
    private int _recoveryAttemptNumber;
    private string? _recoveryReason;
    private RecoveryMarker? _pendingRecovery;
    private bool _pageLoadFailed;
    private bool _deferredRecoveryAfterOffline;
    private bool _navigationInProgress;
    private DateTime _navigationStartedUtc;

    public ClientForm(DesktopSettings settings, DesktopPaths paths, SettingsStore userStore, int parentProcessId)
    {
        _settings = settings;
        _paths = paths;
        _userStore = userStore;
        _parentProcessId = parentProcessId;
        _effectiveServerUrl = settings.ServerUrl;

        Text = "SCADA 桌面客户端";
        ShowInTaskbar = true;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Microsoft YaHei UI", 9F);
        BackColor = Color.FromArgb(13, 22, 34);
        BuildOverlay();
        BuildToast();
        BuildConnectivityBanner();
        // 登录与网络重试阶段还没有 WebView2，覆盖层必须先挂在窗体上，
        // 否则无人值守终端在服务器未就绪时只会看到一片黑屏。
        Controls.Add(_overlay);
        Controls.Add(_popupBanner);
        Controls.Add(_connectivityBanner);
        Controls.Add(_toast);
        ApplyMonitorBounds();
        try
        {
            using var stream = typeof(ClientForm).Assembly.GetManifestResourceStream("Scada.Desktop.app.ico");
            if (stream is not null) Icon = new Icon(stream);
        }
        catch
        {
            // 图标缺失不影响运行。
        }
    }

    public int ResultCode { get; private set; }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (_parentProcessId > 0) StartParentWatchdog();
        if (_settings.KeepAwake) StartKeepAwake();
        _ = InitializeAsync();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (!RegisterHotKey(Handle, ExitHotKeyId, ModControl | ModAlt | ModShift, (uint)Keys.Q))
        {
            DesktopLogger.Warn("注册退出快捷键 Ctrl+Alt+Shift+Q 失败，请使用托盘退出");
        }
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        UnregisterHotKey(Handle, ExitHotKeyId);
        base.OnHandleDestroyed(e);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmHotKey && m.WParam.ToInt32() == ExitHotKeyId)
        {
            ConfirmExit();
            return;
        }
        base.WndProc(ref m);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_allowClose && e.CloseReason == CloseReason.UserClosing)
        {
            // 无人值守终端不允许 Alt+F4 误退出；关机、注销和任务管理器仍可关闭。
            e.Cancel = true;
            return;
        }
        _shuttingDown = true;
        _lifetime.Cancel();
        _parentTimer?.Stop();
        _parentTimer?.Dispose();
        _keepAwakeTimer?.Stop();
        _keepAwakeTimer?.Dispose();
        DisposeStabilityTimers();
        _haTimer?.Stop();
        _haTimer?.Dispose();
        _toastTimer?.Stop();
        _toastTimer?.Dispose();
        _heartbeat?.Dispose();
        if (_settings.KeepAwake) SleepPreventer.Release();
        try { _webView?.Dispose(); } catch { /* 关闭阶段的异常不阻塞退出 */ }
        _api?.Dispose();
        base.OnFormClosing(e);
    }

    private void ApplyMonitorBounds()
    {
        var screen = Screen.AllScreens.FirstOrDefault(item =>
            !string.IsNullOrWhiteSpace(_settings.Display.MonitorDeviceName)
            && string.Equals(item.DeviceName, _settings.Display.MonitorDeviceName, StringComparison.OrdinalIgnoreCase))
            ?? Screen.PrimaryScreen;
        if (screen is null) return;

        if (_settings.Display.FullScreen)
        {
            FormBorderStyle = FormBorderStyle.None;
            WindowState = FormWindowState.Normal;
            Bounds = screen.Bounds;
        }
        else
        {
            FormBorderStyle = FormBorderStyle.Sizable;
            var width = Math.Min(1280, Math.Max(640, screen.WorkingArea.Width - 160));
            var height = Math.Min(800, Math.Max(480, screen.WorkingArea.Height - 160));
            Bounds = new Rectangle(
                screen.WorkingArea.X + (screen.WorkingArea.Width - width) / 2,
                screen.WorkingArea.Y + (screen.WorkingArea.Height - height) / 2,
                width,
                height);
        }
    }

    private void BuildOverlay()
    {
        _overlay.Dock = DockStyle.Fill;
        _overlay.BackColor = Color.FromArgb(13, 22, 34);

        var center = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        center.RowStyles.Add(new RowStyle(SizeType.Percent, 50F));
        center.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        center.RowStyles.Add(new RowStyle(SizeType.Percent, 50F));

        var stack = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            AutoSize = true,
            Anchor = AnchorStyles.None,
            WrapContents = false,
            Margin = Padding.Empty
        };
        _overlayTitle.AutoSize = true;
        _overlayTitle.Font = new Font("Microsoft YaHei UI", 18F, FontStyle.Bold);
        _overlayTitle.ForeColor = Color.FromArgb(220, 230, 240);
        _overlayTitle.Text = "正在启动…";

        _overlayDetail.AutoSize = true;
        _overlayDetail.MaximumSize = new Size(720, 0);
        _overlayDetail.Font = new Font("Microsoft YaHei UI", 10F);
        _overlayDetail.ForeColor = Color.FromArgb(150, 170, 190);
        _overlayDetail.Margin = new Padding(0, 12, 0, 0);

        _overlayLink.AutoSize = true;
        _overlayLink.Font = new Font("Microsoft YaHei UI", 10F);
        _overlayLink.LinkColor = Color.FromArgb(120, 180, 240);
        _overlayLink.ActiveLinkColor = Color.FromArgb(170, 210, 255);
        _overlayLink.Margin = new Padding(0, 12, 0, 0);
        _overlayLink.Visible = false;
        _overlayLink.LinkClicked += (_, _) => OpenDownloadLink();

        stack.Controls.Add(_overlayTitle);
        stack.Controls.Add(_overlayDetail);
        stack.Controls.Add(_overlayLink);
        center.Controls.Add(stack, 0, 1);
        _overlay.Controls.Add(center);

        _popupBanner.Dock = DockStyle.Top;
        _popupBanner.Height = 108;
        _popupBanner.BackColor = Color.FromArgb(36, 28, 16);
        _popupBanner.Padding = new Padding(16, 10, 16, 10);
        _popupBanner.Visible = false;
        _popupDetail.AutoSize = true;
        _popupDetail.MaximumSize = new Size(900, 0);
        _popupDetail.ForeColor = Color.FromArgb(255, 230, 180);
        _popupDetail.Font = new Font("Microsoft YaHei UI", 10F);
        _popupOpenHere.Text = "在当前窗口打开";
        _popupCopy.Text = "复制地址";
        _popupClose.Text = "关闭";
        _popupOpenHere.AutoSize = true;
        _popupCopy.AutoSize = true;
        _popupClose.AutoSize = true;
        _popupOpenHere.Click += (_, _) => OpenPopupInCurrentWindow();
        _popupCopy.Click += (_, _) => CopyPopupUrl();
        _popupClose.Click += (_, _) => HidePopupBanner();
        var popupStack = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true };
        var popupButtons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 8, 0, 0) };
        popupButtons.Controls.Add(_popupOpenHere);
        popupButtons.Controls.Add(_popupCopy);
        popupButtons.Controls.Add(_popupClose);
        popupStack.Controls.Add(_popupDetail);
        popupStack.Controls.Add(popupButtons);
        _popupBanner.Controls.Add(popupStack);
    }

    private void BuildToast()
    {
        _toast.Dock = DockStyle.Bottom;
        _toast.Height = 34;
        _toast.TextAlign = ContentAlignment.MiddleCenter;
        _toast.BackColor = Color.FromArgb(28, 58, 88);
        _toast.ForeColor = Color.White;
        _toast.Font = new Font("Microsoft YaHei UI", 9F);
        _toast.LinkColor = Color.FromArgb(170, 220, 255);
        _toast.ActiveLinkColor = Color.White;
        // 提示条同时承担"有新版本"的可点击通知：默认没有链接，ShowToast 传 url 时才挂上。
        _toast.LinkArea = new LinkArea(0, 0);
        _toast.LinkClicked += (_, _) => { if (_toast.Tag is string url) OpenExternal(url); };
        _toast.Visible = false;
    }

    private void BuildConnectivityBanner()
    {
        _connectivityBanner.Dock = DockStyle.Top;
        _connectivityBanner.Height = 42;
        _connectivityBanner.BackColor = Color.FromArgb(122, 52, 22);
        _connectivityBanner.Visible = false;
        _connectivityText.Dock = DockStyle.Fill;
        _connectivityText.TextAlign = ContentAlignment.MiddleCenter;
        _connectivityText.ForeColor = Color.White;
        _connectivityText.Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold);
        _connectivityBanner.Controls.Add(_connectivityText);
    }

    private async Task InitializeAsync()
    {
        try
        {
            var webView = WebViewRuntimeCheck.Probe();
            if (!webView.Usable)
            {
                var code = webView.State == WebViewRuntimeState.UnsupportedVersion ? FailureCodes.WebViewUnsupported
                    : webView.State == WebViewRuntimeState.Broken ? FailureCodes.WebViewInitFailed : FailureCodes.WebViewMissing;
                RecordFailure(code, webView.Error ?? "未检测到可用的 WebView2 Runtime");
                ShowFatal(WebViewRuntimeCheck.MissingMessage(webView), code);
                RequestExit(ExitCodes.WebViewMissing);
                return;
            }
            var webViewVersion = webView.Version!;
            _webViewVersion = webViewVersion;
            DesktopLogger.Info($"WebView2 Runtime：{webViewVersion}");
            _clientId = ClientIdentity.Ensure(_settings, _userStore);
            UpdateRuntimeStatus(status =>
            {
                status.WebView2Version = webViewVersion;
                status.EffectiveServerUrl = _settings.ServerUrl;
                // 新进程已通过 WebView2 探测，旧失败原因作废；后续失败会重新记录。
                status.FailureCode = null;
                status.FailureReason = null;
                status.LastFailover = null;
            });

            SetOverlay("正在连接服务器…", _settings.ServerUrl);
            _effectiveServerUrl = await ResolveServerAsync();
            _api = new ServerApiClient(_effectiveServerUrl);
            UpdateRuntimeStatus(status => status.EffectiveServerUrl = _effectiveServerUrl);
            SetOverlay("正在连接服务器…", _effectiveServerUrl);

            var (session, fatal) = await AcquireSessionAsync();
            if (fatal)
            {
                RequestExit(ExitCodes.Configuration);
                return;
            }
            DesktopLaunchError.Clear(_paths);
            _session = session;
            if (session is not null) _ = RefreshWorkstationMapCacheAsync(session);

            _heartbeat = new ClientHeartbeat(() => _api, () => _session, BuildHeartbeatPayload);
            _heartbeat.PrimaryUrlDiscovered += OnPrimaryUrlDiscovered;
            _heartbeat.LicenseBlocked += OnLicenseBlocked;
            _heartbeat.Succeeded += OnHeartbeatSucceeded;
            _heartbeat.Failed += OnHeartbeatFailed;
            var first = await _heartbeat.SendNowAsync();
            DesktopLogger.Info(first is null ? "首次心跳未返回策略，按未知版本继续" : "首次心跳完成");
            var gate = VersionPolicyEvaluator.Evaluate(AppVersion.Current, first?.Policy);
            if (gate == VersionGate.Block)
            {
                _blockedReason = "version";
                _ = _heartbeat.SendNowAsync();
                _heartbeat.Start(first!.HeartbeatSeconds);
                ShowVersionBlock(first!.Policy!);
                StartHaTimer();
                return;
            }
            if (gate == VersionGate.UpdateAvailable)
            {
                DesktopLogger.Info($"桌面客户端有新版本可用：{first?.Policy?.LatestVersion}");
                // 只写日志的话，"可升级"这个策略在现场等于不存在：操作员看不到任何提示。
                if (DesktopUpdateNotice.TryCreate(first?.Policy, out var notice, out var downloadUrl))
                    ShowToast(notice, seconds: 15, link: downloadUrl);
            }
            _heartbeat.Start(first?.HeartbeatSeconds ?? 30);

            SetOverlay("正在打开画面…", string.Empty);
            await CreateWebViewAsync();
            if (_shuttingDown || _core is null) return;
            var target = TargetUrl.Build(_settings, _effectiveServerUrl);
            _core.Navigate(target);
            if (Uri.TryCreate(target, UriKind.Absolute, out var targetUri)) _lastViewUri = targetUri;
            StartHaTimer();
            StartStabilityMonitors();
        }
        catch (OperationCanceledException)
        {
            // 窗口关闭导致的取消，不需要提示。
        }
        catch (Exception exception)
        {
            if (_shuttingDown) return;
            DesktopLogger.Error("客户端初始化失败", exception);
            ShowFatal("客户端启动失败：" + exception.Message, FailureCodes.StartupFailed);
            RequestExit(ExitCodes.Crash);
        }
    }

    private async Task<string> ResolveServerAsync()
    {
        if (string.IsNullOrWhiteSpace(_settings.PasswordCipher)) return _settings.ServerUrl;
        try
        {
            using var probe = new ServerApiClient(_settings.ServerUrl);
            var role = await probe.GetHaRoleAsync(_lifetime.Token);
            if (role is { Enabled: true, Role: "Standby" }
                && !string.IsNullOrWhiteSpace(role.PrimaryUrl)
                && SettingsValidator.TryNormalizeServerUrl(role.PrimaryUrl, out var primary, out _))
            {
                DesktopLogger.Info($"当前节点为备机，改用主机 {primary}");
                UpdateRuntimeStatus(status => status.EffectiveServerUrl = primary);
                return primary;
            }
        }
        catch (Exception exception)
        {
            DesktopLogger.Warn("探测 HA 角色失败：" + exception.Message);
        }
        return _settings.ServerUrl;
    }

    private async Task<LoginResult?> TryAcquireDemoSessionAsync()
    {
        if (_api is null) return null;
        try
        {
            var info = await _api.GetSiteInfoAsync(_lifetime.Token).ConfigureAwait(false);
            _demoMode = info.DemoMode;
            UpdateRuntimeStatus(status => status.SiteName = info.SiteName);
            if (!info.DemoMode) return null;
            return await _api.CreateDemoSessionAsync(_lifetime.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            DesktopLogger.Warn("演示会话获取失败：" + exception.Message);
            return null;
        }
    }

    private async Task<(SessionData? Session, bool Fatal)> AcquireSessionAsync(int maxNetworkAttempts = 0)
    {
        if (_api is null) return (null, true);
        var demo = await TryAcquireDemoSessionAsync().ConfigureAwait(false);
        if (demo is { Status: LoginStatus.Success, Session: not null })
        {
            DesktopLogger.Info("演示模式已自动进入默认管理员会话");
            ClearFailure(FailureCodes.AuthFailed, FailureCodes.ConfigInvalid, FailureCodes.Offline);
            return (demo.Session, false);
        }

        if (string.IsNullOrWhiteSpace(_settings.PasswordCipher)) return (null, false);
        var password = PasswordProtector.Unprotect(_settings.PasswordCipher);
        if (password is null)
        {
            ShowFatal("无法解密已保存的密码。请打开设置重新输入账号密码。", FailureCodes.AuthFailed);
            return (null, true);
        }
        if (_api is null) return (null, true);

        var attempts = 0;
        while (!_lifetime.IsCancellationRequested)
        {
            attempts++;
            var result = await _api.LoginAsync(_settings.UserName ?? string.Empty, password, _lifetime.Token);
            var step = ClientSessionRecovery.ClassifyAcquire(result, attempts, maxNetworkAttempts);
            switch (step.Action)
            {
                case AcquireAction.Success:
                    DesktopLogger.Info($"自动登录成功：{_settings.UserName}");
                    ClearFailure(FailureCodes.Offline, FailureCodes.AuthFailed, FailureCodes.ConfigInvalid);
                    return (result.Session, false);
                case AcquireAction.Retry:
                    RecordFailure(FailureCodes.Offline, result.Message);
                    SetOverlay(step.OverlayTitle ?? string.Empty, step.OverlayDetail);
                    await Task.Delay(step.Delay ?? TimeSpan.FromSeconds(15), _lifetime.Token);
                    break;
                default:
                    if (step.LogRetryLimit) DesktopLogger.Warn($"登录重试达到上限：{result.Message}");
                    if (step.FatalMessage is not null) ShowFatal(step.FatalMessage, ClassifyFatalFailure(step.FatalMessage));
                    if (step.OverlayTitle is not null)
                    {
                        RecordFailure(FailureCodes.AuthFailed, result.Message);
                        SetOverlay(step.OverlayTitle, step.OverlayDetail);
                        if (step.Delay is { } wait) await Task.Delay(wait, _lifetime.Token);
                    }
                    return (null, true);
            }
        }
        return (null, true);
    }

    private async Task CreateWebViewAsync()
    {
        _webView = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = Color.FromArgb(13, 22, 34)
        };
        Controls.Add(_webView);
        _overlay.BringToFront();
        _toast.BringToFront();
        if (_connectivityBanner.Visible) _connectivityBanner.BringToFront();

        DesktopLogger.Info("正在创建 WebView2 环境");
        var environment = await CoreWebView2Environment.CreateAsync(null, _paths.WebViewDirectory);
        DesktopLogger.Info("WebView2 环境已创建，正在初始化控件");
        await _webView.EnsureCoreWebView2Async(environment);
        DesktopLogger.Info("WebView2 控件初始化完成");
        _core = _webView.CoreWebView2;

        var browserSettings = _core.Settings;
        browserSettings.AreDefaultContextMenusEnabled = false;
        browserSettings.AreDevToolsEnabled = false;
        browserSettings.AreBrowserAcceleratorKeysEnabled = false;
        browserSettings.IsStatusBarEnabled = false;
        browserSettings.IsZoomControlEnabled = false;
        browserSettings.IsBuiltInErrorPageEnabled = false;
        browserSettings.IsPasswordAutosaveEnabled = false;
        browserSettings.IsGeneralAutofillEnabled = false;
        browserSettings.IsWebMessageEnabled = false;
        browserSettings.AreHostObjectsAllowed = false;

        await RegisterDocumentScriptAsync();

        _core.NavigationStarting += OnNavigationStarting;
        _core.NavigationCompleted += OnNavigationCompleted;
        _core.ProcessFailed += OnProcessFailed;
        _core.NewWindowRequested += (_, args) =>
        {
            args.Handled = true;
            var url = args.Uri?.ToString();
            DesktopLogger.Warn($"桌面客户端暂不支持弹出新窗口：{SafeUri(args.Uri)}");
            ShowPopupBlocked(url);
        };
        _core.DownloadStarting += OnDownloadStarting;
        _core.PermissionRequested += (_, args) => args.State = CoreWebView2PermissionState.Deny;
        _core.ServerCertificateErrorDetected += (_, args) =>
            DesktopLogger.Error($"服务器证书不受信任：{SafeUri(args.RequestUri)}");
    }

    private async Task RegisterDocumentScriptAsync()
    {
        if (_core is null) return;
        if (!string.IsNullOrEmpty(_documentScriptId))
        {
            try { _core.RemoveScriptToExecuteOnDocumentCreated(_documentScriptId); }
            catch (Exception exception) { DesktopLogger.Warn("移除旧注入脚本失败：" + exception.Message); }
            _documentScriptId = null;
        }
        _documentScriptId = await _core.AddScriptToExecuteOnDocumentCreatedAsync(
            InjectionScript.Build(_settings, _session, _bootId, force: false, _effectiveServerUrl, _pendingFailoverFrom, _pendingRecovery));
        _pendingFailoverFrom = null;
    }

    private async Task InjectSessionAsync()
    {
        if (_core is null || _session is null) return;
        try
        {
            await _core.ExecuteScriptAsync(
                InjectionScript.Build(_settings, _session, _bootId, force: true, _effectiveServerUrl));
        }
        catch (Exception exception)
        {
            DesktopLogger.Warn("注入会话失败：" + exception.Message);
        }
    }

    private void OnDownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        if (!_settings.AllowDownloads)
        {
            e.Cancel = true;
            DesktopLogger.Warn("下载已禁用：" + SafeUri(e.DownloadOperation.Uri));
            return;
        }
        try
        {
            var directory = string.IsNullOrWhiteSpace(_settings.DownloadDirectory)
                ? DownloadPolicy.DefaultDirectory
                : _settings.DownloadDirectory!;
            Directory.CreateDirectory(directory);
            var suggested = Path.GetFileName(e.ResultFilePath);
            if (string.IsNullOrWhiteSpace(suggested)
                && Uri.TryCreate(e.DownloadOperation.Uri, UriKind.Absolute, out var uri))
            {
                suggested = Path.GetFileName(uri.LocalPath);
            }
            e.ResultFilePath = DownloadPolicy.ResolveDestination(directory, suggested);
            e.Handled = true;
            e.DownloadOperation.StateChanged += (sender, _) =>
            {
                var operation = sender as CoreWebView2DownloadOperation ?? e.DownloadOperation;
                if (operation.State == CoreWebView2DownloadState.Completed)
                    ShowToast("已下载：" + Path.GetFileName(operation.ResultFilePath));
                else if (operation.State == CoreWebView2DownloadState.Interrupted)
                    ShowToast("下载失败：" + operation.InterruptReason);
            };
        }
        catch (Exception exception)
        {
            e.Cancel = true;
            DesktopLogger.Error("下载保存失败", exception);
        }
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (_shuttingDown) return;
        if (sender is CoreWebView2 core && !ReferenceEquals(core, _core)) return;
        if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri)) return;
        if (TargetUrl.IsLoginPage(uri) && (_demoMode || !string.IsNullOrWhiteSpace(_settings.PasswordCipher))
            && !_reloginInProgress && !_switching)
        {
            e.Cancel = true;
            _ = EnsureReLoggedInAsync();
            return;
        }
        // 正常导航（首次加载、重新登录、主备切换、恢复重载）期间暂停页面心跳判定，避免把加载中的空白文档误判为卡死。
        _navigationInProgress = true;
        _navigationStartedUtc = DateTime.UtcNow;
        _pageGeneration++;
    }

    private async Task EnsureReLoggedInAsync()
    {
        if (_reloginInProgress || _switching || _shuttingDown) return;
        _reloginInProgress = true;
        try
        {
            string? password = null;
            if (!_demoMode)
            {
                password = PasswordProtector.Unprotect(_settings.PasswordCipher);
                if (password is null)
                {
                    ShowFatal("无法解密已保存的密码，请在托盘中打开设置重新输入。", FailureCodes.AuthFailed);
                    RequestExit(ExitCodes.Configuration);
                    return;
                }
            }

            var attempts = 0;
            while (!_shuttingDown && !_lifetime.IsCancellationRequested)
            {
                var spacing = ClientSessionRecovery.ReloginSpacing(DateTime.UtcNow, _lastLoginAttemptUtc);
                if (spacing > TimeSpan.Zero) await Task.Delay(spacing, _lifetime.Token);
                _lastLoginAttemptUtc = DateTime.UtcNow;
                attempts++;

                SetOverlay("会话已过期", "正在自动重新登录…");
                if (_api is null) return;
                var result = _demoMode
                    ? await _api.CreateDemoSessionAsync(_lifetime.Token)
                    : await _api.LoginAsync(_settings.UserName ?? string.Empty, password!, _lifetime.Token);
                var step = ClientSessionRecovery.ClassifyRelogin(result, attempts);
                switch (step.Action)
                {
                    case ReloginAction.Success:
                        _session = result.Session;
                        await RegisterDocumentScriptAsync();
                        await InjectSessionAsync();
                        var next = RestoreViewTarget(_effectiveServerUrl);
                        _core?.Navigate(next);
                        if (Uri.TryCreate(next, UriKind.Absolute, out var nextUri)) _lastViewUri = nextUri;
                        ClearFailure(FailureCodes.AuthFailed, FailureCodes.Offline);
                        _ = _heartbeat?.SendNowAsync();
                        return;
                    case ReloginAction.Retry:
                        RecordFailure(FailureCodes.Offline, result.Message);
                        SetOverlay(step.OverlayTitle, step.OverlayDetail);
                        await Task.Delay(TimeSpan.FromSeconds(10), _lifetime.Token);
                        break;
                    default:
                        ShowFatal(step.FatalMessage ?? result.Message, FailureCodes.AuthFailed);
                        RequestExit(ExitCodes.Configuration);
                        return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 窗口关闭。
        }
        catch (Exception exception)
        {
            if (_shuttingDown) return;
            DesktopLogger.Error("自动重新登录失败", exception);
            RequestExit(ExitCodes.Crash);
        }
        finally
        {
            _reloginInProgress = false;
        }
    }

    private void StartHaTimer()
    {
        if (string.IsNullOrWhiteSpace(_settings.PasswordCipher) && !_demoMode) return;
        _haTimer = new System.Windows.Forms.Timer { Interval = 30_000 };
        _haTimer.Tick += (_, _) => _ = PollHaAsync();
        _haTimer.Start();
    }

    private async Task PollHaAsync()
    {
        if (_shuttingDown || _switching || _reloginInProgress || _api is null) return;
        try
        {
            var role = await _api.GetHaRoleAsync(_lifetime.Token);
            if (role is { Enabled: true, Role: "Standby" } && !string.IsNullOrWhiteSpace(role.PrimaryUrl))
                await SwitchServerAsync(role.PrimaryUrl!);
        }
        catch (OperationCanceledException)
        {
            // 窗口关闭。
        }
        catch (Exception exception)
        {
            DesktopLogger.Warn("HA 角色轮询失败：" + exception.Message);
        }
    }

    private void OnPrimaryUrlDiscovered(string primary)
    {
        if (_shuttingDown || IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(new Action(() => _ = SwitchServerAsync(primary))); }
        catch (Exception exception) { DesktopLogger.Warn("切换主机调度失败：" + exception.Message); }
    }

    private async Task SwitchServerAsync(string target)
    {
        if (!ClientSessionRecovery.CanBeginFailover(_switching, _reloginInProgress, _shuttingDown, _demoMode || !string.IsNullOrWhiteSpace(_settings.PasswordCipher)))
            return;
        if (!SettingsValidator.TryNormalizeServerUrl(target, out var normalized, out _)) return;
        if (string.Equals(normalized, _effectiveServerUrl, StringComparison.OrdinalIgnoreCase)) return;

        var now = DateTime.UtcNow;
        if (!_failover.ShouldAttempt(normalized, now)) return;
        _failover.RecordAttempt(normalized, now);

        _switching = true;
        var previous = _effectiveServerUrl;
        try
        {
            SetOverlay("正在切换主机…", normalized);
            _api?.Dispose();
            _api = new ServerApiClient(normalized);
            _effectiveServerUrl = normalized;
            UpdateRuntimeStatus(status => status.EffectiveServerUrl = normalized);

            var (session, fatal) = await AcquireSessionAsync(maxNetworkAttempts: 3);
            if (fatal || session is null)
            {
                RevertServer(previous);
                var delay = _failover.RecordFailure(normalized, DateTime.UtcNow);
                RecordFailoverFailure(previous, normalized, "无法在主机地址完成自动登录或连接", delay);
                return;
            }

            _session = session;
            _pendingFailoverFrom = previous;
            await RegisterDocumentScriptAsync();
            await InjectSessionAsync();
            // 切换后回到操作员原来的站点与画面（路径、查询参数、锚点）；不携带也不重放任何控制提交。
            var next = RestoreViewTarget(previous);
            _core?.Navigate(next);
            if (Uri.TryCreate(next, UriKind.Absolute, out var nextUri)) _lastViewUri = nextUri;
            _failover.RecordSuccess(normalized);
            ClearFailure(FailureCodes.HaFailoverFailed, FailureCodes.Offline, FailureCodes.HeartbeatFailed, FailureCodes.NavigationFailed);
            UpdateRuntimeStatus(status =>
            {
                status.EffectiveServerUrl = normalized;
                status.LastFailover = new FailoverRecord { AtUtc = DateTime.UtcNow, From = previous, To = normalized, Succeeded = true };
            });
            DesktopLogger.Info($"已切换到主机 {normalized}");
        }
        catch (Exception exception)
        {
            if (_shuttingDown) return;
            DesktopLogger.Error("主备切换失败", exception);
            RevertServer(previous);
            var delay = _failover.RecordFailure(normalized, DateTime.UtcNow);
            RecordFailoverFailure(previous, normalized, exception.Message, delay);
        }
        finally
        {
            _switching = false;
            _pendingFailoverFrom = null;
        }
    }

    private void RecordFailoverFailure(string previous, string target, string error, TimeSpan? delay)
    {
        RecordFailure(FailureCodes.HaFailoverFailed, error);
        UpdateRuntimeStatus(status =>
        {
            status.LastFailover = new FailoverRecord { AtUtc = DateTime.UtcNow, From = previous, To = target, Succeeded = false, Error = error };
        });
        var advice = DesktopRemediation.FailoverAdvice;
        SetOverlay("主备切换失败", delay is null
            ? $"已暂停自动切换，请检查主机状态或重新启动客户端。\n处理建议：{advice}"
            : $"将在 {Math.Max(1, (int)delay.Value.TotalSeconds)} 秒后重试。\n处理建议：{advice}");
    }

    private void RevertServer(string previous)
    {
        _effectiveServerUrl = previous;
        _api?.Dispose();
        _api = new ServerApiClient(previous);
        UpdateRuntimeStatus(status => status.EffectiveServerUrl = previous);
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (_shuttingDown) return;
        if (sender is CoreWebView2 core && !ReferenceEquals(core, _core)) return;
        _navigationInProgress = false;
        if (e.IsSuccess)
        {
            _pageLoadFailed = false;
            if (_core?.Source is { Length: > 0 } source && Uri.TryCreate(source, UriKind.Absolute, out var current)
                && (current.Scheme == Uri.UriSchemeHttp || current.Scheme == Uri.UriSchemeHttps))
            {
                _lastViewUri = current;
            }
            ClearFailure(FailureCodes.NavigationFailed, FailureCodes.WebViewProcessFailed, FailureCodes.PageHeartbeatTimeout, FailureCodes.PageRecoveryFailed);
            _deferredRecoveryAfterOffline = false;
            if (_awaitingRecoveryConfirmation) ConfirmPageRecoveryIfPending();
            _ = HideOverlaySoonAsync();
            return;
        }
        if (_reloginInProgress || _switching) return;
        if (e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
        var reason = DescribeWebError(e.WebErrorStatus);
        RecordFailure(FailureCodes.NavigationFailed, reason);
        _pageLoadFailed = true;
        if (IsNetworkErrorStatus(e.WebErrorStatus))
        {
            // 网络类错误先交由连通性探测确认：断网由网络提示统一呈现，恢复后自动重新加载，不消耗页面恢复次数。
            SetOverlay("无法打开画面", reason + "\n处理建议：" + DesktopRemediation.NetworkAdvice + "\n正在检查网络连接…");
            _ = ProbeConnectivityAsync();
            return;
        }
        SetOverlay("无法打开画面", reason + "\n处理建议：" + DesktopRemediation.NavigationFailedAdvice + "\n正在自动恢复画面…");
        HandlePageFailure("页面加载失败：" + reason, browserLost: false);
    }

    private static bool IsNetworkErrorStatus(CoreWebView2WebErrorStatus status) => status is
        CoreWebView2WebErrorStatus.HostNameNotResolved
        or CoreWebView2WebErrorStatus.CannotConnect
        or CoreWebView2WebErrorStatus.ServerUnreachable
        or CoreWebView2WebErrorStatus.Timeout
        or CoreWebView2WebErrorStatus.ConnectionAborted
        or CoreWebView2WebErrorStatus.ConnectionReset
        or CoreWebView2WebErrorStatus.Disconnected;

    private async Task HideOverlaySoonAsync()
    {
        try
        {
            await Task.Delay(400, _lifetime.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (_shuttingDown || IsDisposed) return;
        if (InvokeRequired)
        {
            BeginInvoke(new Action(() => _overlay.Visible = false));
            return;
        }
        _overlay.Visible = false;
        _webView?.Focus();
    }

    private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        if (_shuttingDown) return;
        if (sender is CoreWebView2 core && !ReferenceEquals(core, _core)) return;
        var kind = e.ProcessFailedKind;
        var reason = string.Empty;
        try { reason = e.Reason.ToString(); } catch { /* 旧运行时可能无 Reason */ }
        var failureClass = ProcessFailureClassifier.Classify(kind);
        var detail = $"WebView2 进程异常：{kind}（{reason}）";
        DesktopLogger.Error(detail);
        var now = DateTime.UtcNow;
        _stability.RecordProcessFailure(now, kind.ToString(), failureClass);
        PersistStability(now);

        if (failureClass == ProcessFailureClass.Soft)
        {
            // GPU/Utility 等辅助进程退出时 WebView2 通常会自动拉起，先记录；窗口期内连续异常才升级为页面恢复。
            var soft = _recoveryPolicy.DecideSoftFailure(now, detail);
            if (soft.Strategy == PageRecoveryStrategy.None) return;
            RecordFailure(FailureCodes.WebViewProcessFailed, detail);
            if (soft.Strategy == PageRecoveryStrategy.Degrade) EnterDegradedMode(soft, now);
            else if (soft.Strategy is PageRecoveryStrategy.Reload or PageRecoveryStrategy.RecreateWebView) _ = RunRecoveryAsync(soft, now);
            return;
        }

        RecordFailure(FailureCodes.WebViewProcessFailed, detail);
        if (_reloginInProgress || _switching) return;
        HandlePageFailure(detail, browserLost: failureClass == ProcessFailureClass.Browser);
    }

    // ---- 长时间运行稳定性：监控定时器、页面心跳、网络探测、恢复/降级、资源采样 ----

    private void StartStabilityMonitors()
    {
        if (_shuttingDown) return;
        _pageHeartbeatTimer ??= CreateTimer(PageHeartbeatScript.IntervalMs, () => _ = ProbePageHeartbeatAsync());
        _connectivityTimer ??= CreateTimer(ConnectivityTracker.ProbeIntervalMs, () => _ = ProbeConnectivityAsync());
        _stabilityTimer ??= CreateTimer(60_000, SampleResources);
        SampleResources();
        _ = ProbeConnectivityAsync();
    }

    private static System.Windows.Forms.Timer CreateTimer(int intervalMs, Action tick)
    {
        var timer = new System.Windows.Forms.Timer { Interval = Math.Max(100, intervalMs) };
        timer.Tick += (_, _) => tick();
        timer.Start();
        return timer;
    }

    private void DisposeStabilityTimers()
    {
        foreach (var timer in new[] { _pageHeartbeatTimer, _connectivityTimer, _stabilityTimer, _degradeRetryTimer })
        {
            if (timer is null) continue;
            try { timer.Stop(); timer.Dispose(); } catch { /* 关闭阶段忽略释放异常 */ }
        }
        _pageHeartbeatTimer = null;
        _connectivityTimer = null;
        _stabilityTimer = null;
        _degradeRetryTimer = null;
    }

    private void PersistStability(DateTime utcNow)
    {
        var snapshot = _stability.Snapshot(utcNow, _recoveryPolicy, _pageHeartbeat, _connectivity);
        UpdateRuntimeStatus(status =>
        {
            status.Stability = snapshot;
            if (!string.IsNullOrWhiteSpace(_webViewVersion)) status.WebView2Version = _webViewVersion;
            status.EffectiveServerUrl = _effectiveServerUrl;
        });
    }

    private void SampleResources()
    {
        if (_shuttingDown || IsDisposed) return;
        var now = DateTime.UtcNow;
        var sample = ClientResourceSampler.Capture(_core, now, _stability.PageSwitches);
        _resources.Add(sample);
        var snapshot = _resources.Summarize(recentLimit: 30);
        UpdateRuntimeStatus(status =>
        {
            status.Resources = snapshot;
            status.Stability = _stability.Snapshot(now, _recoveryPolicy, _pageHeartbeat, _connectivity);
            if (!string.IsNullOrWhiteSpace(_webViewVersion)) status.WebView2Version = _webViewVersion;
            status.EffectiveServerUrl = _effectiveServerUrl;
        });
        if (snapshot.SteadyStateGrowthOk == false || snapshot.PageSwitchLinearGrowth == true)
            DesktopLogger.Warn("资源趋势异常：" + (snapshot.TrendMessage ?? "内存持续增长"));
    }

    private async Task ProbePageHeartbeatAsync()
    {
        if (_shuttingDown || IsDisposed || _core is null || _blockedReason is not null || _reloginInProgress || _switching) return;
        if (_recovering || _recoveryPolicy.IsDegraded) return;
        var now = DateTime.UtcNow;
        // 页面恢复/导航进行中（宽限 20~25 秒）暂停心跳判定，避免把正在加载的空白文档误判为卡死；
        // 超过宽限仍未完成导航则恢复探测，由心跳超时推动下一次恢复或降级。
        if (_awaitingRecoveryConfirmation && now - _recoveryStartedUtc < TimeSpan.FromSeconds(20)) return;
        if (_navigationInProgress && now - _navigationStartedUtc < TimeSpan.FromSeconds(25)) return;
        if (Interlocked.Exchange(ref _pageProbeBusy, 1) == 1) return;
        var core = _core;
        var generation = _pageGeneration;
        var started = Stopwatch.GetTimestamp();
        try
        {
            string? raw;
            try
            {
                var task = core.ExecuteScriptAsync(PageHeartbeatScript.Build());
                raw = await task.WaitAsync(TimeSpan.FromMilliseconds(PageHeartbeatScript.ProbeTimeoutMs), _lifetime.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (TimeoutException)
            {
                if (generation == _pageGeneration && !_shuttingDown) HandlePageProbeFailure(started, "页面脚本执行超时");
                return;
            }
            catch (Exception exception)
            {
                if (generation != _pageGeneration || _shuttingDown || _core is null) return;
                if (_awaitingRecoveryConfirmation) return;
                HandlePageProbeFailure(started, exception.Message);
                return;
            }
            if (generation != _pageGeneration || _shuttingDown || _core is null) return;

            var elapsed = ElapsedMs(started);
            var data = PageHeartbeatScript.Parse(raw);
            if (data is null || !data.Ok)
            {
                if (data is null && _awaitingRecoveryConfirmation) return;
                HandlePageProbeFailure(started, data?.Error ?? "页面心跳响应无法识别");
                return;
            }

            var utcNow = DateTime.UtcNow;
            var outcome = _pageHeartbeat.RecordSuccess(utcNow, data, elapsed);
            _stability.RecordPageHeartbeatSuccess(utcNow, data, elapsed);
            if (_stability.RecordPageRoute(utcNow, data.Route))
                DesktopLogger.Info($"画面切换：{data.Route}（累计 {_stability.PageSwitches} 次）");
            if (outcome == PageHeartbeatResult.Restored)
                DesktopLogger.Info($"页面心跳恢复（{elapsed} ms，页面 {data.Route}，实时连接 {data.HubState}）");
            if (_awaitingRecoveryConfirmation) ConfirmPageRecoveryIfPending();
        }
        finally
        {
            Interlocked.Exchange(ref _pageProbeBusy, 0);
        }
    }

    private static long ElapsedMs(long startedTimestamp) =>
        (long)((Stopwatch.GetTimestamp() - startedTimestamp) * 1000.0 / Stopwatch.Frequency);

    private void HandlePageProbeFailure(long startedTimestamp, string detail)
    {
        var elapsed = ElapsedMs(startedTimestamp);
        var now = DateTime.UtcNow;
        var outcome = _pageHeartbeat.RecordTimeout(now, elapsed);
        if (outcome != PageHeartbeatResult.TimedOut) return;
        var description = _pageHeartbeat.DescribeTimeout(TimeSpan.FromMilliseconds(PageHeartbeatScript.ProbeTimeoutMs))
            + (string.IsNullOrWhiteSpace(detail) ? string.Empty : "；" + detail);
        DesktopLogger.Warn("页面心跳超时：" + description);
        _stability.RecordPageHeartbeatTimeout(now, description);
        RecordFailure(FailureCodes.PageHeartbeatTimeout, description);
        _pageHeartbeat.ResetAfterRecovery();
        HandlePageFailure("页面心跳超时：" + description, browserLost: false);
    }

    private async Task ProbeConnectivityAsync()
    {
        if (_shuttingDown || IsDisposed || _blockedReason is not null) return;
        if (Interlocked.Exchange(ref _connectivityBusy, 1) == 1) return;
        try
        {
            var api = _api;
            if (api is null) return;
            bool ok;
            try { ok = await api.ProbeAsync(_lifetime.Token); }
            catch (OperationCanceledException) { return; }
            if (_shuttingDown || IsDisposed) return;

            var now = DateTime.UtcNow;
            var result = _connectivity.RecordProbe(now, ok);
            if (result.WentOffline)
            {
                var detail = $"连续 {result.ConsecutiveFailures} 次无法连接服务器（{api.BaseAddress}）";
                DesktopLogger.Warn("网络连接异常：" + detail);
                _stability.RecordNetworkOutage(now, detail);
                RecordFailure(FailureCodes.Offline, detail);
                PersistStability(now);
                ShowConnectivityBanner("网络连接异常：无法连接服务器，正在自动重试；恢复后将自动重新订阅数据（页面显示的可能为最后有效值）");
                if (_pageLoadFailed)
                    SetOverlay("无法打开画面", "网络连接异常：无法连接服务器。\n处理建议：" + DesktopRemediation.NetworkAdvice + "\n网络恢复后将自动重新加载画面。");
                return;
            }
            if (result.Recovered)
            {
                var duration = result.OutageDuration ?? TimeSpan.Zero;
                var seconds = Math.Max(1, (int)Math.Round(duration.TotalSeconds));
                var detail = $"网络已恢复，中断约 {seconds} 秒";
                DesktopLogger.Info(detail);
                _stability.RecordNetworkRecovered(now, duration);
                HideConnectivityBanner();
                ClearFailure(FailureCodes.Offline);
                ShowToast(detail + "，正在自动重新订阅实时数据…", seconds: 8);
                PersistStability(now);
                _ = _heartbeat?.SendNowAsync();
                _ = NudgePageAfterNetworkRecoveryAsync();
                var shouldRecover = _pageLoadFailed || _recoveryPolicy.IsDegraded || _deferredRecoveryAfterOffline;
                _deferredRecoveryAfterOffline = false;
                if (shouldRecover) HandlePageFailure("网络恢复后重新恢复画面", browserLost: false);
                return;
            }
            if (ok && _pageLoadFailed && !_recovering && !_awaitingRecoveryConfirmation && _connectivity.IsOnline)
                HandlePageFailure("页面加载失败后网络探测正常，继续恢复画面", browserLost: false);
        }
        finally
        {
            Interlocked.Exchange(ref _connectivityBusy, 0);
        }
    }

    private async Task NudgePageAfterNetworkRecoveryAsync()
    {
        var core = _core;
        if (core is null || _pageLoadFailed || _blockedReason is not null) return;
        try
        {
            await core.ExecuteScriptAsync(ConnectivityScript.RealtimeNudge);
            DesktopLogger.Info("网络恢复后已通知页面重新建立实时连接并重新订阅数据");
        }
        catch (Exception exception)
        {
            DesktopLogger.Warn("通知页面重新订阅实时数据失败：" + exception.Message);
        }
    }

    private void ShowConnectivityBanner(string text)
    {
        if (_shuttingDown || IsDisposed) return;
        _connectivityText.Text = text;
        _connectivityBanner.Visible = true;
        _connectivityBanner.BringToFront();
        if (_toast.Visible) _toast.BringToFront();
        if (_overlay.Visible) _overlay.BringToFront();
    }

    private void HideConnectivityBanner()
    {
        if (_shuttingDown || IsDisposed) return;
        _connectivityBanner.Visible = false;
    }

    private void HandlePageFailure(string reason, bool browserLost)
    {
        if (_shuttingDown || IsDisposed) return;
        if (_reloginInProgress || _switching)
        {
            // 登录/主备切换流程自身会重新导航，不需要恢复策略介入。
            return;
        }
        if (_recovering) return;
        if (!_connectivity.IsOnline)
        {
            _deferredRecoveryAfterOffline = true;
            DesktopLogger.Warn("网络离线，暂缓页面恢复：" + reason);
            return;
        }
        var now = DateTime.UtcNow;
        var decision = _recoveryPolicy.Decide(now, reason, browserLost);
        switch (decision.Strategy)
        {
            case PageRecoveryStrategy.Reload:
            case PageRecoveryStrategy.RecreateWebView:
                _ = RunRecoveryAsync(decision, now);
                break;
            case PageRecoveryStrategy.Degrade:
                EnterDegradedMode(decision, now);
                break;
            case PageRecoveryStrategy.WaitForCooldown:
            default:
                break;
        }
    }

    private async Task RunRecoveryAsync(PageRecoveryDecision decision, DateTime utcNow)
    {
        if (_recovering || _shuttingDown) return;
        _recovering = true;
        _recoveryAttemptNumber = decision.Attempt;
        _recoveryReason = decision.Reason;
        _recoveryStartedUtc = utcNow;
        _deferredRecoveryAfterOffline = false;
        _pageHeartbeat.ResetAfterRecovery();
        _pageGeneration++;
        _awaitingRecoveryConfirmation = true;
        _pendingRecovery = new RecoveryMarker(utcNow, decision.Reason, decision.Attempt, decision.Strategy);
        _stability.RecordRecoveryAttempt(utcNow, decision.Strategy, decision.Reason, decision.Attempt);
        PersistStability(utcNow);
        DesktopLogger.Warn($"开始恢复画面（第 {decision.Attempt} 次，策略 {decision.Strategy}）：{decision.Reason}");
        SetOverlay("正在恢复画面…",
            $"检测到画面异常（{decision.Reason}）。\n正在执行第 {decision.Attempt} 次恢复（{(decision.Strategy == PageRecoveryStrategy.Reload ? "重新加载页面" : "重建 WebView2")}），恢复过程不会提交任何未完成的设备操作…");

        var failed = false;
        string? failureMessage = null;
        try
        {
            if (decision.Strategy == PageRecoveryStrategy.RecreateWebView)
            {
                await RecreateWebViewAsync();
            }
            else
            {
                await RegisterDocumentScriptAsync();
                if (_core is null) throw new InvalidOperationException("WebView2 核心不可用");
                _core.Reload();
            }
            if (_shuttingDown) return;
            _pageLoadFailed = false;
        }
        catch (Exception exception)
        {
            failed = true;
            failureMessage = exception.Message;
            DesktopLogger.Error("发起画面恢复失败", exception);
        }
        finally
        {
            _recovering = false;
        }
        if (failed)
        {
            _awaitingRecoveryConfirmation = false;
            _pendingRecovery = null;
            _pageLoadFailed = true;
            HandlePageFailure("恢复失败：" + failureMessage, browserLost: false);
        }
    }

    private async Task RecreateWebViewAsync()
    {
        _pageGeneration++;
        var oldCore = _core;
        var oldWebView = _webView;
        _core = null;
        _webView = null;
        _documentScriptId = null;
        if (oldCore is not null)
        {
            try { oldCore.NavigationStarting -= OnNavigationStarting; } catch { }
            try { oldCore.NavigationCompleted -= OnNavigationCompleted; } catch { }
            try { oldCore.ProcessFailed -= OnProcessFailed; } catch { }
        }
        if (oldWebView is not null)
        {
            try { Controls.Remove(oldWebView); } catch { }
            try { oldWebView.Dispose(); } catch (Exception exception) { DesktopLogger.Warn("释放旧 WebView2 控件失败：" + exception.Message); }
        }
        await CreateWebViewAsync();
        if (_shuttingDown || _core is null) throw new InvalidOperationException("WebView2 重建后核心不可用");
        var target = RestoreViewTarget(_effectiveServerUrl);
        _core.Navigate(target);
        if (Uri.TryCreate(target, UriKind.Absolute, out var targetUri)) _lastViewUri = targetUri;
    }

    private void ConfirmPageRecoveryIfPending()
    {
        if (!_awaitingRecoveryConfirmation) return;
        var now = DateTime.UtcNow;
        _awaitingRecoveryConfirmation = false;
        _pendingRecovery = null;
        _pageLoadFailed = false;
        _pageHeartbeat.ResetAfterRecovery();
        CancelDegradeRetryTimer();
        ClearFailure(FailureCodes.NavigationFailed, FailureCodes.WebViewProcessFailed, FailureCodes.PageHeartbeatTimeout, FailureCodes.PageRecoveryFailed);
        var wasRecovering = _recoveryPolicy.RecordSuccess(now);
        if (!wasRecovering) return;
        var duration = now - _recoveryStartedUtc;
        if (duration < TimeSpan.Zero) duration = TimeSpan.Zero;
        _stability.RecordRecoverySuccess(now, duration);
        PersistStability(now);
        DesktopLogger.Info($"画面恢复成功（第 {_recoveryAttemptNumber} 次，耗时 {(long)duration.TotalMilliseconds} ms）：{_recoveryReason}");
        ShowToast($"画面已自动恢复（第 {_recoveryAttemptNumber} 次恢复，耗时 {Math.Max(1, (int)Math.Round(duration.TotalSeconds))} 秒）；未完成的设备操作不会自动提交，请核对现场后重新操作。", seconds: 10);
    }

    private void EnterDegradedMode(PageRecoveryDecision decision, DateTime utcNow)
    {
        _recovering = false;
        _awaitingRecoveryConfirmation = false;
        _pendingRecovery = null;
        _stability.RecordDegraded(utcNow, decision.Reason, decision.Attempt);
        PersistStability(utcNow);
        DesktopLogger.Error("画面恢复进入降级状态：" + decision.Reason);
        RecordFailure(FailureCodes.PageRecoveryFailed, decision.Reason);
        var minutes = Math.Max(1, (int)Math.Round(_recoveryPolicy.DegradeCooldown.TotalMinutes));
        SetOverlay("画面多次恢复失败",
            $"10 分钟内已连续尝试 {decision.Attempt} 次恢复仍未成功（最近原因：{decision.Reason}）。\n"
            + $"处理建议：{DesktopRemediation.PageRecoveryFailedAdvice}\n"
            + $"已暂停自动恢复，{minutes} 分钟后自动重试；恢复过程不会自动提交未完成的设备操作。");
        ScheduleDegradeRetry();
    }

    private void ScheduleDegradeRetry()
    {
        CancelDegradeRetryTimer();
        var interval = Math.Max(1000, (int)_recoveryPolicy.DegradeCooldown.TotalMilliseconds);
        _degradeRetryTimer = new System.Windows.Forms.Timer { Interval = interval };
        _degradeRetryTimer.Tick += (_, _) =>
        {
            CancelDegradeRetryTimer();
            if (_shuttingDown || IsDisposed) return;
            if (!_connectivity.IsOnline)
            {
                // 仍离线时保持降级提示，等网络恢复或下一冷却周期再试。
                ScheduleDegradeRetry();
                return;
            }
            var now = DateTime.UtcNow;
            var decision = _recoveryPolicy.TryRetryAfterCooldown(now, "降级冷却期结束，自动重试恢复画面");
            if (decision.Strategy is PageRecoveryStrategy.Reload or PageRecoveryStrategy.RecreateWebView)
                _ = RunRecoveryAsync(decision, now);
        };
        _degradeRetryTimer.Start();
    }

    private void CancelDegradeRetryTimer()
    {
        if (_degradeRetryTimer is null) return;
        try { _degradeRetryTimer.Stop(); _degradeRetryTimer.Dispose(); } catch { /* 忽略 */ }
        _degradeRetryTimer = null;
    }

    private void StartParentWatchdog()
    {
        _parentTimer = new System.Windows.Forms.Timer { Interval = 5_000 };
        _parentTimer.Tick += (_, _) =>
        {
            try
            {
                using var parent = Process.GetProcessById(_parentProcessId);
                if (parent.HasExited) RequestExit(ExitCodes.Success);
            }
            catch (ArgumentException)
            {
                RequestExit(ExitCodes.Success);
            }
            catch
            {
                // 查询失败不退出，下一轮再试。
            }
        };
        _parentTimer.Start();
    }

    private void StartKeepAwake()
    {
        SleepPreventer.KeepAlive();
        _keepAwakeTimer = new System.Windows.Forms.Timer { Interval = 30_000 };
        _keepAwakeTimer.Tick += (_, _) => SleepPreventer.KeepAlive();
        _keepAwakeTimer.Start();
    }

    private void ConfirmExit()
    {
        var result = MessageBox.Show(
            this,
            "确定退出 SCADA 桌面客户端吗？",
            "SCADA 桌面客户端",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2);
        if (result == DialogResult.Yes) RequestExit(ExitCodes.Success);
    }

    private void RequestExit(int code)
    {
        if (_shuttingDown) return;
        _shuttingDown = true;
        if (code == ExitCodes.Configuration && !string.IsNullOrWhiteSpace(_fatalMessage))
            DesktopLaunchError.Write(_paths, _fatalMessage);
        ResultCode = code;
        _allowClose = true;
        try { Close(); } catch { /* 关闭阶段忽略异常 */ }
    }


    private void OnLicenseBlocked(string message)
    {
        if (_shuttingDown || IsDisposed) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(new Action(() => OnLicenseBlocked(message))); } catch { }
            return;
        }
        RecordFailure(FailureCodes.LicenseBlocked, string.IsNullOrWhiteSpace(message) ? "软件授权已到期或无效" : message);
        SetOverlay("软件授权已到期或无效", string.IsNullOrWhiteSpace(message)
            ? "网页接口已暂停，采集仍继续。请在授权页安装有效许可证后重新打开画面。"
            : message + "\n网页接口已暂停，采集仍继续。");
    }

    private void ShowPopupBlocked(string? url)
    {
        if (_shuttingDown || IsDisposed) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(new Action(() => ShowPopupBlocked(url))); } catch { }
            return;
        }
        _popupUrl = string.IsNullOrWhiteSpace(url) ? null : url;
        _popupDetail.Text = string.IsNullOrWhiteSpace(url)
            ? "桌面客户端不能打开新窗口。"
            : "桌面客户端不能打开新窗口：\n" + url;
        _popupOpenHere.Enabled = !string.IsNullOrWhiteSpace(url);
        _popupCopy.Enabled = !string.IsNullOrWhiteSpace(url);
        _popupBanner.Visible = true;
        _popupBanner.BringToFront();
    }

    private void HidePopupBanner()
    {
        _popupBanner.Visible = false;
        _popupUrl = null;
    }

    private void OpenPopupInCurrentWindow()
    {
        if (string.IsNullOrWhiteSpace(_popupUrl) || _core is null) return;
        if (!Uri.TryCreate(_popupUrl, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return;
        _core.Navigate(_popupUrl);
        HidePopupBanner();
    }

    private void CopyPopupUrl()
    {
        if (string.IsNullOrWhiteSpace(_popupUrl)) return;
        try
        {
            Clipboard.SetText(_popupUrl);
        }
        catch (Exception exception)
        {
            DesktopLogger.Warn("复制弹出地址失败：" + exception.Message);
        }
    }

    private void SetOverlay(string title, string? detail)
    {
        if (_shuttingDown || IsDisposed) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(new Action(() => SetOverlay(title, detail))); } catch { }
            return;
        }
        _overlayTitle.Text = title;
        _overlayDetail.Text = detail ?? string.Empty;
        _overlayLink.Visible = false;
        _overlay.Visible = true;
        _overlay.BringToFront();
    }

    private void ShowVersionBlock(VersionPolicy policy)
    {
        var reason = $"当前版本 {AppVersion.Current ?? "未知"}，最低要求 {policy.MinimumVersion ?? "未知"}";
        RecordFailure(FailureCodes.VersionBlocked, reason);
        UpdateRuntimeStatus(status => status.Policy = new DesktopPolicySnapshot
        {
            MinimumVersion = policy.MinimumVersion,
            LatestVersion = policy.LatestVersion,
            UpdateRequired = policy.UpdateRequired,
            UpdateAvailable = policy.UpdateAvailable
        });
        SetOverlay("客户端版本过低",
            $"{reason}。\n处理建议：{DesktopRemediation.VersionBlockedAdvice}");
        if (!string.IsNullOrWhiteSpace(policy.DownloadUrl)
            && Uri.TryCreate(policy.DownloadUrl, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            _overlayLink.Text = "打开下载页面";
            _overlayLink.Tag = uri.ToString();
            _overlayLink.Visible = true;
        }
    }

    private void OpenDownloadLink()
    {
        if (_overlayLink.Tag is string url) OpenExternal(url);
    }

    private static void OpenExternal(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return;
        }
        try { Process.Start(new ProcessStartInfo { FileName = uri.ToString(), UseShellExecute = true }); }
        catch (Exception exception) { DesktopLogger.Warn("打开外部链接失败：" + exception.Message); }
    }

    private void ShowToast(string message, int seconds = 5, string? link = null)
    {
        if (_shuttingDown || IsDisposed) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(new Action(() => ShowToast(message, seconds, link))); } catch { }
            return;
        }
        _toast.Text = message;
        _toast.Tag = link;
        _toast.LinkArea = link is null ? new LinkArea(0, 0) : new LinkArea(0, message.Length);
        _toast.Visible = true;
        _toast.BringToFront();
        _toastTimer?.Stop();
        _toastTimer?.Dispose();
        _toastTimer = new System.Windows.Forms.Timer { Interval = Math.Max(2, seconds) * 1000 };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer?.Stop();
            _toastTimer?.Dispose();
            _toastTimer = null;
            _toast.Visible = false;
        };
        _toastTimer.Start();
    }

    private async Task RefreshWorkstationMapCacheAsync(SessionData session)
    {
        if (_api is null || !string.Equals(_settings.Target.Kind, "workstation", StringComparison.OrdinalIgnoreCase)
            || _settings.Target.WorkstationId is not int id || id <= 0)
            return;
        try
        {
            var resolved = await _api.ResolveWorkstationAsync(id, session.Token, _lifetime.Token).ConfigureAwait(false);
            var map = resolved.Workstation.MonitorMap;
            var layoutCount = resolved.Layout?.Document?.Monitors?.Count ?? 0;
            var mapCount = map is { Count: > 0 } ? map.Max(item => item.LogicalIndex) + 1 : 0;
            var count = Math.Max(1, Math.Max(layoutCount, mapCount));
            string[]? names = null;
            if (map is { Count: > 0 })
            {
                names = new string[count];
                foreach (var item in map)
                {
                    if (item.LogicalIndex >= 0 && item.LogicalIndex < count && !string.IsNullOrWhiteSpace(item.DeviceName))
                        names[item.LogicalIndex] = item.DeviceName;
                }
            }
            WorkstationMonitorCache.Save(_paths, id, resolved.Workstation.LayoutId, count, names);
        }
        catch (Exception exception)
        {
            DesktopLogger.Warn("刷新工作站显示器映射失败：" + exception.Message);
        }
    }

    private HeartbeatPayload BuildHeartbeatPayload()
    {
        var kind = _settings.Target.Kind;
        var targetId = kind switch
        {
            "screen" => _settings.Target.ScreenId,
            "layout" => _settings.Target.LayoutId,
            "workstation" => _settings.Target.WorkstationId,
            _ => null
        };
        return new HeartbeatPayload(
            _clientId ?? string.Empty,
            Environment.MachineName,
            Environment.UserName,
            AppVersion.Current ?? "unknown",
            _webViewVersion,
            _bootId,
            kind,
            targetId,
            _settings.Target.TargetName,
            _settings.ConfigScope,
            _blockedReason,
            Screen.AllScreens
                .Select(item => new DesktopDisplayReport(item.DeviceName, item.Bounds.X, item.Bounds.Y, item.Bounds.Width, item.Bounds.Height, item.Primary))
                .Take(8)
                .ToList());
    }

    private void UpdateRuntimeStatus(Action<DesktopRuntimeStatus> update)
    {
        DesktopRuntimeStatusStore.Update(_paths.RuntimeStatusFile, update);
    }

    private void RecordFailure(string code, string? reason)
    {
        DesktopLogger.Warn($"记录失败原因 [{code}]：{reason}");
        UpdateRuntimeStatus(status =>
        {
            status.FailureCode = code;
            status.FailureReason = string.IsNullOrWhiteSpace(reason) ? code : reason;
            status.EffectiveServerUrl = _effectiveServerUrl;
            if (!string.IsNullOrWhiteSpace(_webViewVersion)) status.WebView2Version = _webViewVersion;
        });
    }

    private void ClearFailure(params string[] codes)
    {
        UpdateRuntimeStatus(status =>
        {
            if (string.IsNullOrWhiteSpace(status.FailureCode)) return;
            if (codes.Length == 0 || codes.Contains(status.FailureCode, StringComparer.OrdinalIgnoreCase))
            {
                status.FailureCode = null;
                status.FailureReason = null;
            }
        });
    }

    private static string ClassifyFatalFailure(string? message) =>
        DesktopLaunchError.IsInvalidCredentials(message) || DesktopLaunchError.IsMustChangePassword(message)
            ? FailureCodes.AuthFailed
            : FailureCodes.ConfigInvalid;

    /// <summary>切换主机或会话重登后要回到的页面：原路径与查询参数优先，不可用时回退默认目标。</summary>
    private string RestoreViewTarget(string? previousServerUrl)
    {
        var fallback = TargetUrl.Build(_settings, _effectiveServerUrl);
        var current = _lastViewUri?.ToString() ?? _core?.Source;
        return FailoverNavigation.Resolve(current, previousServerUrl, _effectiveServerUrl, fallback);
    }

    private void OnHeartbeatSucceeded(HeartbeatResult result)
    {
        var now = DateTime.UtcNow;
        UpdateRuntimeStatus(status =>
        {
            DesktopRuntimeStatusStore.AppendHeartbeat(status, now, true, result.HaRole, null);
            status.EffectiveServerUrl = _effectiveServerUrl;
            if (!string.IsNullOrWhiteSpace(result.Node)) status.HaNode = result.Node;
            if (!string.IsNullOrWhiteSpace(result.HaRole)) status.HaRole = result.HaRole;
            if (result.HeartbeatSeconds is >= 10 and <= 600) status.HeartbeatIntervalSeconds = result.HeartbeatSeconds;
            if (result.Policy is { } policy)
            {
                status.Policy = new DesktopPolicySnapshot
                {
                    MinimumVersion = policy.MinimumVersion,
                    LatestVersion = policy.LatestVersion,
                    UpdateRequired = policy.UpdateRequired,
                    UpdateAvailable = policy.UpdateAvailable
                };
            }
            if (status.FailureCode is FailureCodes.HeartbeatFailed or FailureCodes.Offline)
            {
                status.FailureCode = null;
                status.FailureReason = null;
            }
        });
    }

    private void OnHeartbeatFailed(string error)
    {
        var now = DateTime.UtcNow;
        UpdateRuntimeStatus(status =>
        {
            DesktopRuntimeStatusStore.AppendHeartbeat(status, now, false, status.HaRole, error);
            if (string.IsNullOrWhiteSpace(status.FailureCode) || status.FailureCode is FailureCodes.HeartbeatFailed or FailureCodes.Offline)
            {
                status.FailureCode = FailureCodes.HeartbeatFailed;
                status.FailureReason = error;
            }
        });
    }

    private void ShowFatal(string message, string? failureCode = null)
    {
        _fatalMessage = message;
        DesktopLogger.Error("客户端致命错误：" + message);
        if (failureCode is not null) RecordFailure(failureCode, message);
        try
        {
            var title = failureCode switch
            {
                FailureCodes.WebViewMissing or FailureCodes.WebViewUnsupported or FailureCodes.WebViewInitFailed => "WebView2 运行环境不可用",
                FailureCodes.ConfigInvalid => "桌面客户端配置无效",
                FailureCodes.AuthFailed => "登录凭据需要处理",
                _ => "客户端启动失败"
            };
            StartupDiagnosticsForm.ShowForFailure(_paths, title, message, failureCode, _settings);
        }
        catch
        {
            // 窗口已销毁时无法弹窗，交给日志和退出码。
        }
    }

    private static string SafeUri(string? value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)) return value ?? string.Empty;
        return uri.GetLeftPart(UriPartial.Path);
    }

    private static string DescribeWebError(CoreWebView2WebErrorStatus status) => status switch
    {
        CoreWebView2WebErrorStatus.HostNameNotResolved => "找不到服务器，请检查地址和 DNS 设置",
        CoreWebView2WebErrorStatus.CannotConnect => "无法连接服务器，请确认服务端已启动",
        CoreWebView2WebErrorStatus.ServerUnreachable => "网络不可达，请检查本机网络连接",
        CoreWebView2WebErrorStatus.Timeout => "连接服务器超时",
        CoreWebView2WebErrorStatus.ConnectionAborted or CoreWebView2WebErrorStatus.ConnectionReset
            or CoreWebView2WebErrorStatus.Disconnected => "与服务器的连接已断开",
        CoreWebView2WebErrorStatus.CertificateExpired
            or CoreWebView2WebErrorStatus.CertificateIsInvalid
            or CoreWebView2WebErrorStatus.CertificateCommonNameIsIncorrect
            or CoreWebView2WebErrorStatus.CertificateRevoked => "服务器证书不受信任，请先安装内部 CA 证书",
        CoreWebView2WebErrorStatus.OperationCanceled => "页面加载已取消",
        _ => $"页面加载失败（{status}）"
    };

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
