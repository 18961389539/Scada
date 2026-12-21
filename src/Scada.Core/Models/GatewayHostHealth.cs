namespace Scada.Core.Models;

/// <summary>网关宿主某一个健康维度的判定结果：Ok 表示该项通过，Detail 为未通过原因或补充说明。</summary>
public sealed record GatewayFacet(bool Ok, string? Detail = null);

/// <summary>
/// 网关宿主五态：进程活着、配置可用、采集有效、上传畅通、允许下发。
/// 五个维度必须独立判定、分别展示，不能用单一的在线/离线掩盖真正的故障点：
/// 例如升级后驱动加载失败时，进程仍活着、上次确认的配置仍可用，但采集无效且不允许下发。
/// </summary>
public sealed record GatewayHostHealth(
    GatewayFacet ProcessAlive,
    GatewayFacet ConfigurationUsable,
    GatewayFacet AcquisitionValid,
    GatewayFacet UploadSmooth,
    GatewayFacet CommandDispatchAllowed,
    long ObservedTs);

public static class GatewayHostHealthRules
{
    public const int MaxDetailLength = 300;

    /// <summary>反序列化得到的五态必须五个维度齐全、原因长度受限，避免不可信心跳把超大文本写进管理视图。</summary>
    public static bool IsWellFormed(GatewayHostHealth? health) =>
        health is not null && health.ObservedTs >= 0
        && Facet(health.ProcessAlive) && Facet(health.ConfigurationUsable) && Facet(health.AcquisitionValid)
        && Facet(health.UploadSmooth) && Facet(health.CommandDispatchAllowed);

    private static bool Facet(GatewayFacet? facet) => facet is not null && (facet.Detail?.Length ?? 0) <= MaxDetailLength;
}

public static class GatewayKeyRotationPhases
{
    public const string None = "none";
    public const string Pending = "pending";
    public const string Expired = "expired";
    public const string Completed = "completed";
}

/// <summary>
/// 令牌轮换的双阶段切换记录：
/// 第一阶段（pending/expired）下发新密钥并保留旧密钥在宽限期内继续有效；
/// 第二阶段（completed）目标机首次用新密钥通过认证后转正新密钥、作废旧密钥。
/// </summary>
public sealed record GatewayKeyRotationInfo(
    string Phase, long RequestedTs, long ExpiresTs, string? RequestedBy, long? CompletedTs, string? CompletedBy);