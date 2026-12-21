namespace Scada.Server.Health;

// 健康中心内置异常文案。每条异常都必须给出原因、影响范围、建议处理方式和详情入口；
// 英文对照表见 Localization/messages.en-US.json（键为下列中文原文）。
internal static class SystemHealthIssueTexts
{
    public const string TimeoutTitle = "模块查询超时";
    public const string TimeoutCause = "该模块在限定时间内未返回结果，可能是数据库、磁盘或采集服务负载过高";
    public const string TimeoutImpact = "该模块本次指标与异常暂不可用，其他模块不受影响";
    public const string TimeoutSuggestion = "稍后重试；若持续超时，请检查数据库、磁盘和采集服务负载";

    public const string ErrorTitle = "模块查询失败";
    public const string ErrorCause = "模块采集指标时发生未预期异常";
    public const string ErrorImpact = "该模块本次指标与异常暂不可用，其他模块不受影响";
    public const string ErrorSuggestion = "查看服务日志定位异常原因，必要时重启对应后台服务";

    public const string ServiceFailedTitle = "服务运行指标采集失败";
    public const string ServiceFailedCause = "无法读取当前进程的 CPU、内存或线程信息";
    public const string ServiceFailedImpact = "服务运行状态不可见，其他模块仍正常展示";
    public const string ServiceFailedSuggestion = "检查服务进程权限与操作系统资源状态，并查看服务日志";

    public const string DevicesOfflineTitle = "设备通信异常：存在离线设备";
    public const string DevicesOfflineCause = "部分设备未连接或采集任务未运行，可能由网络、串口、供电或配置错误导致";
    public const string DevicesOfflineImpact = "离线设备的测点停止刷新，历史数据与报警可能出现缺口";
    public const string DevicesOfflineSuggestion = "检查离线设备的电源、通信链路与采集配置，必要时在设备页面执行重连";

    public const string TagsAbnormalTitle = "测点采集异常：存在异常测点";
    public const string TagsAbnormalCause = "部分测点无数据或质量为坏值、不确定值";
    public const string TagsAbnormalImpact = "依赖这些测点的监视、报警与报表可能不准确";
    public const string TagsAbnormalSuggestion = "在实时监视页核对异常测点，检查设备通信、地址配置与量程";

    public const string TagsStaleTitle = "测点采集异常：存在过期测点";
    public const string TagsStaleCause = "部分测点的最新值已超过新鲜度时限，未按预期刷新";
    public const string TagsStaleImpact = "界面与报警可能基于过期数据判断，存在误判风险";
    public const string TagsStaleSuggestion = "检查对应设备的采集周期与通信状态，确认采集任务正常运行";

    public const string TagsNoDataTitle = "测点采集异常：没有正常测点";
    public const string TagsNoDataCause = "已配置测点均未获得正常数据，采集可能尚未启动或全部设备离线";
    public const string TagsNoDataImpact = "实时监视、报警与历史数据均可能不可用";
    public const string TagsNoDataSuggestion = "确认采集服务已启动、配置已生效，并检查设备通信状态";

    public const string HistoryDegradedTitle = "历史数据写入降级";
    public const string HistoryDegradedCause = "历史写入失败并进入降级保护，样本暂存在内存或磁盘暂存区";
    public const string HistoryDegradedImpact = "历史查询可能延迟，持续积压可能导致样本丢失";
    public const string HistoryDegradedSuggestion = "检查数据库可用性、磁盘空间与历史目录权限，查看运维与高可用页面";

    public const string HistoryBacklogTitle = "历史数据存在积压";
    public const string HistoryBacklogCause = "写入速度低于采集速度，内存或磁盘暂存区仍有待写样本";
    public const string HistoryBacklogImpact = "历史数据入库延迟，积压继续增长可能触发淘汰丢失";
    public const string HistoryBacklogSuggestion = "检查数据库写入性能与磁盘负载，必要时降低采集频率或扩容";

    public const string HistoryLostTitle = "历史数据发生丢失";
    public const string HistoryLostCause = "队列或暂存区溢出，或有样本未能成功写入";
    public const string HistoryLostImpact = "部分历史样本永久缺失，趋势与报表存在缺口";
    public const string HistoryLostSuggestion = "查看历史丢失记录与数据库日志，确认磁盘和数据库容量充足";

    public const string DatabaseDiskLowTitle = "数据库磁盘空间不足";
    public const string DatabaseDiskLowCause = "数据库所在磁盘可用空间低于告警阈值";
    public const string DatabaseDiskLowImpact = "数据库写入、历史归档与配置保存可能失败";
    public const string DatabaseDiskLowSuggestion = "清理磁盘空间或迁移数据目录，确认备份与历史保留策略";

    public const string HistoryDiskLowTitle = "历史存储磁盘空间不足";
    public const string HistoryDiskLowCause = "历史数据所在磁盘可用空间低于告警阈值";
    public const string HistoryDiskLowImpact = "历史写入可能降级或停止，新样本存在丢失风险";
    public const string HistoryDiskLowSuggestion = "清理历史磁盘或调整保留周期，必要时迁移历史目录";

    public const string DatabaseWriteSlowTitle = "数据库写入耗时偏高";
    public const string DatabaseWriteSlowCause = "健康探针写入耗时超过阈值，数据库可能存在磁盘繁忙或锁竞争";
    public const string DatabaseWriteSlowImpact = "配置保存、运行数据与历史写入可能变慢";
    public const string DatabaseWriteSlowSuggestion = "检查磁盘 I/O 与数据库文件状态，查看数据库锁等待指标";

    public const string DatabaseLockWaitTitle = "数据库锁等待偏高";
    public const string DatabaseLockWaitCause = "数据库写锁被其他事务长时间占用，健康探针无法立即获得写锁";
    public const string DatabaseLockWaitImpact = "写入请求排队，可能引发接口超时与数据积压";
    public const string DatabaseLockWaitSuggestion = "检查长事务与后台写入任务，确认没有异常持锁进程";

    public const string AlarmsFloodTitle = "报警泛洪：区域处于洪水抑制状态";
    public const string AlarmsFloodCause = "短时间内报警数量超过洪水阈值，系统进入洪水抑制";
    public const string AlarmsFloodImpact = "低等级报警可能被自动抑制，操作员可能遗漏重要报警";
    public const string AlarmsFloodSuggestion = "在报警页面定位首出报警与主要来源，排查根因并确认抑制范围";

    public const string AlarmsUnackTitle = "存在未确认报警";
    public const string AlarmsUnackCause = "有活动或已恢复的报警尚未被操作员确认";
    public const string AlarmsUnackImpact = "异常未闭环，可能影响安全处置与交接班";
    public const string AlarmsUnackSuggestion = "在报警页面确认或处理未确认报警";

    public const string AlarmsGapTitle = "报警评估存在监控缺口";
    public const string AlarmsGapCause = "报警引擎处理出现缺口或订阅丢弃，部分变化未完成评估";
    public const string AlarmsGapImpact = "缺口时段可能漏报报警，需人工核查相关测点变化";
    public const string AlarmsGapSuggestion = "查看报警引擎诊断与监控缺口记录，确认实时总线与采集状态";

    public const string NotificationsFailedTitle = "报警通知发送失败";
    public const string NotificationsFailedCause = "存在最终发送失败且尚未知悉的通知";
    public const string NotificationsFailedImpact = "相关人员可能未收到报警通知，影响响应时效";
    public const string NotificationsFailedSuggestion = "检查通知渠道配置与网络连通性，在报警通知页面重试或知悉失败记录";

    public const string NotificationsPendingTitle = "报警通知存在积压";
    public const string NotificationsPendingCause = "待发送通知长时间未完成投递，队列可能受阻";
    public const string NotificationsPendingImpact = "报警通知延迟，严重时可能超时失败";
    public const string NotificationsPendingSuggestion = "检查通知渠道可用性与发送速率，查看发件箱待发送记录";

    public const string NotificationsQuarantinedTitle = "报警通知存在待人工核对记录";
    public const string NotificationsQuarantinedCause = "部分通知投递结果未知或可能重复，已被隔离等待人工确认";
    public const string NotificationsQuarantinedImpact = "接收方可能重复收到或未收到通知，需要人工核对";
    public const string NotificationsQuarantinedSuggestion = "在报警通知页面核对这些投递记录，确认后再决定重试或忽略";

    public const string ControlUnknownTitle = "控制命令存在未知结果";
    public const string ControlUnknownCause = "命令已发出但未收到可信回执，执行结果无法确认";
    public const string ControlUnknownImpact = "现场设备状态可能与界面显示不一致，禁止盲目重发";
    public const string ControlUnknownSuggestion = "到现场或通过独立监视确认设备状态，并在控制页面完成人工核对";

    public const string ControlUnfinishedTitle = "控制命令长时间未完成";
    public const string ControlUnfinishedCause = "存在超过时限仍未收到回执的未完成命令";
    public const string ControlUnfinishedImpact = "控制链路可能阻塞，后续命令可能排队或超时";
    public const string ControlUnfinishedSuggestion = "检查设备通信、网关在线状态与命令回执，必要时按未知结果流程处理";

    public const string ControlLeaseOverdueTitle = "点动租约超过有效期未释放";
    public const string ControlLeaseOverdueCause = "点动或瞬时输出租约已过期但尚未完成释放确认";
    public const string ControlLeaseOverdueImpact = "现场输出可能保持按下状态，存在设备安全风险";
    public const string ControlLeaseOverdueSuggestion = "立即确认现场设备状态并按点动释放流程处理，检查控制链路";

    public const string AuditPendingTitle = "审计记录存在未投递积压";
    public const string AuditPendingCause = "审计发件箱长时间未能把记录投递到审计存储";
    public const string AuditPendingImpact = "审计记录延迟落盘，合规性与追溯完整性受影响";
    public const string AuditPendingSuggestion = "查看审计投递日志与审计存储可用性，确认后台投递任务运行";

    public const string AuditFailedTitle = "审计记录连续投递失败";
    public const string AuditFailedCause = "审计发件箱连续多次投递失败，可能由存储故障或权限问题导致";
    public const string AuditFailedImpact = "审计记录持续积压，存在丢失或延迟风险";
    public const string AuditFailedSuggestion = "查看最近错误详情与审计存储状态，修复后确认积压自动补投";

    public const string AuditDeadLettersTitle = "审计记录存在损坏或隔离记录";
    public const string AuditDeadLettersCause = "部分审计发件箱记录多次重试仍失败，已被隔离为损坏记录";
    public const string AuditDeadLettersImpact = "这些操作审计记录未能落入审计存储，需要人工核查";
    public const string AuditDeadLettersSuggestion = "在系统管理的审计修复页面查看损坏记录并执行补投或导出";

    public const string GatewayOfflineTitle = "采集网关离线";
    public const string GatewayOfflineCause = "已启用的采集网关未连接或会话租约已过期";
    public const string GatewayOfflineImpact = "该网关下设备的测点停止刷新，控制命令无法下发";
    public const string GatewayOfflineSuggestion = "检查网关服务、网络链路与网关密钥配置，确认网关主机运行正常";

    public const string GatewayConfigTitle = "采集网关配置未确认";
    public const string GatewayConfigCause = "网关实际运行的配置版本与中心下发版本不一致或尚未确认";
    public const string GatewayConfigImpact = "采集口径与中心配置可能不一致，控制下发可能被阻止";
    public const string GatewayConfigSuggestion = "检查网关连接状态并在采集网关页面重新下发或确认配置";

    public const string GatewayBacklogTitle = "采集网关存在缓存积压";
    public const string GatewayBacklogCause = "网关待上传批次或字节数过多，或存储空间告警";
    public const string GatewayBacklogImpact = "数据上传延迟，存储写满后网关可能暂停采集";
    public const string GatewayBacklogSuggestion = "检查网关与中心网络链路及网关存储空间，确认上传队列能够消化";

    public const string GatewayDeadLettersTitle = "采集网关存在死信批次";
    public const string GatewayDeadLettersCause = "网关上传的数据批次多次处理失败，已进入死信队列";
    public const string GatewayDeadLettersImpact = "对应批次数据未写入历史，存在数据缺口";
    public const string GatewayDeadLettersSuggestion = "在采集网关页面查看死信详情，修复原因后重放死信批次";
}