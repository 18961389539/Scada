using Scada.Core.Enums;

namespace Scada.Core.Models;

/// <summary>一个已加载的驱动来源：内置驱动或外部插件。</summary>
public sealed record DriverRegistration(
    ProtocolType Protocol,
    string Name,
    string Version,
    bool IsPlugin,
    string? AssemblyPath,
    bool OverridesBuiltIn,
    DriverCapabilities? Capabilities = null,
    string? PluginId = null,
    int SdkVersion = 0,
    int ProtocolVersion = 0,
    string? MinimumRuntimeVersion = null,
    string? Sha256 = null,
    bool SignatureVerified = false,
    IReadOnlyList<DriverPluginDependency>? Dependencies = null,
    DriverPluginRuntimeDiagnostics? Runtime = null);

/// <summary>插件程序集加载失败的原因。加载失败不影响其余驱动与主程序启动。</summary>
public sealed record DriverPluginLoadFailure(string AssemblyPath, string Reason, string? Code = null);

/// <summary>插件依赖的程序集信息；IsHostProvided 表示由宿主共享提供，否则随插件包分发。</summary>
public sealed record DriverPluginDependency(string Name, string Version, string? Sha256, bool IsHostProvided);

/// <summary>插件生命周期中已安装到本地版本库的一个版本。</summary>
public sealed record DriverPluginInstalledVersion(
    string Version,
    string AssemblyFile,
    string Sha256,
    long InstalledTs);

/// <summary>插件版本生命周期诊断：当前生效版本、上一版本（可回滚目标）与启停状态。</summary>
public sealed record DriverPluginLifecycleEntry(
    string PluginId,
    string? ActiveVersion,
    string? PreviousVersion,
    bool Enabled,
    string Status,
    IReadOnlyList<DriverPluginInstalledVersion> InstalledVersions,
    string? LastError,
    long UpdatedTs);

/// <summary>安装前兼容性预检查问题；任一问题都会阻止安装/升级。</summary>
public sealed record DriverPluginPrecheckIssue(string Code, string Message);

/// <summary>从候选包解析出的插件元数据、能力矩阵与依赖清单。</summary>
public sealed record DriverPluginPackageInfo(
    string PluginId,
    string Version,
    ProtocolType Protocol,
    string PackageDirectory,
    string AssemblyFile,
    string Sha256,
    bool SignatureVerified,
    int SdkVersion,
    int ProtocolVersion,
    string MinimumRuntimeVersion,
    DriverCapabilities Capabilities,
    IReadOnlyList<DriverPluginDependency> Dependencies);

public sealed record DriverPluginPrecheckResult(
    bool Ok,
    DriverPluginPackageInfo? Package,
    IReadOnlyList<DriverPluginPrecheckIssue> Issues)
{
    public IReadOnlyList<string> Codes => Issues.Select(x => x.Code).Distinct(StringComparer.Ordinal).ToArray();
}

public sealed record DriverPluginOperationResult(
    bool Ok,
    string Action,
    string PluginId,
    string? ActiveVersion,
    string? PreviousVersion,
    string Message,
    DriverPluginPrecheckResult? Precheck = null,
    DriverPluginLifecycleEntry? Lifecycle = null);

/// <summary>插件运行时资源/异常隔离诊断快照。</summary>
public sealed record DriverPluginRuntimeDiagnostics(
    string PluginId,
    string Version,
    ProtocolType Protocol,
    bool Quarantined,
    long QuarantinedUntilTs,
    int ConsecutiveFailures,
    long Calls,
    long Failures,
    long Timeouts,
    long QuotaRejections,
    long QuarantineRejections,
    int OperationsPerSecondLimit,
    int MaxConcurrentOperations,
    int ActiveLeases);

/// <summary>宿主下发给每个插件实例的运行资源与异常隔离配额。</summary>
public sealed record DriverPluginResourceQuota(
    int MaxConcurrentOperations = 32,
    int MaxOperationsPerSecond = 200,
    int FailureThreshold = 3,
    int QuarantineMs = 60_000);

public sealed record DriverPluginCatalogSnapshot(
    long CapturedTs,
    string? PluginRoot,
    bool PluginLoadingEnabled,
    IReadOnlyList<DriverRegistration> Drivers,
    IReadOnlyList<DriverPluginLoadFailure> Failures,
    IReadOnlyList<DriverPluginLifecycleEntry>? Lifecycle = null,
    int PendingUnloadContexts = 0);
