using Microsoft.Extensions.Options;
using Scada.Core.Scripting;

namespace Scada.Engine.Calculations;

/// <summary>
/// C# 脚本配置的可用性规则。以前这些检查只在 <see cref="CSharpScriptHost"/> 构造函数里，
/// 而它是懒加载单例：配错了要等到第一次有人用脚本才炸，日志里看到的是一条 500。
/// 现在同一份规则也挂到 <c>ValidateOnStart</c>，配错就在启动时失败。
/// </summary>
public static class CSharpScriptOptionsValidation
{
    public static IReadOnlyList<string> Validate(CSharpScriptOptions options)
    {
        var errors = new List<string>();
        // 关闭时不校验：历史配置里残留的串口档不该阻断服务启动。
        if (!options.Enabled) return errors;
        foreach (var (name, profile) in options.SerialProfiles ?? new Dictionary<string, SerialProfile>())
            if (SerialProfileRules.Validate(name, profile) is { } error) errors.Add(error);
        if (options.SerialProfiles is { Count: > 0 } && options.TimeoutMs <= options.SerialProfiles.Values.Max(profile => profile.ReadTimeoutMs) + 250)
            errors.Add("Scada:CSharpScripts:TimeoutMs must exceed every serial profile ReadTimeoutMs by at least 250 ms.");
        var systemdIdentity = options.RequireRestrictedIdentity && !OperatingSystem.IsWindows() && options.RequireSystemdSandbox;
        if (options.RequireRestrictedIdentity && !systemdIdentity)
        {
            if (string.IsNullOrWhiteSpace(options.RunAsUser))
                errors.Add("开启 Scada:CSharpScripts:RequireRestrictedIdentity 时必须配置受限运行身份 RunAsUser。");
            else if (string.IsNullOrWhiteSpace(options.RunAsPassword))
                errors.Add("配置受限运行身份 RunAsUser 时必须同时配置口令 RunAsPassword。");
        }
        else if (!options.RequireRestrictedIdentity)
        {
            if (OperatingSystem.IsWindows() && string.IsNullOrWhiteSpace(options.RunAsUser) && !string.IsNullOrWhiteSpace(options.RunAsPassword))
                errors.Add("配置 RunAsPassword 时必须同时配置 RunAsUser。");
            else if (OperatingSystem.IsWindows() && !string.IsNullOrWhiteSpace(options.RunAsUser) && string.IsNullOrWhiteSpace(options.RunAsPassword))
                errors.Add("配置受限运行身份 RunAsUser 时必须同时配置口令 RunAsPassword。");
        }
        if (!OperatingSystem.IsWindows() && options.RequireSystemdSandbox)
        {
            if (string.IsNullOrWhiteSpace(options.SystemdSocketDirectory) || !Path.IsPathFullyQualified(options.SystemdSocketDirectory))
                errors.Add("Scada:CSharpScripts:SystemdSocketDirectory 必须是绝对路径。");
        }
        if (!string.IsNullOrWhiteSpace(options.WorkingDirectoryRoot))
        {
            if (!Path.IsPathFullyQualified(options.WorkingDirectoryRoot))
                errors.Add("Scada:CSharpScripts:WorkingDirectoryRoot 必须是绝对路径。");
            else if (File.Exists(options.WorkingDirectoryRoot))
                errors.Add("Scada:CSharpScripts:WorkingDirectoryRoot 指向的是文件，必须是目录。");
            else if (Path.GetPathRoot(Path.GetFullPath(options.WorkingDirectoryRoot)) is { } root
                && string.Equals(root.TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(options.WorkingDirectoryRoot).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                errors.Add("Scada:CSharpScripts:WorkingDirectoryRoot 不能使用磁盘根目录，请指定专用的授权工作目录。");
        }
        if (options.AuthorizedWriteTags is { } writeTags && writeTags.Any(id => id <= 0))
            errors.Add("Scada:CSharpScripts:AuthorizedWriteTags 只能包含正整数测点编号。");
        if (options.MaxChildProcesses is < 0 or > CSharpScriptLimits.MaxChildProcesses)
            errors.Add($"Scada:CSharpScripts:MaxChildProcesses 必须在 0～{CSharpScriptLimits.MaxChildProcesses} 之间。");
        if (options.MemoryLimitMb is < CSharpScriptLimits.MinMemoryLimitMb or > CSharpScriptLimits.MaxMemoryLimitMb)
            errors.Add($"Scada:CSharpScripts:MemoryLimitMb 必须在 {CSharpScriptLimits.MinMemoryLimitMb}～{CSharpScriptLimits.MaxMemoryLimitMb} 兆字节之间。");
        if (options.WorkerLifetimeCpuMs is < 1_000 or > 3_600_000)
            errors.Add("Scada:CSharpScripts:WorkerLifetimeCpuMs 必须在 1000～3600000 毫秒之间。");
        if (options.AllowedDirectories is { } directories)
        {
            foreach (var directory in directories)
            {
                if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory))
                    errors.Add("Scada:CSharpScripts:AllowedDirectories 的每一项都必须是绝对路径。");
                else if (File.Exists(directory))
                    errors.Add($"Scada:CSharpScripts:AllowedDirectories 指向的是文件：{directory}");
                else if (string.Equals(Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar),
                    Path.GetPathRoot(Path.GetFullPath(directory))?.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                    errors.Add("Scada:CSharpScripts:AllowedDirectories 不能包含磁盘根目录。");
            }
        }
        if (options.RequireScriptSignature)
        {
            var publicKeys = options.ScriptTrustedPublicKeys?.Where(key => !string.IsNullOrWhiteSpace(key)).ToArray() ?? [];
            if (string.IsNullOrWhiteSpace(options.ScriptSigningPrivateKeyPath) && publicKeys.Length == 0)
                errors.Add("开启 Scada:CSharpScripts:RequireScriptSignature 时必须配置 ScriptSigningPrivateKeyPath 或 ScriptTrustedPublicKeys。");
            if (!string.IsNullOrWhiteSpace(options.ScriptSigningPrivateKeyPath) && !File.Exists(options.ScriptSigningPrivateKeyPath))
                errors.Add($"Scada:CSharpScripts:ScriptSigningPrivateKeyPath 文件不存在：{options.ScriptSigningPrivateKeyPath}");
        }
        if (options.PolicyVersion is not null && options.PolicyVersion.Length > 64)
            errors.Add("Scada:CSharpScripts:PolicyVersion 不能超过 64 个字符。");
        if (options.CpuTimeMs is < CSharpScriptLimits.MinCpuTimeMs or > CSharpScriptLimits.MaxCpuTimeMs)
            errors.Add($"Scada:CSharpScripts:CpuTimeMs 必须在 {CSharpScriptLimits.MinCpuTimeMs}～{CSharpScriptLimits.MaxCpuTimeMs} 毫秒之间。");
        if (options.MaxOutputBytes is < CSharpScriptLimits.MinMaxOutputBytes or > CSharpScriptLimits.MaxMaxOutputBytes)
            errors.Add($"Scada:CSharpScripts:MaxOutputBytes 必须在 {CSharpScriptLimits.MinMaxOutputBytes}～{CSharpScriptLimits.MaxMaxOutputBytes} 字节之间。");
        return errors;
    }
}

public sealed class CSharpScriptOptionsValidator : IValidateOptions<CSharpScriptOptions>
{
    public ValidateOptionsResult Validate(string? name, CSharpScriptOptions options)
    {
        var errors = CSharpScriptOptionsValidation.Validate(options);
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
