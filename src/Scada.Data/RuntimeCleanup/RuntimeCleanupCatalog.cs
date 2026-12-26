using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;

namespace Scada.Data.RuntimeCleanup;

public enum RuntimeCleanupPolicy
{
    /// <summary>删除对应配置实体时必须清理或关闭这些运行行。</summary>
    MustClean = 0,
    /// <summary>运行痕迹、审计或历史样本，删除配置时保留。</summary>
    Retain = 1
}

public sealed record RuntimeCleanupEntry(
    string RuntimeEntity,
    RuntimeCleanupPolicy Policy,
    IReadOnlyList<string> ConfigEntities,
    string Reason,
    string? Hook = null);

/// <summary>
/// 配置实体到必须清理的运行表的集中清单。历史库仍按测点编号存储，删除时不做在线大清理，因此不在本清单。
/// 新增运行表时必须在此登记，并用测试守门；MustClean 项可通过 <see cref="Register"/> 挂上清理实现。
/// </summary>
public static class RuntimeCleanupCatalog
{
    public static IReadOnlyList<RuntimeCleanupEntry> Entries { get; } =
    [
        Must<AlarmEvent>("Tag", "Device", "AlarmRule", "关闭仍在活动的报警；已结束记录保留。", "CloseOpenAlarmEvents"),
        Retain<AlarmActivity>("报警活动轨迹，删除规则后仍要能追查。"),
        Retain<AlarmMonitoringGap>("报警监控缺口记录，删除规则后仍要能追查。"),
        Retain<AlarmRollup>("报警预聚合按测点编号保留，不做在线大清理。"),
        Retain<AlarmRollupState>("预聚合游标随库保留。"),
        Retain<AlarmNotificationLog>("通知发送记录。"),
        Retain<NotificationOutbox>("发件箱与失败重试记录。"),
        Retain<AlarmEventOutbox>("报警事件发件箱：逻辑事件与处理状态留痕，不随配置删除清理。"),
        Retain<EscalationScanState>("报警升级扫描跨轮次游标，重启/接管后从游标继续扫描。"),
        Retain<GatewayInboxBatch>("网关收件批次。"),
        Retain<KioskMonitorSession>("看板监控会话按过期时间自行清理，不随配置删除。"),
        Retain<LocalControlCommand>("本机控制命令留痕，接管核对仍要读取。"),
        Retain<GatewayControlCommand>("网关控制命令留痕。"),
        Retain<ControlCommand>("统一控制命令模型与最终执行校验结果留痕，供幂等重放、审计与事故复盘。"),
        Retain<McpIdempotencyRecord>("MCP 幂等记录。"),
        Must<OeeLineSample>("ProductionLine", "删除产线时清掉样本。", "OeeEndpoints.DeleteLine"),
        Must<OeeRollup>("ProductionLine", "删除产线时清掉预聚合。", "OeeEndpoints.DeleteLine"),
        Must<OeeCounterEvent>("ProductionLine", "删除产线时清掉计数事件（回绕、复位、异常下降）。", "OeeEndpoints.DeleteLine"),
        Must<OeeCounterReset>("ProductionLine", "删除产线时清掉尚未消费的人工复位声明。", "OeeEndpoints.DeleteLine"),
        Must<OeeExcludedInterval>("ProductionLine", "删除产线时清掉采集异常排除区间。", "OeeEndpoints.DeleteLine"),
        Retain<OeeRollupState>("全局滚动水位（Id = 1），不能按产线删除。"),
        Retain<BusinessRecomputeRun>("业务重算差异报告与输入/结果指纹，供规则变更追溯，不随配置删除清理。"),
        Must<SpcSample>("SpcChart", "删除控制图时清掉样本。", "SpcChartDelete"),
        Must<SpcBaseline>("SpcChart", "删除控制图时清掉控制限基线留档。", "SpcChartDelete"),
        Must<SpcViolation>("SpcChart", "删除控制图时清掉违例。", "SpcChartDelete"),
        Retain<TraceabilityRecord>("追溯记录按任务编号保留，供事后查询。"),
        Retain<TraceabilityAttempt>("追溯尝试记录。"),
        Retain<TraceabilityPendingScan>("待扫描队列按有效期自行清理，删除任务时无需在线大清理。"),
        Retain<TraceabilityScanEvent>("扫码接收流水，删除任务后仍要能追查扫码到达与触发。"),
        Retain<TraceabilityManualRecord>("人工补录记录独立保留，不覆盖原始采集。"),
        Retain<TraceabilityMaterialLot>("原材料批次档案，供批次反查与单件全过程追溯。"),
        Retain<TraceabilityMaterialBinding>("原材料批次与 SN 的投料绑定记录，只追加保留。"),
        Retain<RecipeDownload>("配方下发历史，接管核对仍要读取。"),
        Retain<RecipeDownloadVerification>("配方下发核对记录只追加保留，供交接与事后追溯。"),
        Retain<ReportRun>("报表运行归档记录。"),
        Retain<ReportApproval>("报表审批记录。"),
        Retain<ReportJob>("报表作业队列与执行留痕，模板删除后仍可追查历史作业。"),
        Must<CalcJobState>("CalcJob", "删除计算任务时清掉运行状态。", "CalcJobConfiguration.Delete"),
        Must<CalcJobSnapshot>("CalcJob", "删除计算任务时清掉快照。", "CalcJobConfiguration.Delete"),
        Must<CalcJobExecution>("CalcJob", "删除计算任务时清掉执行记录。", "CalcJobConfiguration.Delete"),
        Must<ShiftSettlement>("CalcJob", "删除计算任务时清掉按班次冻结的结算记录。", "CalcJobConfiguration.Delete"),
        Retain<OperationLog>("操作审计，配置删除后仍要保留。"),
        Retain<QualityInspection>("检验记录可追溯，不随测点或产品删除而清理。"),
        Retain<QualityInspectionRevision>("检验记录修订历史同样保留。"),
        Retain<QualityInspectionItem>("检验项目实测值随检验记录保留。"),
        Retain<QualitySnBinding>("SN 归属供历史追溯，产品删除后仍保留。"),
        Retain<QualityDisposition>("不合格处置记录随检验记录保留。"),
        Retain<QualityDispositionEvent>("不合格处置时间线随处置单保留。"),
        Must<DowntimeEvent>("ProductionLine", "删除产线时清掉停机事件。", "OeeEndpoints.DeleteLine"),
        Must<ProductionCountCorrection>("ProductionLine", "删除产线时清掉产量修正。", "OeeEndpoints.DeleteLine"),
        Retain<ControlSequenceRun>("顺控运行历史，接管核对仍要读取。"),
        Retain<ProductionBatch>("生产批次记录，接管核对仍要读取。"),
        Retain<ControlRequest>("控制复核请求历史。"),
        Must<ControlLockout>("Tag", "Device", "删除测点或设备时解除仍有效的挂牌。", "ControlLockoutOnDelete"),
        Must<DeviceControlState>("Device", "删除设备时清掉控制状态。", "DeviceControlStateOnDelete"),
        Must<DeviceAcquisitionState>("Device", "删除设备时清掉采集路径状态。", "DeviceAcquisitionStateOnDelete"),
        Must<MomentaryLease>("Tag", "清理删除测点后残留的点动租约行；删除前须先由 MomentaryControlService 失电优先释放。", "MomentaryLeaseOnDelete"),
        Must<AnnunciatorSilence>("AnnunciatorPanel", "删除光字牌时清掉消音状态。", "AnnunciatorSilenceOnDelete"),
        Must<GatewayDataStream>("AcquisitionGateway", "删除网关时清掉数据流游标。", "GatewayDelete"),
        Must<GatewayArchiveCursor>("AcquisitionGateway", "删除网关时清掉归档游标。", "GatewayDelete"),
        Must<GatewayDeviceHealth>("Device", "AcquisitionGateway", "删除设备或网关时清掉健康行。", "GatewayDeviceAlarms"),
        Must<GatewayBatchTrace>("AcquisitionGateway", "删除网关时清掉批次三阶段轨迹。", "GatewayDelete"),
        Must<GatewayStorageReportRow>("AcquisitionGateway", "删除网关时清掉最近一次容量与暂停报告。", "GatewayDelete"),
        Retain<ShiftHandover>("值班交接记录：提交后冻结版本供跨班追溯，不随配置删除清理。"),
        Retain<ShiftHandoverFollowUp>("跨班跟进事项：引用原记录并保留到显式关闭。"),
        Retain<KioskDutySession>("Kiosk 值守会话：资格按过期与吊销自行失效，保留供追溯。"),
        Retain<KioskDwellRecord>("Kiosk 轮播停留记录：与人工确认分开留痕，不随播放列表删除清理。"),
        Retain<KioskConfirmationRecord>("Kiosk 人工确认记录：签收留痕只追加保留。"),
        Retain<DeviceStateTransition>("统一设备状态变更记录：配置删除后仍要能追溯状态切换原因，只追加保留。"),
        Retain<AuthRefreshSession>("持久化刷新令牌摘要（仅 SHA-256）：按过期时间自然失效，不随配置删除清理。"),
        Retain<AuthAccessSession>("Access Token jti 与会话家族映射：供登出与重放吊销联动，按过期时间失效。"),
        Retain<AuthRevokedSession>("跨节点撤销的 Access Token jti：必须跨配置删除与重启保留，按过期时间清理。"),
        Retain<AuthRealtimeConnection>("SignalR 实时连接的节点标识与心跳：由心跳工作器按在线状态维护。"),
        Retain<AuthSessionRevocationEvent>("节点间撤销事件：由撤销事件 worker 按 1 小时窗口清理，不随配置删除清理。"),
        Retain<AuthMfaTicket>("MFA 一次性票据按使用/过期失效，保留短窗口供防重放核对。"),
        Retain<LoginRiskRecord>("登录风险统计窗口用于识别暴力尝试与异常登录，按自身过期窗口清理。"),
        Retain<ConsistencyCheckRecord>("跨库一致性对账与修复留痕：不随配置删除清理，支持事后追溯。")
    ];

    private static readonly ConcurrentDictionary<string, Func<RuntimeDbContext, IReadOnlyCollection<int>, CancellationToken, Task>> Hooks = new(StringComparer.Ordinal);

    public static IReadOnlyCollection<Type> RequiredRuntimeEntities() =>
        typeof(RuntimeDbContext).GetProperties()
            .Where(p => p.PropertyType.IsGenericType && p.PropertyType.GetGenericTypeDefinition() == typeof(DbSet<>))
            .Select(p => p.PropertyType.GetGenericArguments()[0])
            .ToArray();

    /// <summary>为 MustClean 钩子名挂上实际清理。新增运行表时先在 Entries 登记，再在这里注册实现。</summary>
    public static void Register(string hook, Func<RuntimeDbContext, IReadOnlyCollection<int>, CancellationToken, Task> cleanup)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hook);
        ArgumentNullException.ThrowIfNull(cleanup);
        Hooks[hook] = cleanup;
    }

    public static bool TryGetHook(string hook, out Func<RuntimeDbContext, IReadOnlyCollection<int>, CancellationToken, Task> cleanup) =>
        Hooks.TryGetValue(hook, out cleanup!);

    private static RuntimeCleanupEntry Must<T>(string config, string reason, string hook) =>
        new(typeof(T).Name, RuntimeCleanupPolicy.MustClean, [config], reason, hook);

    private static RuntimeCleanupEntry Must<T>(string config1, string config2, string reason, string hook) =>
        new(typeof(T).Name, RuntimeCleanupPolicy.MustClean, [config1, config2], reason, hook);

    private static RuntimeCleanupEntry Must<T>(string config1, string config2, string config3, string reason, string hook) =>
        new(typeof(T).Name, RuntimeCleanupPolicy.MustClean, [config1, config2, config3], reason, hook);

    private static RuntimeCleanupEntry Retain<T>(string reason) =>
        new(typeof(T).Name, RuntimeCleanupPolicy.Retain, [], reason);
}
