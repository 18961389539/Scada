namespace Scada.Server.Projects;

/// <summary>
/// 单个网关的配置应用情况：CurrentRevision 是服务端按当前已提交配置算出的版本，
/// AppliedRevision 是网关心跳上报的已应用版本，两者一致且在线才算已应用。
/// </summary>
public sealed record ProjectGatewayApplyStatus(
    int Id,
    string Name,
    bool Enabled,
    bool Online,
    string? AgentVersion,
    string? CurrentRevision,
    string? AppliedRevision,
    bool Applied,
    long LastSeenTs,
    string? Error);

/// <summary>
/// 一次导入/回滚后拆开显示的三个阶段：配置已保存、运行时已加载、网关已应用。
/// 保存成功不代表运行时已加载，运行时加载也不代表各网关已拉取并应用对应版本。
/// </summary>
public sealed record ProjectPublishStatus(
    bool Saved,
    int? VersionId,
    bool RuntimeLoaded,
    string? RuntimeError,
    bool GatewaysApplied,
    IReadOnlyList<ProjectGatewayApplyStatus> Gateways,
    string? State = null,
    string? ErrorCode = null,
    string? CorrelationId = null);

public sealed record ProjectRuntimeSnapshotInfo(
    int Version,
    int CollectionVersion,
    long LoadedAt,
    int DeviceCount,
    int TagCount,
    int AlarmRuleCount);

public sealed record ProjectDeviceConnectionState(
    int Id,
    string Name,
    bool Enabled,
    bool Online,
    string? Error,
    int? GatewayId);

/// <summary>
/// 回滚完成后的现场核对：运行时快照已切到回滚后的配置、各设备连接状态、各网关版本，
/// 并确认站点级监听地址与本机凭据（设备 OPC 口令等）保持原值。
/// </summary>
public sealed record ProjectRollbackVerification(
    int VersionId,
    ProjectRuntimeSnapshotInfo Runtime,
    IReadOnlyList<ProjectDeviceConnectionState> Devices,
    IReadOnlyList<ProjectGatewayApplyStatus> Gateways,
    bool GatewaysApplied,
    bool SiteSettingsPreserved,
    bool LocalCredentialsPreserved,
    IReadOnlyList<string> ListenAddresses);
