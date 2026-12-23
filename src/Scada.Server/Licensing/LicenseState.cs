using Scada.Core.Licensing;

namespace Scada.Server.Licensing;

/// <summary>对外暴露的授权快照，同时用于 <c>/api/license</c> 响应。</summary>
public sealed record LicenseSnapshot(
    LicenseStatus Status,
    string MachineId,
    string Message,
    string? LicenseId,
    string? Customer,
    DateTimeOffset? ExpiresAt,
    int DaysRemaining,
    int MaxDevices,
    int MaxTags,
    string[] Features,
    DateTimeOffset? TrialEndsAt,
    int TrialDays,
    LicenseImpactItem[] Impact,
    LicenseReminderStage[] Reminders,
    DateTimeOffset? NextReminderAt,
    string RenewalContact)
{
    /// <summary>过期、无效或时钟异常时，除登录、授权与健康检查等恢复入口外，按 <see cref="Impact"/> 的处置规则执行。</summary>
    public bool Blocked => LicensePolicy.IsBlocked(Status);
}

/// <summary>激活前预览：新激活码的内容、变更类型与本机当前用量（Devices / Tags）。</summary>
public sealed record LicensePreview(
    string LicenseId,
    string Customer,
    DateTimeOffset ExpiresAt,
    int DaysRemaining,
    int MaxDevices,
    int MaxTags,
    string[] Features,
    int Devices,
    int Tags,
    LicenseChangeKind ChangeKind = LicenseChangeKind.New,
    string? PreviousLicenseId = null,
    DateTimeOffset? PreviousExpiresAt = null);

/// <summary>授权状态迁移与激活事件（落盘保留最近若干条，供现场续期对账）。</summary>
public static class LicenseHistoryEvents
{
    public const string Activated = "activated";
    public const string Renewed = "renewed";
    public const string MachineReplaced = "machine-replaced";
    public const string Shortened = "shortened";
    public const string Reissued = "reissued";
    public const string ExpiringSoon = "expiring-soon";
    public const string Expired = "expired";
    public const string Invalid = "invalid";
    public const string Tampered = "tampered";
    public const string Recovered = "recovered";
    /// <summary>换机后登记旧站停用凭证，待核销记录关闭。</summary>
    public const string MachineWriteOffClosed = "machine-writeoff-closed";

    public static string ForChange(LicenseChangeKind kind) => kind switch
    {
        LicenseChangeKind.New => Activated,
        LicenseChangeKind.Renewal => Renewed,
        LicenseChangeKind.MachineReplacement => MachineReplaced,
        LicenseChangeKind.Shortened => Shortened,
        _ => Reissued
    };
}

public sealed record LicenseHistoryEntry(
    long Ts,
    string Event,
    string Status,
    string? LicenseId,
    string? Customer,
    string? Detail);

/// <summary>
/// 恢复后的复核结果：重新校验会话（实时连接已随受限断开，客户端须重连重订阅）与未决操作
/// （审批中的控制申请、配方下载、点动保持租约在恢复时逐项复核；过期申请标记作废，不自动执行）。
/// </summary>
public sealed record LicenseRecoveryReport(
    DateTimeOffset VerifiedAt,
    string Trigger,
    string Status,
    string? LicenseId,
    string? Customer,
    DateTimeOffset? ExpiresAt,
    int RealtimeSessionsActive,
    int RealtimeSessionsAborted,
    int PendingControlRequests,
    int ExpiredControlRequests,
    int PendingRecipeDownloads,
    int ActiveMomentaryLeases,
    string Summary);

/// <summary>落盘状态：试用起点、激活码、最近一次运行时间（防时钟回拨）、事件历史与最近一次恢复复核。</summary>
public sealed class LicenseStateFile
{
    public long TrialStartedAt { get; set; }
    public string? ActivationCode { get; set; }
    public long LastSeenUtc { get; set; }
    public bool ClockTampered { get; set; }
    public List<LicenseHistoryEntry> History { get; set; } = [];
    public LicenseRecoveryReport? LastRecovery { get; set; }
    /// <summary>换机台账：旧站停用状态在完全离线时无法自动证明，激活换机许可只生成待核销记录。</summary>
    public List<LicenseMachineReplacement> MachineReplacements { get; set; } = [];
}

/// <summary>换机核销状态：离线只能登记凭证，不能自动声称旧机已停用。</summary>
public static class MachineWriteOffStatus
{
    public const string Pending = "pending-writeoff";
    public const string Closed = "closed";
}

/// <summary>
/// 换机记录：新站激活换机许可时生成（新站回执），旧站停用凭证需后续人工登记后才能核销。
/// 完全离线时无法证明旧机已停止使用，因此记录保持待核销，不自动关闭。
/// </summary>
public sealed record LicenseMachineReplacement(
    string Id,
    string PreviousMachineId,
    string NewMachineId,
    string LicenseId,
    string NewSiteReceipt,
    long RecordedTs,
    string Status,
    string? OldSiteDeactivationProof = null,
    long? ClosedTs = null,
    string? ClosedBy = null,
    string? Note = null);

public sealed class LicenseOptions
{
    public bool Enabled { get; set; } = true;
    /// <summary>未激活时的试用天数，默认 365 天（一年）。</summary>
    public int TrialDays { get; set; } = 365;
    /// <summary>剩余天数低于该值时进入 ExpiringSoon，前端弹窗提醒。</summary>
    public int WarningDays { get; set; } = 15;
    /// <summary>
    /// 到期前提示节奏（天）：到期前这些天数各提醒一次，从大到小。
    /// 与客户约定的提醒节奏改这里；留空表示只按 WarningDays 进入临期，不做分档提醒。
    /// </summary>
    public int[] ReminderDays { get; set; } = [30, 15, 7, 3, 1];
    /// <summary>
    /// 合同约定在受限状态下仍可继续使用的能力（默认全部拒绝）。
    /// 例如合同要求到期后仍可监视：填 ["Monitoring", "Alarms"]，闸门按能力分类放行，其余能力仍拒绝。
    /// </summary>
    public LicenseCapability[] AllowedWhenBlocked { get; set; } = [];
    /// <summary>续期责任人/联系方式（站点管理员与厂商接口人），显示在授权页与到期提醒中。</summary>
    public string RenewalContact { get; set; } = "";
    /// <summary>允许的时钟回拨容差（秒）。</summary>
    public int ClockSkewSeconds { get; set; } = 300;
    /// <summary>公钥 PEM；留空时使用程序集内嵌公钥（推荐，防止替换公钥伪造授权）。</summary>
    public string? PublicKey { get; set; }
}