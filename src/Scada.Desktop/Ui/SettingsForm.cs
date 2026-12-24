using System.Diagnostics;
using System.Linq;
using Scada.Desktop.Api;
using Scada.Desktop.Configuration;

namespace Scada.Desktop.Ui;

/// <summary>
/// 首启向导与日常设置共用的窗口。只做“连接、登录、选目标、写配置”，
/// 真正的运行会话由客户端进程负责。
/// </summary>
internal sealed class SettingsForm : Form
{
    private readonly DesktopPaths _paths;
    private readonly SettingsStore _store;
    private readonly string[] _lockedFields;
    private readonly bool _managedAutostart;
    private readonly string? _existingCipher;
    private readonly string? _existingClientId;
    private readonly string? _existingScope;
    private readonly LocalServerSupervisionSettings _localServer;
    private readonly string _originalServerUrl;
    private readonly string? _originalUserName;
    private readonly string _originalKind;
    private readonly int? _originalScreenId;
    private readonly int? _originalLayoutId;
    private readonly int? _originalPlaylistId;
    private readonly int? _originalWorkstationId;

    private readonly TextBox _serverUrl = new();
    private readonly Button _connectButton = new() { Text = "测试连接", AutoSize = true };
    private readonly Label _siteInfo = new() { AutoSize = true, ForeColor = Color.FromArgb(80, 100, 120) };
    private readonly TextBox _userName = new();
    private readonly TextBox _password = new() { UseSystemPasswordChar = true };
    private readonly CheckBox _savePassword = new() { Text = "保存密码（Windows DPAPI 加密，仅当前用户可解密）", AutoSize = true, Checked = true };
    private readonly Button _loginButton = new() { Text = "登录并加载列表", AutoSize = true };
    private readonly Label _status = new() { AutoSize = true, MaximumSize = new Size(620, 0) };
    private readonly RadioButton _kindScreen = new() { Text = "单个组态画面", AutoSize = true, Checked = true };
    private readonly RadioButton _kindLayout = new() { Text = "运行布局", AutoSize = true };
    private readonly RadioButton _kindPlaylist = new() { Text = "Kiosk 播放列表", AutoSize = true };
    private readonly RadioButton _kindWorkstation = new() { Text = "按工作站自动加载", AutoSize = true };
    private readonly RadioButton _kindWorkspace = new() { Text = "多页面工作台", AutoSize = true };
    private readonly ComboBox _screenCombo = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 420 };
    private readonly ComboBox _layoutCombo = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 420 };
    private readonly ComboBox _playlistCombo = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 420 };
    private readonly Panel _layoutMonitorPanel = new() { AutoSize = true, Dock = DockStyle.Fill };
    private readonly ComboBox _workstationCombo = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 420 };
    private readonly CheckBox _monitorOnly = new() { Text = "默认以监视模式打开（播放列表若本身为监视模式，服务端会在播放期间禁止下发）", AutoSize = true, Checked = true };
    private readonly CheckBox _fullScreen = new() { Text = "全屏运行", AutoSize = true, Checked = true };
    private readonly ComboBox _monitorCombo = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 420 };
    private readonly CheckBox _autoStart = new() { Text = "Windows 登录后自动启动", AutoSize = true };
    private readonly CheckBox _keepAwake = new() { Text = "阻止系统休眠和关闭显示器", AutoSize = true, Checked = true };
    private readonly CheckBox _allowDownloads = new() { Text = "允许下载报表/导出文件", AutoSize = true };
    private readonly TextBox _downloadDirectory = new();
    private readonly Button _browseDirectory = new() { Text = "浏览…", AutoSize = true };
    private readonly Button _saveButton = new() { Text = "保存并启动", AutoSize = true };
    private readonly Button _cancelButton = new() { Text = "取消", AutoSize = true };
    private readonly Button _logsButton = new() { Text = "打开日志目录", AutoSize = true };
    private readonly Label _passwordHint = new() { AutoSize = true, ForeColor = Color.FromArgb(110, 125, 140) };
    private readonly Label _notice = new()
    {
        AutoSize = true,
        MaximumSize = new Size(660, 0),
        ForeColor = Color.FromArgb(80, 100, 120)
    };
    private readonly Label _demoNotice = new()
    {
        AutoSize = true,
        MaximumSize = new Size(660, 0),
        ForeColor = Color.FromArgb(80, 100, 120),
        Visible = false
    };
    private readonly Label _accountHint = new()
    {
        AutoSize = true,
        MaximumSize = new Size(620, 0),
        ForeColor = Color.FromArgb(110, 125, 140)
    };
    private readonly Label _loginStatus = new() { AutoSize = true, MaximumSize = new Size(620, 0) };
    private readonly TextBox _currentPassword = new() { UseSystemPasswordChar = true };
    private readonly TextBox _newPassword = new() { UseSystemPasswordChar = true };
    private readonly TextBox _confirmPassword = new() { UseSystemPasswordChar = true };
    private readonly Button _changePasswordButton = new() { Text = "修改密码并继续", AutoSize = true };
    private readonly Button _openBrowserButton = new() { Text = "打开浏览器登录页", AutoSize = true };
    private readonly Button _browserDoneButton = new() { Text = DesktopSettingsCopy.BrowserDoneButton, AutoSize = true };
    private readonly Label _browserHint = new()
    {
        AutoSize = true,
        MaximumSize = new Size(620, 0),
        ForeColor = Color.FromArgb(110, 125, 140)
    };
    private readonly Label _workspaceHint = new()
    {
        AutoSize = true,
        MaximumSize = new Size(620, 0),
        ForeColor = Color.FromArgb(80, 100, 120),
        Text = DesktopSettingsCopy.WorkspaceHintText(false),
        Visible = false
    };
    private readonly Label _screenLabel = NewLabel("组态画面");
    private readonly Label _layoutLabel = NewLabel("运行布局");
    private readonly Label _playlistLabel = NewLabel("播放列表");
    private readonly Label _workstationLabel = NewLabel("工作站");
    private readonly Label _downloadDirectoryLabel = NewLabel("下载目录");
    private Label? _launchErrorNotice;
    private readonly List<string> _missingSavedTargets = [];
    private bool _missingTargetsConfirmed;
    private readonly System.Windows.Forms.Timer _cooldownTimer = new() { Interval = 1000 };

    private readonly SettingsSessionPresenter _session = new();
    private ServerApiClient? _api;
    private bool _targetListsLoaded;
    private bool _busy;
    private bool _closing;
    private IReadOnlyList<ScreenSummary> _screens = [];
    private IReadOnlyList<LayoutSummary> _layouts = [];
    private IReadOnlyList<PlaylistSummary> _playlists = [];
    private IReadOnlyList<WorkstationSummary> _workstations = [];
    private string[]? _layoutMonitorDevices;
    private readonly string? _initialError;
    private bool _demoMode;

    public SettingsForm(DesktopPaths paths, SettingsStore store, DesktopSettings? existing, string? initialError, MachineSettings? machine = null)
    {
        _paths = paths;
        _store = store;
        _lockedFields = existing?.LockedFields ?? [];
        _managedAutostart = existing?.ManagedAutostart ?? false;
        _existingCipher = existing?.PasswordCipher;
        _existingClientId = existing?.ClientId;
        _existingScope = existing?.ConfigScope;
        _localServer = existing?.LocalServer ?? new LocalServerSupervisionSettings();
        _originalServerUrl = existing?.ServerUrl ?? "http://localhost:5080";
        _originalUserName = existing?.UserName;
        _originalKind = existing?.Target.Kind ?? "screen";
        _originalScreenId = existing?.Target.ScreenId;
        _originalLayoutId = existing?.Target.LayoutId;
        _originalPlaylistId = existing?.Target.PlaylistId;
        _originalWorkstationId = existing?.Target.WorkstationId;
        _layoutMonitorDevices = existing?.Target.LayoutMonitorDeviceNames;

        _initialError = initialError;
        _session.NoteLaunchError(initialError);

        Text = existing is null ? "SCADA 桌面客户端 - 首次配置" : "SCADA 桌面客户端 - 设置";
        Font = new Font("Microsoft YaHei UI", 9F);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = true;
        MinimizeBox = false;
        ShowInTaskbar = true;
        TopMost = !DesktopSettingsCopy.ShouldOpenWithoutTopMost(initialError);
        AutoScroll = false;
        MinimumSize = new Size(720, 520);
        ClientSize = new Size(760, 930);

        BuildUi(existing, initialError);
        PopulateMonitors(existing?.Display.MonitorDeviceName);
        ApplyExistingTarget(existing);
        UpdatePasswordHint();
        _status.Text = string.Empty;
        if (_session.RejectSavedCipher)
            SetLoginStatus(DesktopSettingsCopy.CredentialsRejectedHint, true);

        _connectButton.Click += ConnectButton_Click;
        _loginButton.Click += LoginButton_Click;
        _changePasswordButton.Click += ChangePasswordButton_Click;
        _openBrowserButton.Click += OpenBrowserButton_Click;
        _browserDoneButton.Click += BrowserDoneButton_Click;
        _saveButton.Click += SaveButton_Click;
        _cancelButton.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        _logsButton.Click += (_, _) => OpenLogsDirectory();
        _browseDirectory.Click += (_, _) => BrowseDownloadDirectory();
        _allowDownloads.CheckedChanged += (_, _) => UpdateDownloadControls();
        _kindScreen.CheckedChanged += (_, _) => UpdateTargetControls();
        _kindLayout.CheckedChanged += (_, _) => UpdateTargetControls();
        _kindPlaylist.CheckedChanged += (_, _) => UpdateTargetControls();
        _kindWorkstation.CheckedChanged += (_, _) => UpdateTargetControls();
        _layoutCombo.SelectedIndexChanged += (_, _) => { if (CurrentKind() == "layout") _ = RefreshLayoutMonitorsAsync(); };
        _monitorOnly.CheckedChanged += (_, _) => UpdateTargetControls();
        _kindWorkspace.CheckedChanged += (_, _) => UpdateTargetControls();
        _serverUrl.TextChanged += (_, _) => MarkConnectionDirty();
        _userName.TextChanged += (_, _) => MarkConnectionDirty();
        _password.TextChanged += (_, _) => MarkConnectionDirty();
        _cooldownTimer.Tick += CooldownTimer_Tick;

        UpdateTargetControls();
        UpdateButtons();
        ApplyLocks();
        UpdatePasswordChangeUi();
        UpdateDownloadControls();
        _ = ProbeSiteInfoAsync();
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        ApplyWorkingAreaLimit();
    }

    public DesktopSettings? SavedSettings { get; private set; }

    public bool UnsavedServerPasswordChange => _session.ServerPasswordUpdated && SavedSettings is null;

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (UnsavedServerPasswordChange && !_closing)
        {
            var answer = MessageBox.Show(
                this,
                DesktopSettingsCopy.UnsavedPasswordCloseMessage,
                "SCADA 桌面客户端",
                MessageBoxButtons.YesNoCancel,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button1);
            if (answer == DialogResult.Cancel)
            {
                e.Cancel = true;
                return;
            }
            if (answer == DialogResult.Yes && !TrySave())
            {
                e.Cancel = true;
                return;
            }
        }
        _closing = true;
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _closing = true;
            _cooldownTimer.Dispose();
            _api?.Dispose();
        }
        base.Dispose(disposing);
    }

    private void BuildUi(DesktopSettings? existing, string? initialError)
    {
        var shell = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Padding = new Padding(0)
        };
        shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        shell.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var scroll = new Panel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            Padding = new Padding(0)
        };
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            Padding = new Padding(16)
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        for (var i = 0; i < 6; i++) root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        root.Controls.Add(BuildNotice(initialError), 0, 0);
        root.Controls.Add(BuildConnectionGroup(), 0, 1);
        root.Controls.Add(BuildAccountGroup(), 0, 2);
        root.Controls.Add(BuildTargetGroup(), 0, 3);
        root.Controls.Add(BuildOptionsGroup(), 0, 4);
        root.Controls.Add(BuildDownloadGroup(), 0, 5);
        scroll.Controls.Add(root);
        shell.Controls.Add(scroll, 0, 0);
        shell.Controls.Add(BuildButtons(), 0, 1);
        Controls.Add(shell);
    }

    private void ApplyWorkingAreaLimit()
    {
        var area = Screen.FromControl(this).WorkingArea;
        MaximumSize = area.Size;
        var width = Math.Min(Math.Max(Width, MinimumSize.Width), area.Width);
        var height = Math.Min(Height, area.Height);
        height = Math.Max(height, MinimumSize.Height);
        Size = new Size(width, height);
        var left = area.Left + Math.Max(0, (area.Width - Width) / 2);
        var top = area.Top + Math.Max(0, (area.Height - Height) / 2);
        Location = new Point(left, top);
    }

    private Control BuildNotice(string? initialError)
    {
        var panel = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, 8)
        };
        _notice.Text = DesktopSettingsCopy.Notice(null, false);
        panel.Controls.Add(_notice);
        panel.Controls.Add(_demoNotice);
        if (_lockedFields.Length > 0 || _managedAutostart)
        {
            panel.Controls.Add(new Label
            {
                AutoSize = true,
                MaximumSize = new Size(660, 0),
                ForeColor = Color.FromArgb(170, 110, 20),
                Text = "部分选项由管理员统一配置，已锁定，不能在此修改。"
            });
        }
        if (!string.IsNullOrWhiteSpace(initialError))
        {
            _launchErrorNotice = new Label
            {
                AutoSize = true,
                MaximumSize = new Size(660, 0),
                ForeColor = Color.FromArgb(180, 60, 60),
                Text = DesktopLaunchError.SanitizeForSettings(initialError)
            };
            panel.Controls.Add(_launchErrorNotice);
        }
        _status.AutoSize = true;
        _status.MaximumSize = new Size(660, 0);
        _status.Margin = new Padding(0, 8, 0, 0);
        panel.Controls.Add(_status);
        return panel;
    }

    private Control BuildConnectionGroup()
    {
        var group = NewGroup("服务器");
        var table = NewGrid(3);
        table.Controls.Add(NewLabel("服务器地址"), 0, 0);
        table.Controls.Add(_serverUrl, 1, 0);
        _serverUrl.Dock = DockStyle.Fill;
        _serverUrl.PlaceholderText = "http://192.168.1.10:5080";
        table.Controls.Add(_connectButton, 2, 0);
        table.Controls.Add(_siteInfo, 1, 1);
        table.SetColumnSpan(_siteInfo, 2);
        group.Controls.Add(table);
        return group;
    }

    private Control BuildAccountGroup()
    {
        var group = NewGroup("登录账号");
        var table = NewGrid(3);
        table.Controls.Add(_accountHint, 0, 0);
        table.SetColumnSpan(_accountHint, 3);
        table.Controls.Add(NewLabel("用户名"), 0, 1);
        table.Controls.Add(_userName, 1, 1);
        _userName.Dock = DockStyle.Fill;
        table.Controls.Add(NewLabel("密码"), 0, 2);
        table.Controls.Add(_password, 1, 2);
        _password.Dock = DockStyle.Fill;
        table.Controls.Add(_loginButton, 2, 2);
        table.Controls.Add(_savePassword, 1, 3);
        table.SetColumnSpan(_savePassword, 2);
        table.Controls.Add(_passwordHint, 1, 4);
        table.SetColumnSpan(_passwordHint, 2);
        table.Controls.Add(_loginStatus, 1, 5);
        table.SetColumnSpan(_loginStatus, 2);
        var changePanel = BuildPasswordChangePanel();
        table.Controls.Add(changePanel, 0, 6);
        table.SetColumnSpan(changePanel, 3);
        group.Controls.Add(table);
        return group;
    }

    private Control BuildPasswordChangePanel()
    {
        var table = new TableLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            Margin = new Padding(0, 8, 0, 0)
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110F));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150F));
        table.Controls.Add(NewLabel("当前密码"), 0, 0);
        table.Controls.Add(_currentPassword, 1, 0);
        _currentPassword.Dock = DockStyle.Fill;
        table.Controls.Add(NewLabel("新密码"), 0, 1);
        table.Controls.Add(_newPassword, 1, 1);
        _newPassword.Dock = DockStyle.Fill;
        table.Controls.Add(NewLabel("确认新密码"), 0, 2);
        table.Controls.Add(_confirmPassword, 1, 2);
        _confirmPassword.Dock = DockStyle.Fill;
        table.Controls.Add(_changePasswordButton, 2, 2);
        table.Controls.Add(_openBrowserButton, 1, 3);
        table.Controls.Add(_browserDoneButton, 1, 4);
        table.SetColumnSpan(_browserDoneButton, 2);
        table.Controls.Add(_browserHint, 1, 5);
        table.SetColumnSpan(_browserHint, 2);
        table.Name = "passwordChangePanel";
        return table;
    }

    private Control BuildTargetGroup()
    {
        var group = NewGroup("显示内容");
        var table = NewGrid(3);
        var kinds = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false };
        kinds.Controls.Add(_kindScreen);
        kinds.Controls.Add(_kindLayout);
        kinds.Controls.Add(_kindPlaylist);
        kinds.Controls.Add(_kindWorkstation);
        kinds.Controls.Add(_kindWorkspace);
        table.Controls.Add(kinds, 0, 0);
        table.SetColumnSpan(kinds, 3);

        table.Controls.Add(_workspaceHint, 0, 1);
        table.SetColumnSpan(_workspaceHint, 3);
        table.Controls.Add(_screenLabel, 0, 2);
        table.Controls.Add(_screenCombo, 1, 2);
        table.Controls.Add(_layoutLabel, 0, 3);
        table.Controls.Add(_layoutCombo, 1, 3);
        table.Controls.Add(_playlistLabel, 0, 4);
        table.Controls.Add(_playlistCombo, 1, 4);
        table.Controls.Add(_workstationLabel, 0, 5);
        table.Controls.Add(_workstationCombo, 1, 5);
        table.Controls.Add(_monitorOnly, 1, 6);
        table.SetColumnSpan(_monitorOnly, 2);
        table.Controls.Add(_layoutMonitorPanel, 1, 7);
        table.SetColumnSpan(_layoutMonitorPanel, 2);
        group.Controls.Add(table);
        return group;
    }

    private Control BuildOptionsGroup()
    {
        var group = NewGroup("显示与启动");
        var table = NewGrid(3);
        table.Controls.Add(_fullScreen, 0, 0);
        table.SetColumnSpan(_fullScreen, 2);
        table.Controls.Add(NewLabel("显示器"), 0, 1);
        table.Controls.Add(_monitorCombo, 1, 1);
        table.Controls.Add(_autoStart, 0, 2);
        table.SetColumnSpan(_autoStart, 2);
        table.Controls.Add(_keepAwake, 0, 3);
        table.SetColumnSpan(_keepAwake, 2);
        group.Controls.Add(table);
        return group;
    }

    private Control BuildDownloadGroup()
    {
        var group = NewGroup("导出与下载");
        var table = NewGrid(3);
        table.Controls.Add(_allowDownloads, 0, 0);
        table.SetColumnSpan(_allowDownloads, 3);
        table.Controls.Add(_downloadDirectoryLabel, 0, 1);
        table.Controls.Add(_downloadDirectory, 1, 1);
        _downloadDirectory.Dock = DockStyle.Fill;
        _downloadDirectory.PlaceholderText = "留空使用用户下载目录";
        table.Controls.Add(_browseDirectory, 2, 1);
        group.Controls.Add(table);
        return group;
    }

    private Control BuildButtons()
    {
        var panel = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            Dock = DockStyle.Fill,
            AutoSize = true,
            Margin = new Padding(0, 12, 0, 0)
        };
        panel.Padding = new Padding(16, 8, 16, 12);
        panel.Margin = new Padding(0);
        panel.Controls.Add(_saveButton);
        panel.Controls.Add(_cancelButton);
        panel.Controls.Add(_logsButton);
        return panel;
    }

    private static GroupBox NewGroup(string title) => new()
    {
        Text = title,
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        Dock = DockStyle.Fill,
        Padding = new Padding(12),
        Margin = new Padding(0, 0, 0, 10)
    };

    private static TableLayoutPanel NewGrid(int columns)
    {
        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = columns,
            RowCount = 8
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110F));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        if (columns > 2) table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150F));
        return table;
    }

    private static Label NewLabel(string text) => new()
    {
        Text = text,
        AutoSize = true,
        Anchor = AnchorStyles.Left,
        Margin = new Padding(0, 6, 8, 6)
    };

    private void PopulateMonitors(string? selectedDeviceName)
    {
        var options = Screen.AllScreens
            .Select((screen, index) => new MonitorOption(
                screen.DeviceName,
                $"{(screen.Primary ? "主显示器" : $"显示器 {index + 1}")}  {screen.Bounds.Width}×{screen.Bounds.Height}"))
            .ToList();
        _monitorCombo.Items.Clear();
        foreach (var option in options) _monitorCombo.Items.Add(option);
        var selected = options.FirstOrDefault(option =>
            string.Equals(option.DeviceName, selectedDeviceName, StringComparison.OrdinalIgnoreCase));
        _monitorCombo.SelectedItem = selected ?? options.FirstOrDefault();
    }

    private void ApplyExistingTarget(DesktopSettings? existing)
    {
        if (existing is null)
        {
            _kindScreen.Checked = true;
            _fullScreen.Checked = true;
            _keepAwake.Checked = true;
            _savePassword.Checked = true;
            return;
        }
        switch (existing.Target.Kind)
        {
            case "layout": _kindLayout.Checked = true; break;
            case "playlist": _kindPlaylist.Checked = true; break;
            case "workstation": _kindWorkstation.Checked = true; break;
            case "workspace": _kindWorkspace.Checked = true; break;
            default: _kindScreen.Checked = true; break;
        }
        _monitorOnly.Checked = existing.Target.MonitorOnly;
        _fullScreen.Checked = existing.Display.FullScreen;
        _keepAwake.Checked = existing.KeepAwake;
        _autoStart.Checked = existing.AutoStart;
        _savePassword.Checked = existing.SavePassword;
        _allowDownloads.Checked = existing.AllowDownloads;
        _downloadDirectory.Text = existing.DownloadDirectory ?? string.Empty;
        _serverUrl.Text = existing.ServerUrl;
        _userName.Text = existing.UserName ?? string.Empty;

        if (existing.Target.ScreenId is int screenId) _screenCombo.Items.Add(new ScreenOption(screenId, $"当前画面 #{screenId}（登录后刷新名称）"));
        if (existing.Target.LayoutId is int layoutId) _layoutCombo.Items.Add(new LayoutOption(layoutId, $"当前布局 #{layoutId}（登录后刷新名称）"));
        if (existing.Target.PlaylistId is int playlistId) _playlistCombo.Items.Add(new PlaylistOption(playlistId, $"当前播放列表 #{playlistId}（登录后刷新名称）"));
        if (existing.Target.WorkstationId is int stationId)
        {
            _workstationCombo.Items.Add(new WorkstationOption(stationId, existing.Target.WorkstationName ?? $"工作站 #{stationId}", $"当前工作站 #{stationId}（登录后刷新名称）"));
        }
        _screenCombo.SelectedIndex = _screenCombo.Items.Count > 0 ? 0 : -1;
        _layoutCombo.SelectedIndex = _layoutCombo.Items.Count > 0 ? 0 : -1;
        _playlistCombo.SelectedIndex = _playlistCombo.Items.Count > 0 ? 0 : -1;
        _workstationCombo.SelectedIndex = _workstationCombo.Items.Count > 0 ? 0 : -1;
    }

    private void UpdateTargetControls()
    {
        var kind = CurrentKind();
        var locked = IsLocked("target");
        var screen = kind == "screen";
        var layout = kind == "layout";
        var playlist = kind == "playlist";
        var station = kind == "workstation";
        var workspace = kind == "workspace";
        var bindWorkstation = screen && _monitorOnly.Checked;
        _workspaceHint.Text = DesktopSettingsCopy.WorkspaceHintText(_session.MustChangePending);
        _workspaceHint.Visible = workspace;
        _screenLabel.Visible = screen;
        _screenCombo.Visible = screen;
        _layoutLabel.Visible = layout;
        _layoutCombo.Visible = layout;
        _playlistLabel.Visible = playlist;
        _playlistCombo.Visible = playlist;
        _workstationLabel.Visible = station || bindWorkstation;
        _workstationCombo.Visible = station || bindWorkstation;
        _monitorOnly.Visible = screen || playlist;
        _screenCombo.Enabled = !locked && screen;
        _monitorOnly.Enabled = !locked && (screen || playlist);
        _layoutCombo.Enabled = !locked && layout;
        _playlistCombo.Enabled = !locked && playlist;
        _workstationCombo.Enabled = !locked && (station || bindWorkstation);
        _layoutMonitorPanel.Visible = layout;
        if (screen) EnsureOptionalWorkstationChoice();
        if (kind == "layout") _ = RefreshLayoutMonitorsAsync();
        UpdateAccountCopy();
        if (_targetListsLoaded)
        {
            if (_missingSavedTargets.Count > 0 && !_missingTargetsConfirmed)
                SetStatus(DesktopSettingsCopy.MissingSavedTargetsMessage(_missingSavedTargets), true);
            else
                ApplyTargetListLoadStatus();
        }
    }

    private bool IsLocked(string field) =>
        _lockedFields.Contains(field, StringComparer.OrdinalIgnoreCase);

    private async Task RefreshLayoutMonitorsAsync()
    {
        if (_api is null || CurrentKind() != "layout" || _layoutCombo.SelectedItem is not LayoutOption option)
        {
            RebuildLayoutMonitorRows(1, _layoutMonitorDevices);
            return;
        }
        try
        {
            var session = TryCurrentToken();
            if (session is null)
            {
                RebuildLayoutMonitorRows(_layoutMonitorDevices?.Length ?? 1, _layoutMonitorDevices);
                return;
            }
            var detail = await _api.GetLayoutAsync(option.Id, session);
            if (_closing || IsDisposed) return;
            var count = Math.Max(1, detail.Document?.Monitors?.Count ?? _layoutMonitorDevices?.Length ?? 1);
            RebuildLayoutMonitorRows(count, _layoutMonitorDevices);
        }
        catch
        {
            if (!_closing && !IsDisposed) RebuildLayoutMonitorRows(_layoutMonitorDevices?.Length ?? 1, _layoutMonitorDevices);
        }
    }

    private string? TryCurrentToken()
    {
        // 登录成功后的 token 存在 ServerApiClient 会话中；设置窗通过最近一次登录列表即可。
        return _session.LastToken;
    }

    private int LayoutMonitorCount() => Math.Max(1, _layoutMonitorPanel.Controls.OfType<ComboBox>().Count());

    private string[] CurrentLayoutMonitorDevices()
    {
        return _layoutMonitorPanel.Controls.OfType<ComboBox>()
            .Select(box => (box.SelectedItem as MonitorOption)?.DeviceName ?? "")
            .ToArray();
    }

    private void RebuildLayoutMonitorRows(int count, string[]? selected)
    {
        _layoutMonitorPanel.Controls.Clear();
        var table = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Dock = DockStyle.Fill };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (var i = 0; i < count; i++)
        {
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            table.Controls.Add(new Label { Text = $"逻辑显示器 {i + 1}", AutoSize = true, Anchor = AnchorStyles.Left }, 0, i);
            var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 360, Tag = i };
            combo.Items.Add(new MonitorOption("", "自动分配"));
            foreach (var screen in Screen.AllScreens)
            {
                var index = combo.Items.Count;
                combo.Items.Add(new MonitorOption(screen.DeviceName, $"{(screen.Primary ? "主显示器" : "显示器")} {screen.DeviceName}  {screen.Bounds.Width}×{screen.Bounds.Height}"));
            }
            var want = selected is not null && i < selected.Length ? selected[i] : null;
            var match = combo.Items.Cast<MonitorOption>().ToList().FindIndex(item => !string.IsNullOrWhiteSpace(want) && string.Equals(item.DeviceName, want, StringComparison.OrdinalIgnoreCase));
            combo.SelectedIndex = match >= 0 ? match : 0;
            table.Controls.Add(combo, 1, i);
        }
        _layoutMonitorPanel.Controls.Add(table);
        _layoutMonitorDevices = CurrentLayoutMonitorDevices();
    }


    private void ApplyLocks()
    {
        if (_lockedFields.Length == 0 && !_managedAutostart) return;
        if (IsLocked("serverUrl")) _serverUrl.Enabled = false;
        if (IsLocked("userName")) _userName.Enabled = false;
        if (IsLocked("target"))
        {
            _kindScreen.Enabled = false;
            _kindLayout.Enabled = false;
            _kindPlaylist.Enabled = false;
            _kindWorkstation.Enabled = false;
            _kindWorkspace.Enabled = false;
        }
        if (IsLocked("display"))
        {
            _fullScreen.Enabled = false;
            _monitorCombo.Enabled = false;
        }
        if (IsLocked("autoStart") || _managedAutostart)
        {
            _autoStart.Enabled = false;
            if (_managedAutostart) _autoStart.Text = "Windows 登录后自动启动（由安装程序管理）";
        }
        if (IsLocked("allowDownloads")) _allowDownloads.Enabled = false;
        if (IsLocked("downloadDirectory"))
        {
            _downloadDirectory.Enabled = false;
            _browseDirectory.Enabled = false;
        }
        UpdateDownloadControls();
    }

    private void UpdateDownloadControls()
    {
        if (_closing || IsDisposed) return;
        var enabled = _allowDownloads.Checked && !IsLocked("downloadDirectory");
        _downloadDirectoryLabel.Visible = _allowDownloads.Checked;
        _downloadDirectory.Visible = _allowDownloads.Checked;
        _browseDirectory.Visible = _allowDownloads.Checked;
        _downloadDirectory.Enabled = enabled;
        _browseDirectory.Enabled = enabled;
    }

    private void BrowseDownloadDirectory()
    {
        if (IsLocked("downloadDirectory")) return;
        using var dialog = new FolderBrowserDialog { Description = "选择下载目录", ShowNewFolderButton = true };
        if (!string.IsNullOrWhiteSpace(_downloadDirectory.Text)) dialog.SelectedPath = _downloadDirectory.Text;
        if (dialog.ShowDialog(this) == DialogResult.OK) _downloadDirectory.Text = dialog.SelectedPath;
    }

    private string CurrentKind() =>
        _kindLayout.Checked ? "layout" : _kindPlaylist.Checked ? "playlist" : _kindWorkstation.Checked ? "workstation" : _kindWorkspace.Checked ? "workspace" : "screen";

    private void MarkConnectionDirty()
    {
        var urlChanged = !string.Equals(_serverUrl.Text.Trim(), _originalServerUrl, StringComparison.OrdinalIgnoreCase);
        var userChanged = !string.Equals(_userName.Text.Trim(), _originalUserName ?? string.Empty, StringComparison.Ordinal);
        if (_session.MarkConnectionEdited(urlChanged, userChanged, _password.Text.Length > 0))
            SetStatus("连接信息已修改，请重新登录并加载列表。", true);
    }

    private async void ConnectButton_Click(object? sender, EventArgs e)
    {
        if (!SettingsValidator.TryNormalizeServerUrl(_serverUrl.Text, out var url, out var error))
        {
            SetStatus(error, true);
            return;
        }
        _serverUrl.Text = url;
        SetBusy(true);
        try
        {
            using var probe = new ServerApiClient(url);
            var info = await probe.GetSiteInfoAsync();
            if (_closing || IsDisposed) return;
            ApplySiteInfo(info);
            if (await TryEnterDemoSessionAsync(probe)) return;
            SetStatus("服务器连接正常，请继续登录。", false);
        }
        catch (ApiException exception)
        {
            _siteInfo.Text = "连接失败";
            SetStatus(exception.Message, true);
        }
        catch (Exception exception)
        {
            _siteInfo.Text = "连接失败";
            SetStatus("连接失败：" + exception.Message, true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void LoginButton_Click(object? sender, EventArgs e)
    {
        if (!SettingsValidator.TryNormalizeServerUrl(_serverUrl.Text, out var url, out var error))
        {
            SetStatus(error, true);
            return;
        }
        _serverUrl.Text = url;
        var userName = _userName.Text.Trim();
        if (userName.Length == 0)
        {
            SetStatus("请填写用户名", true);
            return;
        }
        SetBusy(true);
        try
        {
            _api?.Dispose();
            _api = new ServerApiClient(url);
            if (_demoMode && await TryEnterDemoSessionAsync(_api)) return;

            var resolved = _session.ResolveLoginPassword(_password.Text, userName, _originalUserName, _existingCipher);
            if (resolved.Error is not null)
            {
                SetStatus(resolved.Error, true);
                return;
            }
            var password = resolved.Password ?? string.Empty;
            var result = await _api.LoginAsync(userName, password);
            if (_closing || IsDisposed) return;
            var transition = _session.ApplyLogin(result, _password.Text, password);
            if (transition.Cooldown is { } cooldown) StartLoginCooldown(cooldown);
            switch (transition.Effect)
            {
                case LoginUiEffect.SignedIn:
                    ClearLaunchErrorNotice();
                    SetLoginStatus($"登录成功：{userName}", false);
                    await LoadTargetListsAsync(result.Session!.Token);
                    UpdatePasswordChangeUi();
                    break;
                case LoginUiEffect.MustChange:
                    EnterMustChangePassword(result.Session, password);
                    break;
                case LoginUiEffect.InvalidAwaitingNewPassword:
                    EnterAwaitingNewPassword();
                    break;
                default:
                    SetStatus(result.Message, true);
                    if (transition.Effect == LoginUiEffect.InvalidCredentials) UpdatePasswordHint();
                    break;
            }
        }
        catch (Exception exception)
        {
            _session.FailAuthentication();
            SetStatus("登录失败：" + exception.Message, true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task LoadTargetListsAsync(string token)
    {
        if (_api is null) return;
        _session.RememberToken(token);
        try
        {
            var screensTask = _api.GetScreensAsync(token);
            var layoutsTask = _api.GetLayoutsAsync(token);
            var playlistsTask = _api.GetPlaylistsAsync(token);
            var stationsTask = _api.GetWorkstationsAsync(token);
            await Task.WhenAll(screensTask, layoutsTask, playlistsTask, stationsTask);
            if (_closing || IsDisposed) return;
            _screens = await screensTask;
            _layouts = await layoutsTask;
            _playlists = await playlistsTask;
            _workstations = await stationsTask;

            _missingSavedTargets.Clear();
            _missingTargetsConfirmed = false;
            FillCombo(_screenCombo, _screens.Select(row => new ScreenOption(row.Id, row.Name ?? $"画面 #{row.Id}")), "组态画面");
            FillCombo(_layoutCombo, _layouts.Select(row => new LayoutOption(row.Id, row.Name ?? $"布局 #{row.Id}")), "运行布局");
            FillCombo(_playlistCombo, _playlists.Select(row => new PlaylistOption(row.Id, row.Name ?? $"播放列表 #{row.Id}")), "播放列表");
            FillWorkstationCombo();

            _targetListsLoaded = true;
            if (_missingSavedTargets.Count > 0)
                SetStatus(DesktopSettingsCopy.MissingSavedTargetsMessage(_missingSavedTargets), true);
            else
                ApplyTargetListLoadStatus();
        }
        catch (ApiException exception)
        {
            if (_closing || IsDisposed) return;
            _session.FailAuthentication();
            SetStatus(exception.Message, true);
        }
        catch (Exception exception)
        {
            if (_closing || IsDisposed) return;
            _session.FailAuthentication();
            SetStatus("加载列表失败：" + exception.Message, true);
        }
    }

    private void FillCombo<T>(ComboBox combo, IEnumerable<T> items, string targetName) where T : IOption
    {
        var selectedId = (combo.SelectedItem as IOption)?.Id;
        var list = items.ToList();
        combo.BeginUpdate();
        combo.Items.Clear();
        foreach (var item in list) combo.Items.Add(item);
        combo.EndUpdate();
        if (selectedId is int id)
        {
            var index = list.FindIndex(item => item.Id == id);
            if (index >= 0)
            {
                combo.SelectedIndex = index;
                return;
            }
            combo.SelectedIndex = -1;
            _missingSavedTargets.Add($"{targetName} #{id}");
            return;
        }
        combo.SelectedIndex = list.Count > 0 ? 0 : -1;
    }

    private void FillWorkstationCombo()
    {
        var allowUnbound = CurrentKind() != "workstation";
        var selected = _workstationCombo.SelectedItem as WorkstationOption;
        int? previousId = selected is { Unbound: false, Id: > 0 } ? selected.Id : null;
        if (previousId is null && _originalWorkstationId is int saved && saved > 0
            && (_originalKind == "workstation" || _originalKind == "screen"))
            previousId = saved;

        _workstationCombo.BeginUpdate();
        _workstationCombo.Items.Clear();
        if (allowUnbound)
            _workstationCombo.Items.Add(new WorkstationOption(0, string.Empty, DesktopSettingsCopy.UnboundWorkstationLabel, Unbound: true));
        foreach (var row in _workstations)
        {
            var layout = _layouts.FirstOrDefault(item => item.Id == row.LayoutId);
            var layoutText = row.LayoutId is null ? "未分配布局" : layout?.Name ?? $"布局 #{row.LayoutId}（未发布）";
            _workstationCombo.Items.Add(new WorkstationOption(row.Id, row.Name, $"{row.Name}（{layoutText}）{(row.AllowControl ? string.Empty : "，只监视")}"));
        }
        _workstationCombo.EndUpdate();

        if (previousId is int id)
        {
            var index = -1;
            for (var i = 0; i < _workstationCombo.Items.Count; i++)
            {
                if (_workstationCombo.Items[i] is WorkstationOption option && !option.Unbound && option.Id == id)
                {
                    index = i;
                    break;
                }
            }
            if (index >= 0)
            {
                _workstationCombo.SelectedIndex = index;
                return;
            }
            _missingSavedTargets.Add($"工作站 #{id}");
            _workstationCombo.SelectedIndex = allowUnbound ? 0 : -1;
            return;
        }

        if (allowUnbound)
            _workstationCombo.SelectedIndex = 0;
        else
            _workstationCombo.SelectedIndex = _workstations.Count > 0 ? 0 : -1;
    }

    private void EnsureOptionalWorkstationChoice()
    {
        var kind = CurrentKind();
        var unbound = _workstationCombo.Items.OfType<WorkstationOption>().FirstOrDefault(item => item.Unbound);
        if (kind == "screen" && _monitorOnly.Checked)
        {
            if (unbound is null)
            {
                unbound = new WorkstationOption(0, string.Empty, DesktopSettingsCopy.UnboundWorkstationLabel, Unbound: true);
                _workstationCombo.Items.Insert(0, unbound);
            }
            if (_workstationCombo.SelectedItem is null && unbound is not null)
                _workstationCombo.SelectedItem = unbound;
            return;
        }
        if (kind == "workstation" && unbound is not null)
        {
            var wasUnbound = _workstationCombo.SelectedItem is WorkstationOption selected && selected.Unbound;
            _workstationCombo.Items.Remove(unbound);
            if (wasUnbound) _workstationCombo.SelectedIndex = -1;
        }
    }

    private void SaveButton_Click(object? sender, EventArgs e)
    {
        if (TrySave()) Close();
    }

    private bool TrySave()
    {
        if (_busy) return false;
        try
        {
            if (_session.MustChangePending)
            {
                SetStatus(DesktopSettingsCopy.MustChangeLoginStatus, true);
                SetLoginStatus(DesktopSettingsCopy.MustChangeLoginStatus, true);
                return false;
            }
            if (!SettingsValidator.TryNormalizeServerUrl(_serverUrl.Text, out var url, out var error))
            {
                SetStatus(error, true);
                return false;
            }
            var userName = _userName.Text.Trim();
            var kind = CurrentKind();
            var screenId = (_screenCombo.SelectedItem as ScreenOption)?.Id;
            var layoutId = (_layoutCombo.SelectedItem as LayoutOption)?.Id;
            var playlistId = (_playlistCombo.SelectedItem as PlaylistOption)?.Id;
            var station = _workstationCombo.SelectedItem as WorkstationOption;
            if (station is { Unbound: true } || station is { Id: <= 0 }) station = null;
            var bound = station is null ? null : _workstations.FirstOrDefault(row => row.Id == station.Id);
            var decision = _session.EvaluateSave(SaveDraft(url, userName, kind, screenId, layoutId, playlistId, station, bound, _missingTargetsConfirmed));
            if (decision.Block == SettingsSaveBlock.ConfirmMissingTargets)
            {
                var answer = MessageBox.Show(
                    this,
                    DesktopSettingsCopy.MissingSavedTargetsConfirm,
                    "SCADA 桌面客户端",
                    MessageBoxButtons.YesNoCancel,
                    MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2);
                if (answer != DialogResult.Yes) return false;
                _missingTargetsConfirmed = true;
                decision = _session.EvaluateSave(SaveDraft(url, userName, kind, screenId, layoutId, playlistId, station, bound, true));
            }
            if (decision.Block != SettingsSaveBlock.None)
            {
                if (decision.Error is not null)
                {
                    SetStatus(decision.Error, true);
                    if (decision.MirrorOnLoginStatus) SetLoginStatus(decision.Error, true);
                }
                return false;
            }
            var passwordCipher = decision.Cipher switch
            {
                PasswordCipherChoice.Omit => null,
                PasswordCipherChoice.KeepExisting => _existingCipher,
                _ => PasswordProtector.Protect(decision.PlainPassword!)
            };
            var settings = new DesktopSettings
            {
                ServerUrl = url,
                UserName = userName,
                SavePassword = _savePassword.Checked,
                PasswordCipher = passwordCipher,
                Target = new DesktopTarget
                {
                    Kind = kind,
                    ScreenId = kind == "screen" ? screenId : null,
                    LayoutId = kind == "layout" ? layoutId : null,
                    PlaylistId = kind == "playlist" ? playlistId : null,
                    LayoutMonitorCount = kind == "layout" ? LayoutMonitorCount() : null,
                    LayoutMonitorDeviceNames = kind == "layout" ? CurrentLayoutMonitorDevices() : null,
                    WorkstationId = kind == "workstation" || kind == "screen" && _monitorOnly.Checked ? station?.Id : null,
                    WorkstationName = kind == "workstation" || kind == "screen" && _monitorOnly.Checked ? station?.Name : null,
                    TargetName = kind == "playlist" ? (_playlistCombo.SelectedItem as PlaylistOption)?.Label : kind == "workspace" ? "多页面工作台" : null,
                    MonitorOnly = (kind == "screen" || kind == "playlist") && (_monitorOnly.Checked
                        || kind == "playlist" && _playlists.Any(row => row.Id == playlistId && row.MonitorOnly))
                },
                Display = new DesktopDisplay
                {
                    FullScreen = _fullScreen.Checked,
                    MonitorDeviceName = (_monitorCombo.SelectedItem as MonitorOption)?.DeviceName
                },
                KeepAwake = _keepAwake.Checked,
                AutoStart = _autoStart.Checked,
                AllowDownloads = _allowDownloads.Checked,
                DownloadDirectory = string.IsNullOrWhiteSpace(_downloadDirectory.Text) ? null : _downloadDirectory.Text.Trim(),
                LocalServer = _localServer,
                ClientId = _existingClientId,
                ManagedAutostart = _managedAutostart,
                ConfigScope = _existingScope,
                LockedFields = _lockedFields
            };

            var validation = SettingsValidator.Validate(settings, requirePassword: true);
            if (validation is not null)
            {
                SetStatus(validation, true);
                return false;
            }

            // 机器锁定的字段保留用户层原值：界面显示的是合并结果，整份保存会让管理员
            // 下发的 serverUrl/target 沉淀成用户自己的设置（撤掉策略后终端仍按旧目标跑）。
            var userLayer = _store.Load(out _);
            if (userLayer is null)
            {
                _store.Save(settings);
            }
            else
            {
                DesktopConfigLayers.ApplyEditableFields(userLayer, settings, _lockedFields);
                _store.Save(userLayer);
            }
            var autostart = AutostartRegistration.Apply(settings.AutoStart, settings.ManagedAutostart);
            if (autostart.Warning is { Length: > 0 } warning)
            {
                MessageBox.Show(this, warning, "开机自启", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            SavedSettings = settings;
            DialogResult = DialogResult.OK;
            return true;
        }
        catch (Exception exception)
        {
            SetStatus("保存失败：" + exception.Message, true);
            return false;
        }
    }

    private SettingsSaveDraft SaveDraft(string url, string userName, string kind, int? screenId, int? layoutId, int? playlistId, WorkstationOption? station, WorkstationSummary? bound, bool missingConfirmed) =>
        new(false, url, userName, kind, screenId, layoutId, playlistId, station?.Id, bound is { AllowControl: true },
            bound?.LayoutId, bound?.LayoutId is int layoutIdBound && _layouts.Any(item => item.Id == layoutIdBound),
            _monitorOnly.Checked, _originalServerUrl, _originalUserName, _originalKind, _originalScreenId, _originalLayoutId, _originalPlaylistId, _originalWorkstationId,
            _password.Text, _savePassword.Checked, _missingSavedTargets.Count > 0, missingConfirmed);

    private void StartLoginCooldown(TimeSpan duration)
    {
        _session.StartCooldown(DateTime.UtcNow, duration);
        _cooldownTimer.Start();
        UpdateButtons();
    }

    private void CooldownTimer_Tick(object? sender, EventArgs e)
    {
        if (_closing || IsDisposed) return;
        var text = _session.LoginButtonText(DateTime.UtcNow);
        if (_session.CooldownElapsed(DateTime.UtcNow))
        {
            _cooldownTimer.Stop();
            _loginButton.Text = text;
            UpdateButtons();
            return;
        }
        _loginButton.Text = text;
    }

    private void SetBusy(bool busy)
    {
        if (_closing || IsDisposed) return;
        _busy = busy;
        UseWaitCursor = busy;
        _serverUrl.Enabled = !busy && !IsLocked("serverUrl");
        _userName.Enabled = !busy && !IsLocked("userName");
        _password.Enabled = !busy;
        _savePassword.Enabled = !busy;
        _currentPassword.Enabled = !busy;
        _newPassword.Enabled = !busy;
        _confirmPassword.Enabled = !busy;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        if (_closing || IsDisposed) return;
        var actions = _session.Actions(_busy, DateTime.UtcNow);
        _connectButton.Enabled = actions.Connect;
        _loginButton.Enabled = actions.Login;
        _saveButton.Enabled = actions.Save;
        _changePasswordButton.Enabled = actions.ChangePassword;
        _openBrowserButton.Enabled = actions.OpenBrowser;
        _browserDoneButton.Enabled = actions.BrowserDone;
    }

    private void ApplyTargetListLoadStatus()
    {
        var status = DesktopSettingsCopy.DescribeTargetListLoad(
            CurrentKind(), _screens.Count, _layouts.Count, _playlists.Count, _workstations.Count);
        SetStatus(status.Message, status.IsError);
    }

    private void ClearLaunchErrorNotice()
    {
        if (_launchErrorNotice is not null) _launchErrorNotice.Visible = false;
    }

    private void SetStatus(string message, bool error)
    {
        if (_closing || IsDisposed) return;
        _status.Text = message;
        _status.ForeColor = error ? Color.FromArgb(180, 60, 60) : Color.FromArgb(50, 120, 80);
    }

    private void SetLoginStatus(string message, bool error)
    {
        if (_closing || IsDisposed) return;
        _loginStatus.Text = message;
        _loginStatus.ForeColor = error ? Color.FromArgb(180, 60, 60) : Color.FromArgb(50, 120, 80);
    }

    private async Task ProbeSiteInfoAsync()
    {
        if (!SettingsValidator.TryNormalizeServerUrl(_serverUrl.Text, out var url, out _)) return;
        try
        {
            using var probe = new ServerApiClient(url);
            var info = await probe.GetSiteInfoAsync();
            if (_closing || IsDisposed) return;
            ApplySiteInfo(info);
            await TryEnterDemoSessionAsync(probe);
        }
        catch
        {
            // 打开时探测失败不打断设置；操作员仍可点“测试连接”。
        }
    }

    private async Task<bool> TryEnterDemoSessionAsync(ServerApiClient api)
    {
        if (!_demoMode || _closing || IsDisposed) return false;
        var result = await api.CreateDemoSessionAsync();
        if (_closing || IsDisposed) return false;
        if (result.Status != LoginStatus.Success || result.Session is null) return false;

        if (!ReferenceEquals(_api, api))
        {
            var retained = new ServerApiClient(api.BaseAddress.ToString());
            _api?.Dispose();
            _api = retained;
        }
        var transition = _session.ApplyLogin(result, "", "");
        if (transition.Effect != LoginUiEffect.SignedIn) return false;
        ClearLaunchErrorNotice();
        SetLoginStatus("演示模式已自动进入默认管理员", false);
        await LoadTargetListsAsync(result.Session.Token);
        UpdatePasswordChangeUi();
        return true;
    }

    private void ApplySiteInfo(SiteInfo info)
    {
        _demoMode = info.DemoMode;
        _siteInfo.Text = $"已连接：{info.SiteName}{(info.DemoMode ? "（演示模式）" : string.Empty)}";
        _notice.Text = DesktopSettingsCopy.Notice(info.SiteName, info.DemoMode);
        _demoNotice.Text = DesktopSettingsCopy.DemoPasswordHint;
        _demoNotice.Visible = DesktopSettingsCopy.ShowDemoPasswordHint(_demoMode, _session.MustChangePending);
        UpdateAccountCopy();
    }

    private void UpdateAccountCopy()
    {
        _accountHint.Text = DesktopSettingsCopy.AccountHint(CurrentKind());
        UpdatePasswordHint();
        UpdatePasswordChangeUi();
    }

    private void UpdatePasswordHint()
    {
        _passwordHint.Text = DesktopSettingsCopy.PasswordHint(
            !string.IsNullOrWhiteSpace(_existingCipher),
            _session.SavedCipherStale,
            _session.MustChangePending,
            _session.PasswordChanged,
            _session.RejectSavedCipher || _session.AwaitingNewPassword);
        if (_session.AwaitingNewPassword)
            _passwordHint.Text = DesktopSettingsCopy.AwaitingNewPasswordHint;
        _demoNotice.Visible = DesktopSettingsCopy.ShowDemoPasswordHint(_demoMode, _session.MustChangePending);
        if (_kindWorkspace.Checked)
            _workspaceHint.Text = DesktopSettingsCopy.WorkspaceHintText(_session.MustChangePending);
    }

    private void UpdatePasswordChangeUi()
    {
        var panel = _session.PasswordPanel();
        _currentPassword.Visible = panel.Fields;
        _newPassword.Visible = panel.Fields;
        _confirmPassword.Visible = panel.Fields;
        _changePasswordButton.Visible = panel.Fields;
        _openBrowserButton.Visible = panel.BrowserActions;
        _browserDoneButton.Visible = panel.BrowserDone;
        _browserHint.Visible = panel.BrowserHint;
        if (_currentPassword.Parent is { } changeParent)
        {
            foreach (Control child in changeParent.Controls)
            {
                if (child is Label label && (label.Text == "当前密码" || label.Text == "新密码" || label.Text == "确认新密码"))
                    label.Visible = panel.Fields;
            }
        }
        if (panel.Fields && _currentPassword.Text.Length == 0)
        {
            var current = ResolveCurrentPassword(allowSaved: DesktopSettingsCopy.CanReuseSavedCipher(_session.SavedCipherStale, _session.RejectSavedCipher));
            if (!string.IsNullOrEmpty(current)) _currentPassword.Text = current;
            else if (_password.Text.Length > 0) _currentPassword.Text = _password.Text;
        }
        UpdateButtons();
        UpdatePasswordHint();
    }

    private void EnterMustChangePassword(SessionData? session, string password)
    {
        _session.EnterMustChange(session, password);
        if (_password.Text.Length == 0) _password.Text = password;
        _currentPassword.Text = password;
        TopMost = false;
        SetLoginStatus(DesktopSettingsCopy.MustChangeLoginStatus, true);
        _loginStatus.ForeColor = Color.FromArgb(170, 110, 20);
        UpdatePasswordChangeUi();
    }

    private void EnterAwaitingNewPassword()
    {
        _session.EnterAwaitingNewPassword();
        _password.Clear();
        _currentPassword.Clear();
        _newPassword.Clear();
        _confirmPassword.Clear();
        TopMost = false;
        SetLoginStatus(DesktopSettingsCopy.AwaitingNewPasswordHint, true);
        _loginStatus.ForeColor = Color.FromArgb(170, 110, 20);
        UpdatePasswordChangeUi();
    }

    private string ResolveCurrentPassword(bool allowSaved) =>
        _session.ResolveCurrentPassword(_currentPassword.Text, _password.Text, _userName.Text, _originalUserName, allowSaved ? _existingCipher : null);

    private void OpenBrowserButton_Click(object? sender, EventArgs e)
    {
        if (!SettingsValidator.TryNormalizeServerUrl(_serverUrl.Text, out var url, out var error))
        {
            SetStatus(error, true);
            return;
        }
        var loginUrl = DesktopSettingsCopy.LoginPageUrl(url);
        _session.MarkBrowserOpened();
        TopMost = false;
        try
        {
            Process.Start(new ProcessStartInfo { FileName = loginUrl, UseShellExecute = true });
            _browserHint.Text = DesktopSettingsCopy.BrowserHint(loginUrl);
            SetLoginStatus(DesktopSettingsCopy.BrowserHint(loginUrl), false);
            UpdatePasswordChangeUi();
        }
        catch (Exception exception)
        {
            _browserHint.Text = $"无法打开浏览器：{exception.Message}。请手动访问 {loginUrl}，改密后回到本窗口输入新密码再登录。";
            SetStatus(_browserHint.Text, true);
        }
    }

    private void BrowserDoneButton_Click(object? sender, EventArgs e)
    {
        _session.MarkBrowserOpened();
        TopMost = false;
        EnterAwaitingNewPassword();
    }

    private async void ChangePasswordButton_Click(object? sender, EventArgs e)
    {
        if (!SettingsValidator.TryNormalizeServerUrl(_serverUrl.Text, out var url, out var error))
        {
            SetStatus(error, true);
            return;
        }
        var userName = _userName.Text.Trim();
        if (userName.Length == 0)
        {
            SetStatus("请填写用户名", true);
            return;
        }
        var current = ResolveCurrentPassword(allowSaved: DesktopSettingsCopy.CanReuseSavedCipher(_session.SavedCipherStale, _session.RejectSavedCipher));
        var validation = DesktopSettingsCopy.ValidateNewPassword(current, _newPassword.Text, _confirmPassword.Text);
        if (validation is not null)
        {
            SetStatus(validation, true);
            return;
        }

        SetBusy(true);
        try
        {
            _api?.Dispose();
            _api = new ServerApiClient(url);
            var token = _session.PendingSession?.Token ?? _session.LastToken;
            if (string.IsNullOrEmpty(token))
            {
                var login = await _api.LoginAsync(userName, current);
                if (_closing || IsDisposed) return;
                if (login.Status is not (LoginStatus.Success or LoginStatus.MustChangePassword) || login.Session is null)
                {
                    SetStatus(login.Message, true);
                    if (login.Status == LoginStatus.InvalidCredentials) StartLoginCooldown(TimeSpan.FromSeconds(5));
                    if (login.Status == LoginStatus.RateLimited) StartLoginCooldown(login.RetryAfter ?? TimeSpan.FromMinutes(1));
                    return;
                }
                _session.RememberPending(login.Session);
                token = login.Session.Token;
            }

            var result = await _api.ChangePasswordAsync(token, current, _newPassword.Text);
            if (_closing || IsDisposed) return;
            if (result.Status != LoginStatus.Success || result.Session is null)
            {
                SetStatus(result.Message, true);
                return;
            }

            _session.ApplyPasswordChangeSuccess(result.Session, _newPassword.Text);
            _password.Text = _newPassword.Text;
            ClearLaunchErrorNotice();
            SetLoginStatus(DesktopSettingsCopy.PasswordChangedHint, false);
            SetStatus("密码已修改，请先点“保存并启动”，把新密码写入本机。正在加载列表。", false);
            await LoadTargetListsAsync(result.Session.Token);
            UpdatePasswordChangeUi();
        }
        catch (Exception exception)
        {
            SetStatus("修改密码失败：" + exception.Message, true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void OpenLogsDirectory()
    {
        try
        {
            Directory.CreateDirectory(_paths.LogsDirectory);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = _paths.LogsDirectory,
                UseShellExecute = true
            });
        }
        catch (Exception exception)
        {
            SetStatus("无法打开日志目录：" + exception.Message, true);
        }
    }

    private interface IOption
    {
        int Id { get; }
    }

    private sealed record MonitorOption(string DeviceName, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed record ScreenOption(int Id, string Label) : IOption
    {
        public override string ToString() => Label;
    }

    private sealed record PlaylistOption(int Id, string Label) : IOption
    {
        public override string ToString() => Label;
    }

    private sealed record LayoutOption(int Id, string Label) : IOption
    {
        public override string ToString() => Label;
    }

    private sealed record WorkstationOption(int Id, string Name, string Label, bool Unbound = false) : IOption
    {
        public override string ToString() => Label;
    }
}
