using System.Diagnostics;
using Scada.Desktop.Configuration;
using Scada.Desktop.Runtime;

namespace Scada.Desktop.Ui;

/// <summary>启动失败诊断页：在 WebView2/配置/服务端启动失败时显示可执行建议，并可一键导出脱敏诊断包。</summary>
internal sealed class StartupDiagnosticsForm : Form
{
    private readonly DesktopPaths _paths;
    private readonly DesktopSettings? _settings;
    private readonly string _loadError;
    private readonly TextBox _detail;

    public StartupDiagnosticsForm(DesktopPaths paths, string title, string reason, string? failureCode, DesktopSettings? settings)
    {
        _paths = paths;
        _settings = settings;
        Text = "SCADA 启动诊断";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(760, 520);
        Size = new Size(860, 620);
        BackColor = Color.FromArgb(248, 250, 252);
        Font = new Font("Microsoft YaHei UI", 9.5f);

        var heading = new Label
        {
            Text = title, Dock = DockStyle.Top, Height = 46, Padding = new Padding(18, 12, 18, 4),
            Font = new Font("Microsoft YaHei UI", 14f, FontStyle.Bold), ForeColor = Color.FromArgb(30, 41, 59)
        };
        var summary = new Label
        {
            Text = reason, Dock = DockStyle.Top, Height = 92, Padding = new Padding(20, 4, 20, 8),
            ForeColor = Color.FromArgb(71, 85, 105)
        };
        _detail = new TextBox
        {
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = true,
            Dock = DockStyle.Fill, BackColor = Color.White, ForeColor = Color.FromArgb(30, 41, 59),
            Font = new Font("Consolas", 9.5f), BorderStyle = BorderStyle.FixedSingle
        };
        _loadError = failureCode is null ? "" : $"失败代码：{failureCode}";
        _detail.Text = BuildDetails(failureCode);

        var detailHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(20, 0, 20, 10) };
        detailHost.Controls.Add(_detail);

        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, Height = 58, Padding = new Padding(18, 10, 12, 10),
            FlowDirection = FlowDirection.LeftToRight, WrapContents = false, BackColor = Color.White
        };
        actions.Controls.Add(Button("导出故障诊断包", ExportFaultPackage, true));
        actions.Controls.Add(Button("复制诊断信息", CopyDetails, false));
        actions.Controls.Add(Button("打开日志目录", OpenLogs, false));
        actions.Controls.Add(Button("关闭", Close, false));

        Controls.Add(detailHost);
        Controls.Add(summary);
        Controls.Add(heading);
        Controls.Add(actions);
    }

    public static void ShowForFailure(DesktopPaths paths, string title, string reason, string? failureCode = null, DesktopSettings? settings = null)
    {
        try
        {
            using var form = new StartupDiagnosticsForm(paths, title, reason, failureCode, settings);
            form.ShowDialog();
        }
        catch (Exception exception)
        {
            DesktopLogger.Error("启动诊断页显示失败", exception);
            MessageBox.Show(reason, "SCADA 桌面客户端", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    public string DiagnosticText => _detail.Text;

    private string BuildDetails(string? failureCode)
    {
        try
        {
            var manifest = DesktopDiagnostics.Capture(_paths, _settings, _loadError);
            if (!string.IsNullOrWhiteSpace(failureCode) && string.IsNullOrWhiteSpace(manifest.Failure.Code))
            {
                manifest.Failure.Code = failureCode;
                manifest.Failure.Advice = DesktopRemediation.Advise(failureCode);
            }
            return DesktopDiagnostics.FormatSummary(manifest) +
                "\n\n现场处理建议：\n" + manifest.Failure.Advice +
                "\n\n可执行步骤：\n1. 按上方建议处理（WebView2 可用本机离线修复包；本地托管服务端会按策略自动恢复）。" +
                "\n2. 若为端口占用，请联系现场管理员确认占用进程，客户端不会自动结束外部进程。" +
                "\n3. 点击“导出故障诊断包”，将生成的 zip 发给售后/研发，包内不含密码、令牌和私钥。";
        }
        catch (Exception exception)
        {
            return $"采集诊断信息失败：{exception.Message}\n日志目录：{_paths.LogsDirectory}";
        }
    }

    private static Button Button(string text, Action action, bool primary)
    {
        var button = new Button
        {
            Text = text, AutoSize = true, Height = 34, Margin = new Padding(0, 0, 8, 0),
            FlatStyle = primary ? FlatStyle.Flat : FlatStyle.Standard,
            BackColor = primary ? Color.FromArgb(37, 99, 235) : SystemColors.Control,
            ForeColor = primary ? Color.White : SystemColors.ControlText,
            Padding = new Padding(8, 2, 8, 2)
        };
        if (primary) button.FlatAppearance.BorderSize = 0;
        button.Click += (_, _) => action();
        return button;
    }

    private void ExportFaultPackage()
    {
        try
        {
            var manifest = DesktopDiagnostics.Capture(_paths, _settings, _loadError);
            var path = DesktopFaultPackage.Export(_paths, manifest);
            DesktopLogger.Info("启动诊断页导出故障诊断包：" + path);
            var result = MessageBox.Show(this, "故障诊断包已导出：\n" + path + "\n\n是否打开所在文件夹？", "SCADA 启动诊断",
                MessageBoxButtons.YesNo, MessageBoxIcon.Information);
            if (result == DialogResult.Yes) OpenDirectory(_paths.DiagnosticsDirectory);
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, "导出故障诊断包失败：" + exception.Message, "SCADA 启动诊断", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void CopyDetails()
    {
        try { Clipboard.SetText(_detail.Text); }
        catch (Exception exception) { DesktopLogger.Warn("复制诊断信息失败：" + exception.Message); }
    }

    private void OpenLogs()
    {
        try
        {
            Directory.CreateDirectory(_paths.LogsDirectory);
            OpenDirectory(_paths.LogsDirectory);
        }
        catch (Exception exception) { DesktopLogger.Warn("打开日志目录失败：" + exception.Message); }
    }

    private static void OpenDirectory(string directory)
    {
        try { Process.Start(new ProcessStartInfo { FileName = directory, UseShellExecute = true }); }
        catch { /* 目录打开失败不影响诊断包已导出 */ }
    }
}
