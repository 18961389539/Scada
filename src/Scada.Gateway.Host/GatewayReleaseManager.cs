using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Scada.Core.Models;

namespace Scada.Gateway.Hosting;

public sealed record GatewayReleaseCommand(
    string Kind,
    string ProgramPath,
    string WorkingDirectory,
    IReadOnlyList<string> Arguments,
    string DataRoot,
    string ServiceName,
    string TargetVersion,
    string? FromVersion);

public sealed record GatewayReleaseCommandResult(bool Success, int? ExitCode, string? Message);

public interface IGatewayReleaseCommandRunner
{
    Task<GatewayReleaseCommandResult> RunAsync(GatewayReleaseCommand command, CancellationToken ct);
}

/// <summary>默认执行器：直接运行受控可执行文件或部署脚本（.ps1 走 pwsh，.sh 走 bash），不经过 shell 拼接参数。</summary>
public sealed class ProcessGatewayReleaseCommandRunner : IGatewayReleaseCommandRunner
{
    public async Task<GatewayReleaseCommandResult> RunAsync(GatewayReleaseCommand command, CancellationToken ct)
    {
        if (!File.Exists(command.ProgramPath)) return new(false, null, $"执行器不存在：{command.ProgramPath}");
        var start = new ProcessStartInfo { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = command.WorkingDirectory };
        var extension = Path.GetExtension(command.ProgramPath).ToLowerInvariant();
        if (extension == ".ps1")
        {
            start.FileName = "pwsh";
            start.ArgumentList.Add("-NoProfile"); start.ArgumentList.Add("-NonInteractive");
            start.ArgumentList.Add("-File"); start.ArgumentList.Add(command.ProgramPath);
        }
        else if (extension == ".sh")
        {
            start.FileName = "/bin/bash"; start.ArgumentList.Add(command.ProgramPath);
        }
        else start.FileName = command.ProgramPath;
        foreach (var argument in command.Arguments) start.ArgumentList.Add(argument);
        start.Environment["SCADA_GATEWAY_KIND"] = command.Kind;
        start.Environment["SCADA_GATEWAY_DATA_ROOT"] = command.DataRoot;
        start.Environment["SCADA_GATEWAY_SERVICE_NAME"] = command.ServiceName;
        start.Environment["SCADA_GATEWAY_TARGET_VERSION"] = command.TargetVersion;
        start.Environment["SCADA_GATEWAY_FROM_VERSION"] = command.FromVersion ?? "";
        using var process = new Process { StartInfo = start };
        try { if (!process.Start()) return new(false, null, "无法启动升级执行器"); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        { return new(false, null, $"无法启动升级执行器：{ex.Message}"); }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (Exception) { }
            throw;
        }
        var output = ((await stdout) + "\n" + (await stderr)).Trim();
        if (output.Length > 1000) output = output[^1000..];
        return new(process.ExitCode == 0, process.ExitCode, string.IsNullOrWhiteSpace(output) ? null : output);
    }
}

/// <summary>
/// 网关本地升级/回退执行器：校验发布包 SHA-256 与大小，安全解压后调用目标机受控升级执行器；
/// 升级失败自动调用回退执行器，并把每个阶段持久化，保证会话重连或进程重启都不会重复执行同一操作。
/// </summary>
public sealed class GatewayReleaseManager : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(GatewayProtocol.Json) { WriteIndented = false };
    private readonly GatewayAgentOptions _options;
    private readonly IGatewayReleaseCommandRunner _runner;
    private readonly ILogger<GatewayReleaseManager>? _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Dictionary<Guid, GatewayReleaseReport>? _state;
    private string StatePath => Path.Combine(_options.RemoteReleaseRoot, "release-state.json");

    public GatewayReleaseManager(GatewayAgentOptions options, IGatewayReleaseCommandRunner? runner = null, ILogger<GatewayReleaseManager>? logger = null)
    {
        _options = options;
        _runner = runner ?? new ProcessGatewayReleaseCommandRunner();
        _logger = logger;
    }

    public string DownloadPath(Guid operationId) =>
        Path.Combine(_options.RemoteReleaseRoot, "downloads", operationId.ToString("N") + ".zip");

    public async Task<GatewayReleaseReport?> TryGetFinishedAsync(Guid operationId, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var state = await LoadStateAsync(ct);
            return state.TryGetValue(operationId, out var report)
                && report.Phase is GatewayReleaseReportPhases.Succeeded or GatewayReleaseReportPhases.RolledBack or GatewayReleaseReportPhases.Failed
                ? report : null;
        }
        finally { _gate.Release(); }
    }

    public async Task<GatewayReleaseReport> ExecuteAsync(GatewayReleaseOperation operation,
        Func<GatewayReleaseReport, CancellationToken, Task>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(operation);
        await _gate.WaitAsync(ct);
        try
        {
            var state = await LoadStateAsync(ct);
            if (state.TryGetValue(operation.Id, out var prior) && prior.Phase is GatewayReleaseReportPhases.Succeeded
                or GatewayReleaseReportPhases.RolledBack or GatewayReleaseReportPhases.Failed)
                return prior;
            if (!_options.RemoteUpgradeEnabled)
                return await FinishAsync(state, operation.Id, GatewayReleaseReportPhases.Failed,
                    "网关未启用远程升级（RemoteUpgradeEnabled=false）", null, "upgrade_disabled", ct);
            if (prior is { Phase: GatewayReleaseReportPhases.Applying or GatewayReleaseReportPhases.RollingBack })
                return await RecoverInterruptedAsync(state, operation, prior, ct);

            await RecordAsync(state, new(operation.Id, GatewayReleaseReportPhases.Accepted, "网关已接受操作", null), ct);
            await NotifyAsync(progress, new(operation.Id, GatewayReleaseReportPhases.Accepted, "网关已接受操作"), ct);

            return operation.Kind switch
            {
                GatewayReleaseOperationKinds.Upgrade => await UpgradeAsync(state, operation, progress, ct),
                GatewayReleaseOperationKinds.Rollback => await RollbackRequestedAsync(state, operation, progress, ct),
                _ => await FinishAsync(state, operation.Id, GatewayReleaseReportPhases.Failed, "不支持的发布操作类型", null, "release_kind_invalid", ct)
            };
        }
        finally { _gate.Release(); }
    }

    private async Task<GatewayReleaseReport> UpgradeAsync(Dictionary<Guid, GatewayReleaseReport> state,
        GatewayReleaseOperation operation, Func<GatewayReleaseReport, CancellationToken, Task>? progress, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(operation.Sha256) || !GatewayProtocol.IsRevision(operation.Sha256)
            || operation.SizeBytes is not > 0 || string.IsNullOrWhiteSpace(operation.ReleaseId))
            return await FinishAsync(state, operation.Id, GatewayReleaseReportPhases.Failed, "升级操作缺少有效的发布包摘要或大小", null, "release_metadata_invalid", ct);
        var archive = DownloadPath(operation.Id);
        if (!File.Exists(archive))
            return await FinishAsync(state, operation.Id, GatewayReleaseReportPhases.Failed, "发布包尚未下载到本地", null, "release_package_missing", ct);
        var info = new FileInfo(archive);
        if (info.Length > _options.MaxRemoteReleaseBytes || info.Length != operation.SizeBytes)
            return await FinishAsync(state, operation.Id, GatewayReleaseReportPhases.Failed, "发布包大小与中心声明不一致", null, "release_size_mismatch", ct);
        string actual;
        await using (var input = File.OpenRead(archive))
            actual = Convert.ToHexString(await SHA256.HashDataAsync(input, ct));
        if (!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(actual), Convert.FromHexString(operation.Sha256)))
            return await FinishAsync(state, operation.Id, GatewayReleaseReportPhases.Failed, "发布包 SHA-256 校验失败，未执行升级", null, "release_checksum_mismatch", ct);

        await NotifyAsync(progress, new(operation.Id, GatewayReleaseReportPhases.Staging, "正在校验并解压发布包"), ct);
        string stagedRoot;
        try
        {
            stagedRoot = ExtractSafely(archive, operation.Id);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return await FinishAsync(state, operation.Id, GatewayReleaseReportPhases.Failed, $"发布包解压失败：{ex.Message}", null, "release_package_invalid", ct);
        }
        if (string.IsNullOrWhiteSpace(_options.UpgradeCommandPath))
            return await FinishAsync(state, operation.Id, GatewayReleaseReportPhases.Failed, "未配置 UpgradeCommandPath", null, "upgrade_command_missing", ct);

        // 从这里开始不允许因网络会话取消而中断：先落 Applying，再调用外部升级执行器。
        var applyToken = CancellationToken.None;
        var applying = new GatewayReleaseReport(operation.Id, GatewayReleaseReportPhases.Applying, "正在执行升级并等待新版本启动", operation.TargetVersion);
        await RecordAsync(state, applying, applyToken);
        await NotifyAsync(progress, applying, applyToken);
        GatewayReleaseCommandResult result;
        try
        {
            result = await RunHookAsync(GatewayReleaseOperationKinds.Upgrade, _options.UpgradeCommandPath, stagedRoot, operation, ct);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            result = new(false, null, "升级执行超时");
        }
        catch (OperationCanceledException)
        {
            result = new(false, null, "升级执行被取消");
        }
        if (result.Success)
            return await FinishAsync(state, operation.Id, GatewayReleaseReportPhases.Succeeded,
                result.Message ?? "升级执行成功，等待新版本重新握手", operation.TargetVersion, null, applyToken);

        var failure = $"升级执行失败{(result.ExitCode is int code ? $"（退出码 {code}）" : "")}：{result.Message ?? "无输出"}";
        if (!operation.RollbackOnFailure || string.IsNullOrWhiteSpace(_options.RollbackCommandPath))
            return await FinishAsync(state, operation.Id, GatewayReleaseReportPhases.Failed, failure, null, "upgrade_failed", applyToken);

        var rolling = new GatewayReleaseReport(operation.Id, GatewayReleaseReportPhases.RollingBack, failure);
        await RecordAsync(state, rolling, applyToken);
        await NotifyAsync(progress, rolling, applyToken);
        var rollback = await RunHookAsync(GatewayReleaseOperationKinds.Rollback, _options.RollbackCommandPath, stagedRoot, operation, CancellationToken.None);
        if (rollback.Success)
            return await FinishAsync(state, operation.Id, GatewayReleaseReportPhases.RolledBack,
                $"{failure}；已自动回退到上一版本", operation.FromVersion, "upgrade_failed_rolled_back", applyToken);
        return await FinishAsync(state, operation.Id, GatewayReleaseReportPhases.Failed,
            $"{failure}；自动回退也失败：{rollback.Message ?? "无输出"}", operation.FromVersion, "rollback_failed", applyToken);
    }

    private async Task<GatewayReleaseReport> RollbackRequestedAsync(Dictionary<Guid, GatewayReleaseReport> state,
        GatewayReleaseOperation operation, Func<GatewayReleaseReport, CancellationToken, Task>? progress, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_options.RollbackCommandPath))
            return await FinishAsync(state, operation.Id, GatewayReleaseReportPhases.Failed, "未配置 RollbackCommandPath", null, "rollback_command_missing", ct);
        var applyToken = CancellationToken.None;
        var rolling = new GatewayReleaseReport(operation.Id, GatewayReleaseReportPhases.RollingBack, "正在执行管理员请求的回退", null);
        await RecordAsync(state, rolling, applyToken);
        await NotifyAsync(progress, rolling, applyToken);
        GatewayReleaseCommandResult result;
        try
        {
            result = await RunHookAsync(GatewayReleaseOperationKinds.Rollback, _options.RollbackCommandPath,
                _options.RemoteReleaseRoot, operation, CancellationToken.None);
        }
        catch (OperationCanceledException)
        {
            result = new(false, null, "回退执行超时或被取消");
        }
        return result.Success
            ? await FinishAsync(state, operation.Id, GatewayReleaseReportPhases.Succeeded, result.Message ?? "回退执行成功", null, null, applyToken)
            : await FinishAsync(state, operation.Id, GatewayReleaseReportPhases.Failed, $"回退执行失败：{result.Message ?? "无输出"}", null, "rollback_failed", applyToken);
    }

    private async Task<GatewayReleaseReport> RecoverInterruptedAsync(Dictionary<Guid, GatewayReleaseReport> state,
        GatewayReleaseOperation operation, GatewayReleaseReport prior, CancellationToken ct)
    {
        if (prior.Phase == GatewayReleaseReportPhases.RollingBack)
            return await FinishAsync(state, operation.Id, GatewayReleaseReportPhases.Failed,
                "上次回退执行期间进程中断，结果未知，请现场核对版本", null, "rollback_interrupted", ct);
        if (!operation.RollbackOnFailure || string.IsNullOrWhiteSpace(_options.RollbackCommandPath))
            return await FinishAsync(state, operation.Id, GatewayReleaseReportPhases.Failed,
                "上次升级执行期间进程中断，结果未知，请现场核对版本", null, "upgrade_interrupted", ct);
        var rollback = await RunHookAsync(GatewayReleaseOperationKinds.Rollback, _options.RollbackCommandPath,
            _options.RemoteReleaseRoot, operation, CancellationToken.None);
        return rollback.Success
            ? await FinishAsync(state, operation.Id, GatewayReleaseReportPhases.RolledBack,
                "检测到上次升级中断，已自动回退到上一版本", operation.FromVersion, "upgrade_interrupted_rolled_back", ct)
            : await FinishAsync(state, operation.Id, GatewayReleaseReportPhases.Failed,
                $"检测到上次升级中断，自动回退失败：{rollback.Message ?? "无输出"}", operation.FromVersion, "rollback_failed", ct);
    }

    private Task<GatewayReleaseCommandResult> RunHookAsync(string kind, string program, string workingDirectory,
        GatewayReleaseOperation operation, CancellationToken ct)
    {
        var arguments = kind == GatewayReleaseOperationKinds.Upgrade
            ? new[] { workingDirectory, operation.TargetVersion, operation.FromVersion ?? "", _options.DataRoot, _options.ServiceName }
            : new[] { operation.TargetVersion, operation.FromVersion ?? "", _options.DataRoot, _options.ServiceName };
        return _runner.RunAsync(new GatewayReleaseCommand(kind, program, workingDirectory, arguments,
            _options.DataRoot, _options.ServiceName, operation.TargetVersion, operation.FromVersion), ct);
    }

    private string ExtractSafely(string archivePath, Guid operationId)
    {
        var root = Path.GetFullPath(Path.Combine(_options.RemoteReleaseRoot, "staging", operationId.ToString("N")));
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        Directory.CreateDirectory(root);
        using var archive = ZipFile.OpenRead(archivePath);
        if (archive.Entries.Count is < 2 or > 50_000) throw new InvalidDataException("发布包文件数量无效");
        long total = 0;
        var rootPrefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (var entry in archive.Entries)
        {
            var normalized = entry.FullName.Replace('\\', '/');
            if (string.IsNullOrEmpty(normalized) || normalized.StartsWith('/') || Path.IsPathRooted(normalized)
                || normalized.Split('/').Any(x => x is ".." or "."))
                throw new InvalidDataException("发布包包含非法路径");
            if (((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000) throw new InvalidDataException("发布包不能包含符号链接");
            total += entry.Length;
            if (total > 8L * 1024 * 1024 * 1024) throw new InvalidDataException("解压后超过 8 GiB 限制");
            var target = Path.GetFullPath(Path.Combine(root, normalized.Replace('/', Path.DirectorySeparatorChar)));
            if (!target.StartsWith(rootPrefix, comparison)) throw new InvalidDataException("发布包路径越界");
            if (string.IsNullOrEmpty(entry.Name)) { Directory.CreateDirectory(target); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var source = entry.Open();
            using var destination = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            var buffer = new byte[64 * 1024]; int read; long written = 0;
            while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                written += read;
                // 不信任 ZIP 头声明的长度：按实际写出字节再次限制，防止伪造头部的压缩炸弹。
                if (written > entry.Length || written > 8L * 1024 * 1024 * 1024) throw new InvalidDataException("解压后超过大小限制");
                destination.Write(buffer, 0, read);
            }
        }
        var candidates = new[] { root }.Concat(Directory.GetDirectories(root).OrderBy(x => x, StringComparer.Ordinal));
        foreach (var candidate in candidates)
            if (File.Exists(Path.Combine(candidate, "Scada.Gateway.Host.dll"))
                && File.Exists(Path.Combine(candidate, "Scada.Gateway.Host.runtimeconfig.json"))) return candidate;
        throw new InvalidDataException("发布包缺少 Scada.Gateway.Host 程序或 runtimeconfig");
    }

    private async Task<GatewayReleaseReport> FinishAsync(Dictionary<Guid, GatewayReleaseReport> state, Guid operationId,
        string phase, string? message, string? currentVersion, string? errorCode, CancellationToken ct)
    {
        var report = new GatewayReleaseReport(operationId, phase, Clip(message), currentVersion, errorCode);
        await RecordAsync(state, report, ct);
        return report;
    }

    private async Task NotifyAsync(Func<GatewayReleaseReport, CancellationToken, Task>? progress, GatewayReleaseReport report, CancellationToken ct)
    {
        if (progress is null) return;
        try { await progress(report, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        { _logger?.LogWarning("上报升级阶段 {Phase} 失败，本地执行继续：{FailureType}", report.Phase, ex.GetType().FullName); }
    }

    private static string? Clip(string? value) => value is null ? null : value.Length <= 1000 ? value : value[..1000];

    private async Task<Dictionary<Guid, GatewayReleaseReport>> LoadStateAsync(CancellationToken ct)
    {
        if (_state is not null) return _state;
        if (!File.Exists(StatePath)) return _state = [];
        try
        {
            var doc = JsonSerializer.Deserialize<StateDocument>(await File.ReadAllBytesAsync(StatePath, ct), Json);
            return _state = doc?.Operations ?? [];
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            _logger?.LogWarning("升级操作本地状态损坏，已忽略历史快照：{FailureType}", ex.GetType().FullName);
            return _state = [];
        }
    }

    private async Task RecordAsync(Dictionary<Guid, GatewayReleaseReport> state, GatewayReleaseReport report, CancellationToken ct)
    {
        state[report.OperationId] = report;
        Directory.CreateDirectory(_options.RemoteReleaseRoot);
        var temp = StatePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temp, JsonSerializer.SerializeToUtf8Bytes(new StateDocument { Operations = state }, Json), ct);
            File.Move(temp, StatePath, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private sealed class StateDocument
    {
        public int Format { get; set; } = 1;
        public Dictionary<Guid, GatewayReleaseReport> Operations { get; set; } = [];
    }

    public void Dispose() => _gate.Dispose();
}
