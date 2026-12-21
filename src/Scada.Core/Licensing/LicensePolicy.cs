namespace Scada.Core.Licensing;

/// <summary>许可状态：试用、已激活、临期与三种受限状态（到期、无效、时钟异常）。</summary>
public enum LicenseStatus
{
    /// <summary>试用期内。</summary>
    Trial,
    /// <summary>已激活且有效。</summary>
    Active,
    /// <summary>已激活，但临近到期（前端需弹窗提醒）。</summary>
    ExpiringSoon,
    /// <summary>试用或授权已到期。</summary>
    Expired,
    /// <summary>激活码无效（签名、机器码、格式）。</summary>
    Invalid,
    /// <summary>检测到系统时间被回拨。</summary>
    Tampered
}

/// <summary>
/// 许可影响的五个产品能力面：到期影响范围、合同约定的处置规则与现场续期都按这五类说明与执行。
/// 受限状态下默认五类全部拒绝（仅保留登录、授权、本地化与健康检查等恢复入口）。
/// </summary>
public enum LicenseCapability
{
    /// <summary>监视：实时数据、画面、历史查询与站点数据面（后台采集与历史入库继续）。</summary>
    Monitoring,
    /// <summary>报警：报警查看与确认、声光与通知（后台报警评估与记录继续）。</summary>
    Alarms,
    /// <summary>导出：报表、历史/测点/工程导出与诊断包下载。</summary>
    Export,
    /// <summary>维护：诊断、备份恢复、维护任务与组态/系统设置。</summary>
    Maintenance,
    /// <summary>写控制：控制下发、配方下载、顺控、外部写与 C# 脚本写回。</summary>
    WriteControl
}

/// <summary>某个能力在某个许可状态下的处置：允许、允许但提示、拒绝。</summary>
public enum LicenseDisposition
{
    Allowed,
    Warned,
    Denied
}

/// <summary>许可影响范围的一行：当前处置、到期后的处置，以及受限时后台是否继续。</summary>
public sealed record LicenseImpactItem(
    LicenseCapability Capability,
    LicenseDisposition Current,
    LicenseDisposition AfterExpiry,
    bool BackgroundContinues);

/// <summary>
/// 许可处置规则（单一来源）：闸门、引擎输出、前端影响范围展示与现场手册都从这里取结论。
/// 受限状态默认拒绝全部五类能力；合同约定可以继续使用的能力由 <c>Scada:License:AllowedWhenBlocked</c> 显式列出。
/// </summary>
public static class LicensePolicy
{
    public static readonly LicenseCapability[] AllCapabilities = Enum.GetValues<LicenseCapability>();

    public static bool IsBlocked(LicenseStatus status) =>
        status is LicenseStatus.Expired or LicenseStatus.Invalid or LicenseStatus.Tampered;

    public static LicenseDisposition Disposition(
        LicenseStatus status,
        LicenseCapability capability,
        IReadOnlyCollection<LicenseCapability>? allowedWhenBlocked = null)
    {
        if (!IsBlocked(status))
        {
            // 临期仍全部可用，只是界面和提示按提醒节奏持续告警。
            return status == LicenseStatus.ExpiringSoon ? LicenseDisposition.Warned : LicenseDisposition.Allowed;
        }

        return allowedWhenBlocked is not null && allowedWhenBlocked.Contains(capability)
            ? LicenseDisposition.Allowed
            : LicenseDisposition.Denied;
    }

    public static bool Allows(
        LicenseStatus status,
        LicenseCapability capability,
        IReadOnlyCollection<LicenseCapability>? allowedWhenBlocked = null) =>
        Disposition(status, capability, allowedWhenBlocked) != LicenseDisposition.Denied;

    /// <summary>
    /// 受限时仍由后台继续的部分：采集与历史入库（监视）、报警评估与记录（报警）不随网页锁定而停；
    /// 导出、维护与写控制没有后台续跑的意义，一律停止。
    /// </summary>
    public static bool BackgroundContinues(LicenseCapability capability) =>
        capability is LicenseCapability.Monitoring or LicenseCapability.Alarms;

    /// <summary>五类能力的影响范围（顺序固定，供接口与界面直接展示）。</summary>
    public static LicenseImpactItem[] Impact(
        LicenseStatus status,
        IReadOnlyCollection<LicenseCapability>? allowedWhenBlocked = null)
    {
        var allowed = allowedWhenBlocked ?? [];
        return AllCapabilities
            .Select(capability => new LicenseImpactItem(
                capability,
                Disposition(status, capability, allowed),
                allowed.Contains(capability) ? LicenseDisposition.Allowed : LicenseDisposition.Denied,
                BackgroundContinues(capability)))
            .ToArray();
    }
}