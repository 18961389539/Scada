namespace Scada.Core.Models;

/// <summary>
/// 网关统一生命周期状态。九种状态互斥，由 <see cref="GatewayLifecycleStateMachine"/> 按固定优先级判定：
/// 安全/永久失败优先，其次升级/回退操作，再按是否已配置、连接与缓存能力区分离线/降级/补传/就绪。
/// </summary>
public static class GatewayLifecycleStates
{
    public const string Provisioning = "Provisioning";
    public const string Ready = "Ready";
    public const string Degraded = "Degraded";
    public const string Offline = "Offline";
    public const string Syncing = "Syncing";
    public const string UpgradePending = "UpgradePending";
    public const string Upgrading = "Upgrading";
    public const string Rollback = "Rollback";
    public const string Failed = "Failed";

    public static readonly IReadOnlyList<string> All =
    [
        Provisioning, Ready, Degraded, Offline, Syncing, UpgradePending, Upgrading, Rollback, Failed
    ];

    public static bool IsValid(string? state) => state is Provisioning or Ready or Degraded or Offline
        or Syncing or UpgradePending or Upgrading or Rollback or Failed;
}

/// <summary>生命周期状态快照；Reason 仅保存脱敏后的短原因，不包含密钥或设备口令。</summary>
public sealed record GatewayLifecycleStatus(
    string State,
    string? Reason = null,
    string? CurrentVersion = null,
    string? TargetVersion = null,
    string? PreviousVersion = null,
    string? OperationId = null,
    long UpdatedTs = 0,
    string? DetailedState = null)
{
    public const int MaxReasonLength = 300;

    public static bool IsWellFormed(GatewayLifecycleStatus? status) =>
        status is not null && GatewayLifecycleStates.IsValid(status.State)
        && (status.Reason?.Length ?? 0) <= MaxReasonLength
        && (status.CurrentVersion?.Length ?? 0) <= 64
        && (status.TargetVersion?.Length ?? 0) <= 64
        && (status.PreviousVersion?.Length ?? 0) <= 64
        && (status.DetailedState?.Length ?? 0) <= 64
        && status.UpdatedTs >= 0;
}

/// <summary>生命周期判定输入。所有布尔维度独立传入，避免由单一 online 标志掩盖缓存或升级故障。</summary>
public sealed record GatewayLifecycleInput(
    bool HasConfirmedConfiguration,
    bool Blocked,
    bool VersionIncompatible,
    bool UpgradePending,
    bool UpgradeActive,
    bool RollbackActive,
    bool Connected,
    bool ConfigurationApplying,
    bool AcquisitionValid,
    bool UploadSmooth,
    bool CommandDispatchAllowed,
    bool StoragePaused,
    bool StorageWarning,
    bool CertificateExpiring,
    bool CertificateExpired,
    bool BackfillActive,
    long PendingBatches,
    bool HasFaultedWorker);

public static class GatewayLifecycleStateMachine
{
    /// <summary>
    /// 固定优先级：Failed → Rollback → Upgrading → UpgradePending → Provisioning → Offline → Syncing → Ready → Degraded。
    /// 断网但已有确认配置且仍可采集缓存时是 Offline；如果断网同时缓存/采集能力已损坏则降级为 Degraded。
    /// </summary>
    public static string Resolve(GatewayLifecycleInput input)
    {
        if (input.Blocked || input.VersionIncompatible || input.CertificateExpired) return GatewayLifecycleStates.Failed;
        if (input.RollbackActive) return GatewayLifecycleStates.Rollback;
        if (input.UpgradeActive) return GatewayLifecycleStates.Upgrading;
        if (input.UpgradePending) return GatewayLifecycleStates.UpgradePending;
        if (!input.HasConfirmedConfiguration) return GatewayLifecycleStates.Provisioning;

        if (!input.Connected)
        {
            if (input.StoragePaused || input.StorageWarning || input.HasFaultedWorker) return GatewayLifecycleStates.Degraded;
            if (!input.ConfigurationApplying && !input.AcquisitionValid) return GatewayLifecycleStates.Degraded;
            return GatewayLifecycleStates.Offline;
        }

        if (input.BackfillActive) return GatewayLifecycleStates.Syncing;
        if (input.ConfigurationApplying || !input.AcquisitionValid || !input.UploadSmooth || !input.CommandDispatchAllowed
            || input.StoragePaused || input.StorageWarning || input.HasFaultedWorker || input.CertificateExpiring)
            return GatewayLifecycleStates.Degraded;
        return GatewayLifecycleStates.Ready;
    }

    public static GatewayLifecycleStatus Build(
        GatewayLifecycleInput input,
        long nowTs,
        string? reason = null,
        string? currentVersion = null,
        string? targetVersion = null,
        string? previousVersion = null,
        string? operationId = null,
        string? detailedState = null) =>
        new(Resolve(input), Clip(reason), ClipVersion(currentVersion), ClipVersion(targetVersion),
            ClipVersion(previousVersion), operationId?.Length <= 64 ? operationId : null, nowTs,
            detailedState?.Length <= 64 ? detailedState : null);

    private static string? Clip(string? value) =>
        value is null ? null : value.Length <= GatewayLifecycleStatus.MaxReasonLength ? value : value[..GatewayLifecycleStatus.MaxReasonLength];

    private static string? ClipVersion(string? value) =>
        value is null ? null : value.Length <= 64 ? value : value[..64];
}

/// <summary>网关证书公开状态（随心跳上报，仅含主题/指纹/有效期，不含私钥或证书文件路径）。</summary>
public sealed record GatewayCertificateReport(
    string Subject,
    string Thumbprint,
    long NotAfterTs,
    bool ExpiringSoon,
    bool Expired,
    int DaysRemaining,
    string? Warning = null)
{
    public const int MaxSubjectLength = 500;
    public const int MaxWarningLength = 300;

    public static bool IsValid(GatewayCertificateReport? report, long nowTs)
    {
        if (report is null || report.Subject.Length > MaxSubjectLength || string.IsNullOrWhiteSpace(report.Thumbprint)
            || report.Thumbprint.Length is < 16 or > 128 || !report.Thumbprint.All(Uri.IsHexDigit)
            || report.NotAfterTs < 1 || report.NotAfterTs > nowTs + 100L * 365 * 86_400_000
            || report.DaysRemaining is < -36500 or > 36500
            || (report.Warning?.Length ?? 0) > MaxWarningLength) return false;
        return !report.Expired && !report.ExpiringSoon || report.NotAfterTs <= nowTs + 366L * 86_400_000;
    }
}

public static class GatewayReleaseOperationKinds
{
    public const string Upgrade = "Upgrade";
    public const string Rollback = "Rollback";
    public static bool IsValid(string? kind) => kind is Upgrade or Rollback;
}

public static class GatewayReleaseOperationStates
{
    public const string Pending = "Pending";
    public const string Offered = "Offered";
    public const string Downloading = "Downloading";
    public const string Applying = "Applying";
    public const string RollingBack = "RollingBack";
    public const string Succeeded = "Succeeded";
    public const string Failed = "Failed";
    public const string RolledBack = "RolledBack";
    public const string Expired = "Expired";
    public const string Cancelled = "Cancelled";

    public static bool IsTerminal(string? state) =>
        state is Succeeded or Failed or RolledBack or Expired or Cancelled;

    public static bool IsValid(string? state) =>
        state is Pending or Offered or Downloading or Applying or RollingBack or Succeeded or Failed or RolledBack or Expired or Cancelled;
}

public static class GatewayReleaseReportPhases
{
    public const string Accepted = "Accepted";
    public const string Staging = "Staging";
    public const string Applying = "Applying";
    public const string RollingBack = "RollingBack";
    public const string Succeeded = "Succeeded";
    public const string RolledBack = "RolledBack";
    public const string Failed = "Failed";
}

/// <summary>中心保存的网关发布包元数据。包内容只在网关下载时读取，列表接口不返回二进制。</summary>
public sealed record GatewayReleasePackageInfo(
    string Id,
    string Version,
    string Sha256,
    long SizeBytes,
    string Product,
    long UploadedTs,
    string UploadedBy,
    int FileCount = 0);

public sealed record GatewayReleaseOperationInfo(
    Guid Id,
    int GatewayId,
    string Kind,
    string TargetVersion,
    string? FromVersion,
    string? ReleaseId,
    string? Sha256,
    long? SizeBytes,
    string State,
    string? Error,
    string? ErrorCode,
    bool RollbackOnFailure,
    long CreatedTs,
    long UpdatedTs,
    string? RequestedBy,
    string? ResultVersion = null,
    long? CompletedTs = null);

/// <summary>下发给网关的发布操作。Release 只包含相对下载路径，完整地址由网关按当前中心节点拼接。</summary>
public sealed record GatewayReleaseOperation(
    Guid Id,
    string Kind,
    string TargetVersion,
    string? ReleaseId,
    string? Sha256,
    long? SizeBytes,
    string? DownloadPath,
    long ExpiresTs,
    bool RollbackOnFailure,
    string? FromVersion = null);

public sealed record GatewayReleaseOffer(long ServerTs, GatewayReleaseOperation? Operation, Guid? ActiveOperationId = null);

public sealed record GatewayReleaseReport(
    Guid OperationId,
    string Phase,
    string? Message = null,
    string? CurrentVersion = null,
    string? ErrorCode = null);

public sealed record GatewayReleaseAcknowledgement(Guid OperationId, string State);

public sealed record GatewayConfigurationRevisionInfo(
    string Revision,
    long CreatedTs,
    int DeviceCount,
    int EnabledDeviceCount,
    int TagCount,
    bool Current,
    bool Applied);

public sealed record GatewayConfigurationAuditEntry(
    long Ts,
    string Action,
    string UserName,
    string Result,
    string? Revision,
    string? Details,
    bool PendingDelivery = false);

public sealed record GatewayConfigurationAuditReport(
    int GatewayId,
    string CurrentRevision,
    string? AppliedRevision,
    IReadOnlyList<GatewayConfigurationRevisionInfo> Revisions,
    IReadOnlyList<GatewayConfigurationAuditEntry> Audit);

public sealed record GatewayDiagnosticWarning(string Code, string Message, string Severity = "Warning");
