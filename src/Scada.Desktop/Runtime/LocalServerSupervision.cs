using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Scada.Desktop.App;
using Scada.Desktop.Configuration;

namespace Scada.Desktop.Runtime;

internal sealed record PortOwnerInfo(int Pid, string Name, string? ExecutablePath, bool IdentityReadable)
{
    public string Identity => IdentityReadable && !string.IsNullOrWhiteSpace(ExecutablePath)
        ? ExecutablePath!
        : $"{Name}（PID {Pid}）";
}

internal enum PortConflictKind
{
    Free,
    OwnedBySelf,
    ConfiguredExecutable,
    ForeignProcess,
    Unknown
}

internal static class PortOwnershipInspector
{
    private static readonly Regex ListenLine = new(@"^\s*TCP\s+(\S+)\s+\S+\s+LISTENING\s+(\d+)\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>解析 netstat -ano 输出，返回指定端口的监听进程 PID；不执行任何结束进程动作。</summary>
    public static int? FindListeningPid(string netstatOutput, int port)
    {
        foreach (var raw in netstatOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var match = ListenLine.Match(raw);
            if (!match.Success) continue;
            var local = match.Groups[1].Value;
            var colon = local.LastIndexOf(':');
            if (colon < 0 || !int.TryParse(local[(colon + 1)..], out var parsed) || parsed != port) continue;
            if (int.TryParse(match.Groups[2].Value, out var pid) && pid > 0) return pid;
        }
        return null;
    }

    public static PortOwnerInfo? Inspect(int port)
    {
        if (port is < 1 or > 65535) return null;
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = "netstat.exe", Arguments = "-ano", UseShellExecute = false,
                CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
            });
            if (process is null) return null;
            var output = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(3000))
            {
                try { process.Kill(entireProcessTree: true); } catch { /* 仅结束本次诊断启动的 netstat */ }
                return null;
            }
            var pid = FindListeningPid(output, port);
            if (pid is null) return null;
            try
            {
                using var owner = Process.GetProcessById(pid.Value);
                var path = TryPath(owner);
                return new PortOwnerInfo(pid.Value, owner.ProcessName, path, path is not null);
            }
            catch
            {
                return new PortOwnerInfo(pid.Value, "unknown", null, false);
            }
        }
        catch
        {
            return null;
        }
    }

    public static PortConflictKind Classify(PortOwnerInfo? owner, int? selfPid, string? configuredExecutable)
    {
        if (owner is null) return PortConflictKind.Free;
        if (selfPid is int self && owner.Pid == self) return PortConflictKind.OwnedBySelf;
        if (!string.IsNullOrWhiteSpace(configuredExecutable) && owner.IdentityReadable && !string.IsNullOrWhiteSpace(owner.ExecutablePath)
            && string.Equals(Path.GetFullPath(owner.ExecutablePath), Path.GetFullPath(configuredExecutable), StringComparison.OrdinalIgnoreCase))
            return PortConflictKind.ConfiguredExecutable;
        return owner.IdentityReadable ? PortConflictKind.ForeignProcess : PortConflictKind.Unknown;
    }

    private static string? TryPath(Process process)
    {
        try { return process.MainModule?.FileName; }
        catch { return null; }
    }
}

internal enum ManagedServerRecoveryDecision
{
    None,
    RestartScheduled,
    RestartNow,
    Paused
}

/// <summary>本地托管服务端崩溃恢复策略：退避、稳定运行清零、达到上限暂停，避免无限重启。</summary>
internal sealed class ManagedServerRecoveryPolicy
{
    private readonly RestartPolicy _restarts = new();
    private DateTimeOffset? _nextRestartAt;
    public TimeSpan? NextDelay { get; private set; }
    public bool Paused { get; private set; }

    public ManagedServerRecoveryDecision OnExited(DateTimeOffset now, TimeSpan runDuration)
    {
        NextDelay = _restarts.RecordCrash(now, runDuration);
        if (NextDelay is null)
        {
            Paused = true;
            _nextRestartAt = null;
            return ManagedServerRecoveryDecision.Paused;
        }
        _nextRestartAt = now + NextDelay.Value;
        return ManagedServerRecoveryDecision.RestartScheduled;
    }

    public ManagedServerRecoveryDecision Due(DateTimeOffset now)
    {
        if (Paused) return ManagedServerRecoveryDecision.Paused;
        if (_nextRestartAt is null || now < _nextRestartAt) return ManagedServerRecoveryDecision.None;
        _nextRestartAt = null;
        return ManagedServerRecoveryDecision.RestartNow;
    }

    public void ResetHealthy(TimeSpan? runDuration = null)
    {
        if (Paused) return;
        if (runDuration is null || runDuration.Value < TimeSpan.FromMinutes(10)) return;
        _restarts.Reset();
        NextDelay = null;
    }
}

/// <summary>
/// 本地托管模式下的受限服务端监督器。只结束自己启动且路径与配置一致的进程；
/// 端口被未知或外部进程占用时只记录并提示，绝不自动结束。
/// </summary>
internal sealed class ManagedLocalServerHost : IDisposable
{
    private readonly LocalServerSupervisionSettings _options;
    private readonly string _runtimeStatusFile;
    private readonly ManagedServerRecoveryPolicy _recovery = new();
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(1) };
    private Process? _owned;
    private DateTimeOffset _startedAt;
    private DateTimeOffset _nextProbeAt;
    private string _state = "disabled";
    private string? _lastError;
    private int? _lastPortOwnerPid;
    private string? _lastPortOwnerIdentity;
    private int _healthFailures;
    private bool _ticking;
    private bool _portConflictLogged;
    private bool _pausedLogged;

    public ManagedLocalServerHost(LocalServerSupervisionSettings options, string runtimeStatusFile)
    {
        _options = options;
        _runtimeStatusFile = runtimeStatusFile;
    }

    public string State => _state;
    public int? OwnedPid => _owned is { HasExited: false } process ? process.Id : null;

    public async Task TickAsync(CancellationToken cancellationToken = default)
    {
        if (!_options.Enabled || !_options.Managed || _ticking) return;
        var now = DateTimeOffset.UtcNow;
        if (now < _nextProbeAt) return;
        _nextProbeAt = now.AddSeconds(1);
        _ticking = true;
        try
        {
            await TickCoreAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _lastError = exception.Message;
            _state = "error";
            DesktopLogger.Warn("本地服务端监督失败：" + exception.Message);
            Publish(now);
        }
        finally { _ticking = false; }
    }

    private async Task TickCoreAsync(CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        if (_owned is not null)
        {
            var exited = false;
            try { exited = _owned.HasExited; } catch { exited = true; }
            if (exited)
            {
                var code = 0;
                try { code = _owned.ExitCode; } catch { /* 进程句柄已关闭 */ }
                var run = now - _startedAt;
                _owned.Dispose();
                _owned = null;
                var decision = _recovery.OnExited(now, run);
                _lastError = $"服务端异常退出（退出码 {code}）";
                DesktopLogger.Warn($"本地服务端退出（退出码 {code}），恢复决策 {decision}，下次等待 {_recovery.NextDelay?.TotalSeconds ?? 0}s");
                if (decision == ManagedServerRecoveryDecision.Paused)
                {
                    _state = "paused";
                    PausedBalloon();
                }
                else
                {
                    _state = "backoff";
                    PushBalloon($"本地服务端异常退出，{(int)(_recovery.NextDelay?.TotalSeconds ?? 0)} 秒后按策略重启。", ToolTipIcon.Warning);
                }
                Publish(now);
                return;
            }

            var due = _recovery.Due(now);
            if (due == ManagedServerRecoveryDecision.RestartNow)
            {
                StopOwnedProcess("恢复策略要求重建服务端");
                _state = "restarting";
                Publish(now);
                return;
            }

            if ((now - _startedAt).TotalMilliseconds < Math.Max(1000, _options.StartupGraceMs))
            {
                _state = "starting";
                Publish(now);
                return;
            }
            if (await ProbeHealthAsync(cancellationToken))
            {
                _healthFailures = 0;
                _recovery.ResetHealthy(now - _startedAt);
                _state = "healthy";
                _lastError = null;
                Publish(now);
                return;
            }

            _healthFailures++;
            if (_healthFailures < 3)
            {
                _state = "unhealthy";
                _lastError = "健康探针连续失败";
                Publish(now);
                return;
            }

            var owner = PortOwnershipInspector.Inspect(EffectivePort());
            if (owner is not null && _owned is not null && owner.Pid != _owned.Id)
            {
                _lastPortOwnerPid = owner.Pid;
                _lastPortOwnerIdentity = owner.Identity;
                StopOwnedProcess("健康失败且端口被其他进程占用");
                _state = "port-conflict";
                _lastError = $"端口 {EffectivePort()} 被 {owner.Identity} 占用；不会结束非本客户端启动的进程";
                PortConflictBalloon();
                Publish(now);
                return;
            }

            // 仅结束本对象启动的进程；随后走正常退避，不在当前 tick 直接拉起。
            _owned?.Kill(entireProcessTree: true);
            try { _owned?.WaitForExit(2000); } catch { /* 退出等待失败由下一拍检测 */ }
        }

        // 没有自有子进程：先看端口归属，再决定启动。
        var currentOwner = PortOwnershipInspector.Inspect(EffectivePort());
        if (currentOwner is not null)
        {
            _lastPortOwnerPid = currentOwner.Pid;
            _lastPortOwnerIdentity = currentOwner.Identity;
            var kind = PortOwnershipInspector.Classify(currentOwner, null, _options.ExecutablePath);
            if (kind == PortConflictKind.ConfiguredExecutable)
            {
                _state = "external-configured";
                _lastError = null;
                if (!_portConflictLogged) DesktopLogger.Info($"端口 {EffectivePort()} 已由配置的服务端进程 PID {currentOwner.Pid} 监听，本客户端只监测不接管");
                _portConflictLogged = true;
                Publish(now);
                return;
            }
            if (kind is PortConflictKind.ForeignProcess or PortConflictKind.Unknown)
            {
                _state = "port-conflict";
                _lastError = $"端口 {EffectivePort()} 被 {(kind == PortConflictKind.Unknown ? "无法识别身份的进程" : currentOwner.Identity)} 占用，不会自动结束";
                PortConflictBalloon();
                Publish(now);
                return;
            }
        }

        _lastPortOwnerPid = null;
        _lastPortOwnerIdentity = null;
        _portConflictLogged = false;
        if (_recovery.Paused)
        {
            _state = "paused";
            PausedBalloon();
            Publish(now);
            return;
        }
        var idleDue = _recovery.Due(now);
        if (idleDue == ManagedServerRecoveryDecision.None && _state == "backoff")
        {
            Publish(now);
            return;
        }
        StartOwnedProcess(now);
        Publish(now);
    }

    private void StartOwnedProcess(DateTimeOffset now)
    {
        var executable = Path.GetFullPath(_options.ExecutablePath);
        if (!File.Exists(executable))
        {
            _state = "error";
            _lastError = "本地服务端程序不存在：" + executable;
            DesktopLogger.Error(_lastError);
            Publish(now);
            return;
        }
        var workingDirectory = string.IsNullOrWhiteSpace(_options.WorkingDirectory)
            ? Path.GetDirectoryName(executable)! : Path.GetFullPath(_options.WorkingDirectory);
        Directory.CreateDirectory(workingDirectory);
        var start = new ProcessStartInfo
        {
            FileName = executable, Arguments = _options.Arguments, WorkingDirectory = workingDirectory,
            UseShellExecute = false, CreateNoWindow = true
        };
        var process = Process.Start(start) ?? throw new InvalidOperationException("无法启动本地服务端进程");
        _owned = process;
        _startedAt = now;
        _healthFailures = 0;
        _state = "starting";
        _lastError = null;
        DesktopLogger.Info($"已启动本地托管服务端 PID {process.Id}：{executable}");
        Publish(now);
    }

    private void StopOwnedProcess(string reason)
    {
        var process = _owned;
        if (process is null) return;
        try
        {
            if (!process.HasExited)
            {
                // _owned 只可能来自 StartOwnedProcess，路径在启动时已固定；绝不对 Inspect 得到的 PID 调用 Kill。
                process.Kill(entireProcessTree: true);
                process.WaitForExit(3000);
            }
        }
        catch (Exception exception)
        {
            DesktopLogger.Warn("停止自有服务端进程失败：" + exception.Message);
        }
        finally
        {
            try { process.Dispose(); } catch { /* 忽略释放失败 */ }
            _owned = null;
            var run = DateTimeOffset.UtcNow - _startedAt;
            var decision = _recovery.OnExited(DateTimeOffset.UtcNow, run);
            DesktopLogger.Info($"已停止自有服务端进程（{reason}），恢复决策 {decision}");
            _state = decision == ManagedServerRecoveryDecision.Paused ? "paused" : "backoff";
        }
    }

    private async Task<bool> ProbeHealthAsync(CancellationToken cancellationToken)
    {
        var url = EffectiveHealthUrl();
        if (string.IsNullOrWhiteSpace(url)) return false;
        try
        {
            using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            return response.IsSuccessStatusCode;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or UriFormatException)
        {
            return false;
        }
    }

    private int EffectivePort() => _options.Port;
    private string EffectiveHealthUrl()
    {
        if (!string.IsNullOrWhiteSpace(_options.HealthUrl)) return _options.HealthUrl;
        return _options.Port is >= 1 and <= 65535 ? $"http://127.0.0.1:{_options.Port}/health/live" : "";
    }

    private void Publish(DateTimeOffset now)
    {
        try
        {
            DesktopRuntimeStatusStore.Update(_runtimeStatusFile, status =>
            {
                status.ManagedServerState = _state;
                status.ManagedServerPid = OwnedPid;
                status.ManagedServerPort = _options.Port;
                status.ManagedServerError = _lastError;
                status.ManagedServerPortOwnerPid = _lastPortOwnerPid;
                status.ManagedServerPortOwner = _lastPortOwnerIdentity;
                status.UpdatedUtc = now.UtcDateTime;
            });
        }
        catch { /* 运行状态快照失败不影响服务监督 */ }
    }

    private void PortConflictBalloon()
    {
        if (_portConflictLogged) return;
        _portConflictLogged = true;
        DesktopLogger.Warn(_lastError ?? "本地服务端端口被占用");
        PushBalloon($"本地服务端端口 {_options.Port} 被占用：{_lastPortOwnerIdentity ?? "未知进程"}。不会自动结束该进程，请核对后手工处理。", ToolTipIcon.Warning);
    }
    private void PausedBalloon()
    {
        if (_pausedLogged) return;
        _pausedLogged = true;
        PushBalloon("本地服务端连续异常退出，已暂停自动重启。请在托盘打开日志或设置，排查后重启客户端。", ToolTipIcon.Error);
    }
    private static void PushBalloon(string text, ToolTipIcon icon)
    {
        try { DesktopRuntimeStatusStore.RequestBalloon(text, icon); } catch { /* UI 不可用时仅保留日志 */ }
    }

    public void Dispose()
    {
        if (_owned is not null)
        {
            try { if (!_owned.HasExited) _owned.Kill(entireProcessTree: true); } catch { /* 客户端退出阶段尽量清理自有服务端 */ }
            try { _owned.Dispose(); } catch { /* 忽略 */ }
            _owned = null;
        }
        _http.Dispose();
    }
}
