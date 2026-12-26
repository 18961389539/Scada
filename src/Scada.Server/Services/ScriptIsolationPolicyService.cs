using Microsoft.Extensions.Options;
using Scada.Core.Scripting;
using Scada.Engine.Calculations;

namespace Scada.Server.Services;

/// <summary>汇总脚本运行时的 OS 隔离、网络/目录白名单、资源上限与签名审批状态，供能力接口与运维诊断复用。</summary>
public sealed class ScriptIsolationPolicyService(IOptions<CSharpScriptOptions> options, ICSharpScriptRunner runner)
{
    private readonly CSharpScriptOptions _options = options.Value;
    public bool Enabled => runner.Enabled;
    public string PolicyVersion { get; } = ScriptPolicyIdentity.Compose(options.Value.PolicyVersion,
        options.Value.DeniedTypes, options.Value.DeniedNamespaces,
        options.Value.AuthorizedSerialProfiles, options.Value.AuthorizedWriteTags);
    public string IsolationMode => OperatingSystem.IsWindows()
        ? (_options.RequireRestrictedIdentity ? "windows-low-privilege-job-object" : "windows-job-object")
        : _options.RequireSystemdSandbox ? "linux-systemd-sandbox-cgroup" : "process";
    public int MemoryLimitMb => Math.Clamp(_options.MemoryLimitMb, CSharpScriptLimits.MinMemoryLimitMb, CSharpScriptLimits.MaxMemoryLimitMb);
    public int CpuTimeMs => Math.Clamp(_options.CpuTimeMs, CSharpScriptLimits.MinCpuTimeMs, CSharpScriptLimits.MaxCpuTimeMs);
    public int MaxOutputBytes => Math.Clamp(_options.MaxOutputBytes, CSharpScriptLimits.MinMaxOutputBytes, CSharpScriptLimits.MaxMaxOutputBytes);
    public int MaxChildProcesses => Math.Clamp(_options.MaxChildProcesses, 0, CSharpScriptLimits.MaxChildProcesses);
    public bool AllowNetwork => _options.AllowNetwork;
    public bool RequireScriptSignature => _options.RequireScriptSignature;
    public string[] AllowedDirectories => (_options.AllowedDirectories ?? [])
        .Where(path => !string.IsNullOrWhiteSpace(path))
        .Select(Path.GetFullPath)
        .Append(string.IsNullOrWhiteSpace(_options.WorkingDirectoryRoot) ? "" : Path.GetFullPath(_options.WorkingDirectoryRoot))
        .Where(path => path.Length > 0)
        .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
        .ToArray();
    public IReadOnlyList<string> AuthorizedSerialProfiles => (_options.AuthorizedSerialProfiles ?? [])
        .Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
}
