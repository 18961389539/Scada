using Scada.Core.Enums;
using Scada.Core.Security;

namespace Scada.Core.Options;

public sealed class ScadaSettings
{
    public string SiteName { get; set; } = "SCADA";
    // Demo UI conveniences require an explicit opt-in, independently of data seeding.
    public bool DemoMode { get; set; }
    // 已发布画面目录是否只显示账号可见区域的画面。默认关闭，保持跨区域画面目录的既有行为。
    public bool FilterPublishedScreensByArea { get; set; }
    // 首装管理员与管理员代建/重置的口令，必须由本人在首次登录后改掉。
    // 批量交付、演示与自动化环境可以显式关闭（关闭后出厂口令会一直有效）。
    public bool RequirePasswordChangeOnFirstLogin { get; set; } = true;
    // 交互式双击启动后自动打开默认浏览器；未显式配置时仅生产环境生效，开发与自动化不弹窗。
    public bool? OpenBrowserOnStart { get; set; }
    public string ConfigDbPath { get; set; } = "data/scada.db";
    // 外部驱动插件目录。为空时（默认）不加载任何外部程序集。
    // 配置目录后仍须把 DLL 的 SHA-256 写入 DriverPluginAllowSha256；插件自带的托管/非托管依赖
    // 也要逐一并入允许列表，未列入的程序集一律拒绝（只校验主文件等于给替换依赖留后门）。
    // 覆盖已有内置协议还须写入 DriverPluginOverrideProtocols；IEC 61850 无内置实现，只需通过允许列表。
    public string? DriverPluginRoot { get; set; }
    public string[] DriverPluginAllowSha256 { get; set; } = [];
    public string[] DriverPluginOverrideProtocols { get; set; } = [];
    // 驱动插件签名信任根（RSA PEM 公钥）。配置后要求每个加载的 DLL 旁有 <Dll>.sig（RSA-SHA256 PKCS#1 v1.5
    // 对 DLL 原始字节签名，Base64 文本）；DriverPluginRequireSignature=true 且未配置公钥时一律拒绝加载。
    public string[] DriverPluginTrustedPublicKeys { get; set; } = [];
    public bool DriverPluginRequireSignature { get; set; }
    // 插件运行资源配额与自动隔离：单插件并发/每秒调用上限、连续异常后隔离阈值与冷却时间。
    // 0 表示不限制对应项；失败阈值与并发至少按 1 处理，避免配置误填放大故障。
    public int DriverPluginMaxConcurrentOperations { get; set; } = 32;
    public int DriverPluginMaxOperationsPerSecond { get; set; } = 200;
    public int DriverPluginFailureThreshold { get; set; } = 3;
    public int DriverPluginQuarantineMs { get; set; } = 60_000;
    // 安装包预检上限：文件总数与总字节数，超限在复制/加载前拒绝。
    public int DriverPluginMaxPackageFiles { get; set; } = 512;
    public long DriverPluginMaxPackageBytes { get; set; } = 256L * 1024 * 1024;
    // HMI 组件包根目录。空字符串表示配置库同目录下的 hmi-components。
    // 组件以签名 manifest.json 安装，按版本保存以支持升级、固定版本渲染与回滚。
    public string HmiComponentRoot { get; set; } = "";
    public bool HmiComponentRequireSignature { get; set; } = true;
    public string[] HmiComponentTrustedPublicKeys { get; set; } = [];
    // 空字符串表示与配置库同目录的 runtime.db。报警、命令账本、网关收件箱和 OEE 采样写在这里。
    public string RuntimeDbPath { get; set; } = "";
    public string HistoryRoot { get; set; } = "data/history";
    public string BackupRoot { get; set; } = "data/backups";
    public string DiagnosticsRoot { get; set; } = "data/diagnostics";
    // 已生成报表归档目录（只追加，文件带 SHA256 校验）。
    public string ReportsRoot { get; set; } = "data/reports";
    // PDF 中文字体文件（.ttf/.otf/.ttc）；为空时依次尝试常见系统字体。
    public string? ReportFontPath { get; set; }
    // 归档报表（班报/日报/月报）固定表头的语言；归档文件生成后不可修改，因此按系统配置而非查看人语言。
    public string ReportLocale { get; set; } = "zh-CN";
    // 归档文件保留天数；0 表示永久保留（默认）。到期只删文件，记录保留，并写审计。
    public int ReportArchiveRetentionDays { get; set; }
    // 服务停机后启动时，每个定时模板最多自动回补的已结束周期数（含最近一个）；1 表示不回补更早周期。
    public int ReportBackfillMaxPeriods { get; set; } = 3;
    // 关闭后台定时（测试或只读副本用）；手动生成不受影响。
    public bool ReportSchedulerEnabled { get; set; } = true;
    // 报表归档数字签名（PKCS#7/CMS 分离签名）。证书为 PFX；为空时使用 keys/report-signing.pfx，不存在则自动生成自签名证书（仅用于防篡改，
    // 对外具有法律效力的签名请配置 CA 颁发的证书）。
    public bool ReportSigningEnabled { get; set; } = true;
    public string? ReportSigningCertPath { get; set; }
    [Sensitive]
    public string? ReportSigningCertPassword { get; set; }
    public string? OpcPkiRoot { get; set; }
    // 原始月库保留月数。按 UTC 月删除截止月之前的完整月库；运行时小于 1 时按 1 处理。
    public int HistoryRetentionMonths { get; set; } = 6;
    // 历史分层与容量治理：已结束的原始月库在超过 HistoryArchiveAfterDays 天后打成压缩归档包并移出在线库；
    // 归档库默认关闭（保持既有行为），启用后在线库只保留最近可查数据，更早数据按需从归档包只读解压查询。
    public bool HistoryArchiveEnabled { get; set; }
    // 空字符串 = {HistoryRoot}/_archive。可指向更便宜的存储卷。
    public string HistoryArchiveRoot { get; set; } = "";
    // 归档包粒度：Month = 整月一个包；Day = 按月拆成逐日独立包（按 UTC 日切分）。
    public HistoryArchiveGranularity HistoryArchiveGranularity { get; set; } = HistoryArchiveGranularity.Month;
    // 已结束月库超过该天数后才允许自动归档/移出在线库（当月与最近 N 天永不移动）。
    public int HistoryArchiveAfterDays { get; set; } = 30;
    // 归档包保留月数；0 = 永久保留（默认）。到期只清理归档包，不影响在线库。
    public int HistoryArchiveRetentionMonths { get; set; }
    // 归档库占用达到此 GB 时告警；0 关闭。
    public double HistoryArchiveSizeWarnGb { get; set; }
    // 清理前快照备份：删除任何历史数据前先把受影响库文件打包到归档根目录 cleanup-backups 下。
    public bool HistoryCleanupBackupEnabled { get; set; } = true;
    // 清理前快照保留份数（至少保留最近 N 份）。
    public int HistoryCleanupBackupKeep { get; set; } = 3;
    // 保留清理预演有效期（分钟）：超过后必须重新预演才能执行清理。
    public int HistoryCleanupPreviewValidMinutes { get; set; } = 15;
    // 历史写入的 SQLite synchronous 级别。默认 NORMAL：进程崩溃最多丢最后一个未提交事务，
    // 主机掉电还可能回滚已提交但未 fsync 的事务；需要更强保证时改 Full。
    // 配置库/运行库固定 FULL（见 SqlitePragmaInterceptor），不受此设置影响。
    public HistorySyncMode HistorySynchronous { get; set; } = HistorySyncMode.Normal;
    public int Agg5MinRetentionDays { get; set; } = 365;
    public int AggHourRetentionDays { get; set; }
    public double HistorySizeWarnGb { get; set; }
    // 按近 7 天实测增长预测的剩余可运行天数：低于预警天数产生告警，低于严重告警天数产生严重报警。
    public double HistoryCapacityWarnDays { get; set; } = 30;
    public double HistoryCapacityCriticalDays { get; set; } = 7;
    // 容量历史采样周期与保留天数（采样文件位于配置库同目录，不占用历史目录空间）。
    public int CapacitySampleIntervalSeconds { get; set; } = 300;
    public int CapacityHistoryRetentionDays { get; set; } = 45;
    public int BackupRetentionDays { get; set; } = 30;
    public int ArchiveFlushIntervalMs { get; set; } = 1000;
    public int ArchiveBatchSize { get; set; } = 2000;
    // 历史写入内存缓冲上限：记录数与估算字节数同时生效。数据库与暂存同时不可写时，
    // 缓冲达到上限会按点位重要性执行溢出策略（关键点优先保留）并记录明确丢失窗口。
    public int HistoryMemoryMaxRecords { get; set; } = 100_000;
    public long HistoryMemoryMaxBytes { get; set; } = 32L * 1024 * 1024;
    // 写入失败后的重试退避：首次延迟 Base，按 2 的幂递增至 Max，成功后立即复位。
    public int ArchiveRetryBaseMs { get; set; } = 1000;
    public int ArchiveRetryMaxMs { get; set; } = 30_000;
    // 单次暂存补传/排空的时间预算（毫秒）：到点后停在已完成的批次处，剩余留待下一周期，避免饿死采集与写入循环。
    public int ArchiveDrainBudgetMs { get; set; } = 1000;
    public int HistoryQueryMaxConcurrent { get; set; } = 4;
    public int HistoryQueryTimeoutSeconds { get; set; } = 30;
    public int HistoryQueryMaxReadPoints { get; set; } = 2_000_000;
    public int HistoryAnalysisMaxPoints { get; set; } = 200_000;
    // 运维告警阈值：低于/高于这些值时 /health 转为 degraded 并写日志。
    public double DiskFreeWarnGb { get; set; } = 5;
    public long HistorySpoolWarnBytes { get; set; } = 64L * 1024 * 1024;
    // 历史暂存总容量与单段大小；满盘默认拒收，DropOldestOnFull=true 时删最旧完整段再写。
    public long HistorySpoolMaxBytes { get; set; } = 256L * 1024 * 1024;
    public long HistorySpoolSegmentBytes { get; set; } = 16L * 1024 * 1024;
    // 流式补传时单批（单行）最大字节数：超长行不整行载入内存，转入隔离目录并保留有界预览。
    public int HistorySpoolMaxBatchBytes { get; set; } = 8 * 1024 * 1024;
    public bool HistorySpoolDropOldestOnFull { get; set; }
    // 暂存拒收门槛（MB）：可用空间低于此值才拒绝落盘；DiskFreeWarnGb 只负责告警。0 表示不检查。
    public long HistorySpoolMinFreeMb { get; set; } = 512;
    public int BusBacklogWarn { get; set; } = 10_000;
    // 历史队列满之后，历史侧再等多久（毫秒）才拒收。0 = 发布方立即拒收并计入 HistoryRejected。
    // 配成正数时等待发生在历史侧的单独线程上，采集与计算线程仍然立即返回；
    // 时限内能补进历史队列的点会保留，时限到了或补进队列也满了才记 HistoryRejected。
    public int RealtimeBusHistoryWaitMs { get; set; }
    // 实时总线主要队列容量。默认值与历史固定值一致；小型单机设备可整体调小，大型产线可调大。
    // 普通订阅队列（界面严格/合并订阅与报警订阅各自一条）默认 20,000。
    public int RealtimeBusSubscriberCapacity { get; set; } = 20_000;
    public int RealtimeBusHistoryCapacity { get; set; } = 100_000;
    public int RealtimeBusHistoryGapCapacity { get; set; } = 4_096;
    // 报警关键边沿日志环形容量：越大可回放的拒收区间越长。
    public int RealtimeBusEdgeJournalCapacity { get; set; } = 65_536;
    // 历史队列满且 RealtimeBusHistoryWaitMs>0 时的延迟写入队列容量。
    public int RealtimeBusHistoryDeferralCapacity { get; set; } = 4_096;
    // 统一运行健康中心：页面默认刷新间隔（秒）与单模块采集超时（毫秒）；任一模块超时不影响其他模块展示。
    public int SystemHealthRefreshSeconds { get; set; } = 5;
    public int SystemHealthModuleTimeoutMs { get; set; } = 2000;
    // 定时全量备份间隔（小时）；0 表示关闭，默认每周一次。
    public int FullBackupIntervalHours { get; set; } = 168;
    // 完整备份保留：至少保留最近 N 份；超过 BackupRetentionDays 天且不在最近 N 份内的删除。异地目标按各自的 KeepLatest 保留。
    public int BackupKeepLatest { get; set; } = 7;
    // 每次定时/手动“备份并演练”后，把备份还原到临时目录并做完整性与数量核对。
    public bool BackupDrillEnabled { get; set; } = true;
    // 独立定期演练：每周备份完整性校验与每月隔离环境恢复（天，0=关闭）。与全量备份周期相互独立，不依赖新备份产生。
    public int BackupVerifyIntervalDays { get; set; } = 7;
    public int BackupIsolatedRestoreIntervalDays { get; set; } = 30;
    // 离线归档根目录（独立磁盘/NAS/离线介质）：完整备份演练/校验通过后另存一份加密包与 SHA-256 索引，周校验同时复核最新离线副本。
    public string BackupOfflineRoot { get; set; } = "";
    // 备份恢复演练 RPO/RTO 统计目标（分钟，仅用于状态判定与报告展示，不阻断备份创建）；0=不设目标。
    public int BackupRpoTargetMinutes { get; set; } = 10080;
    public int BackupRtoTargetMinutes { get; set; } = 120;
    // 定期校验/隔离恢复或备份流水线失败时自动生成问题单（backup-issue-tickets.json）并进入健康告警。
    public bool BackupIssueTicketEnabled { get; set; } = true;
    // 备份包加密口令。配置后新备份写成 full_*.zip.enc（PBKDF2-SHA256 + AES-256-CBC + HMAC-SHA256），
    // 校验、演练与还原都要同一口令；留空则沿用明文 ZIP。包里含 Data Protection 密钥（可解出设备口令与
    // 通知密钥）和全部用户口令哈希，凡需要把包拷贝出站点（发给厂商排查、进共享盘、随工单流转）都应设置。
    // 旧明文包在设置口令后仍可校验与还原，不会被拒。
    [Sensitive]
    public string? BackupPassword { get; set; }
    /// <summary>口令轮换后仅用于打开旧加密包，不作新备份。</summary>
    [Sensitive]
    public string? BackupPasswordPrevious { get; set; }
    public List<BackupTargetOptions> BackupTargets { get; set; } = [];
    // 一次性 VACUUM 的命令超时（秒）。维护任务在历史查询空闲时对尚未 incremental 的老库执行；超时或锁冲突则跳过。
    public int SpaceReclaimVacuumTimeoutSeconds { get; set; } = 60;
    // Prometheus 抓取令牌（Authorization: Bearer）。未配置时 /metrics 只接受有系统权限的登录令牌。
    [Sensitive]
    public string? MetricsToken { get; set; }
    // 健康检查的匿名访问。/health/live 恒匿名且只回 {"status":"ok"}；/health 与 /api/health 默认要求登录。
    // 完整快照含设备清单、测点数量、磁盘路径与 HA 节点，不该给未登录者看；但它同时被前端主布局、
    // 总览、实时监控、系统页读取，所以门槛只抬到"已登录"，不额外要求系统管理权限。
    // 需要接外部监控（Zabbix/Prometheus blackbox）匿名读取时显式开启。
    public bool HealthAnonymous { get; set; }
    // 更严格的现场：完整快照只给"全区域系统管理"权限。开启后普通操作员的健康卡片会拿不到数据，
    // 仅适合用外部监控 + /health/live 取代前端健康展示的部署方式。
    public bool HealthRequireSystem { get; set; }
    // 安全响应头（CSP / nosniff / Referrer-Policy / X-Frame-Options）。默认开启；
    // 前置反向代理已统一注入时可关闭，避免重复下发。
    public bool SecurityHeaders { get; set; } = true;
    // 全局限流：单个登录用户每分钟的 API 请求上限（令牌桶）。0 关闭。
    // 与 MCP、对外 REST 各自的限额相互独立，不共享配额。
    public int ApiRateLimitPerMinute { get; set; } = 1200;
    // 未登录请求按来源 IP 的每分钟上限，主要挡住登录爆破与路径扫描。0 关闭。
    public int AnonymousRateLimitPerMinute { get; set; } = 120;
    // 请求超时（秒）：读请求与写请求分开，0 表示不启用（沿用 Kestrel 无限等待）。
    // 超时返回 504 并计入日志，防止慢客户端长期占用连接。
    public int ReadRequestTimeoutSeconds { get; set; } = 30;
    public int WriteRequestTimeoutSeconds { get; set; } = 120;
    // 单个请求体上限（MB）。Kestrel 默认 30MB，而工程包导入、屏幕背景图与报警规则 Excel 都可能超过；
    // 上限过高会让一次误上传占满内存，200MB 是"够用且不至于失控"的折中。
    public int MaxUploadMb { get; set; } = 200;
    // 日志：目录（默认程序目录下 logs）、保留文件数、单文件上限（MB，超过即滚动）。
    public string? LogRoot { get; set; }
    public int LogRetainedFiles { get; set; } = 30;
    public int LogFileSizeLimitMb { get; set; } = 50;
    // 看门狗：关键循环停滞超过该秒数即记录并退出进程，由服务管理器（SCM/systemd）重启。0 关闭。
    public int WatchdogStallSeconds { get; set; } = 180;
    // 看门狗巡检节拍（毫秒）。默认 15 秒；调小只让"发现停滞"更及时，不改变停滞判定阈值。
    public int WatchdogCheckIntervalMs { get; set; } = 15_000;
    // 系统时钟偏差检测（SNTP）：只检测并写入 /health 告警，不修改系统时间，对时交给 W32Time / chrony。
    // 无外网或 UDP 123 被策略拦截时静默跳过，不会产生健康告警；内网 NTP 请把 Server 换成实际地址。
    public bool ClockCheckEnabled { get; set; } = true;
    public string ClockCheckServer { get; set; } = "time.windows.com";
    public int ClockCheckIntervalMinutes { get; set; } = 360;
    public int ClockSkewWarnMs { get; set; } = 5_000;
    // 报警外发：留空则只走站内推送。同测点同等级在冷却期内只发一次，恢复事件不受冷却限制。
    public string? AlarmWebhookUrl { get; set; }
    public AlarmLevel AlarmWebhookMinLevel { get; set; } = AlarmLevel.Warning;
    public int AlarmWebhookCooldownSec { get; set; } = 60;
    public int AlarmWebhookTimeoutMs { get; set; } = 5000;
    public int AlarmWebhookQueueSize { get; set; } = 500;
    // 报警管理（ISA-18.2）：暂挂上限、抖动判定、洪水阈值（每 10 分钟）、长期驻留、升级扫描周期、班次时区。
    public int AlarmShelveMaxMinutes { get; set; } = 480;
    public int AlarmChatterCount { get; set; } = 3;
    public int AlarmChatterWindowSec { get; set; } = 60;
    public int AlarmFloodThreshold { get; set; } = 10;
    // 洪水治理：进入洪水后自动抑制不高于该等级的报警（Critical 始终发声），洪水退出后自动释放；
    // 首出标记含触发进入洪水的那条与窗口内最早一条（同一片段可能两条），便于定位根因。
    public bool AlarmFloodAutoSuppress { get; set; } = true;
    public AlarmLevel AlarmFloodSuppressMaxLevel { get; set; } = AlarmLevel.Warning;
    public bool AlarmFloodFirstOut { get; set; } = true;
    public int AlarmStandingHours { get; set; } = 24;
    public int AlarmEscalationScanSec { get; set; } = 15;
    // 已结束报警记录的保留天数：由每日维护任务清理；0 表示永久保留。统计预聚合不受影响。
    public int AlarmEventRetentionDays { get; set; } = 365;
    // 操作/审计日志保留天数。到期删除不可恢复；0 表示不自动清理。
    public int OperationLogRetentionDays { get; set; } = 365;
    // 报警统计分析：预聚合（小时/日）后台任务周期、首次回补天数、每轮重算最近小时数（吸收迟到的确认/恢复）、保留期；
    // 原始明细分析（抖动/洪水/关联等）最长覆盖天数，超过时只对区间最后这么多天做明细分析，计数类指标用预聚合。
    public bool AlarmRollupEnabled { get; set; } = true;
    public int AlarmRollupIntervalSec { get; set; } = 300;
    public int AlarmRollupBackfillDays { get; set; } = 400;
    public int AlarmRollupRecomputeHours { get; set; } = 48;
    public int AlarmRollupHourlyRetentionDays { get; set; } = 90;
    public int AlarmRollupDailyRetentionDays { get; set; } = 1095;
    public int AlarmAnalyticsRawMaxDays { get; set; } = 31;
    public int AlarmAnalyticsMaxRows { get; set; } = 500_000;

    // OEE / 生产统计：采集周期、预聚合回补与保留、明细分析最长天数。
    public bool OeeEnabled { get; set; } = true;
    public int OeeSampleIntervalSec { get; set; } = 15;
    public bool OeeRollupEnabled { get; set; } = true;
    public int OeeRollupIntervalSec { get; set; } = 300;
    public int OeeRollupBackfillDays { get; set; } = 400;
    public int OeeRollupRecomputeHours { get; set; } = 48;
    public int OeeRollupMinuteRetentionDays { get; set; } = 14;
    public int OeeRollupHourlyRetentionDays { get; set; } = 90;
    public int OeeRollupDailyRetentionDays { get; set; } = 1095;
    public int OeeAnalyticsRawMaxDays { get; set; } = 31;
    // 报警转停机候选：匹配的报警等级下限；0=提示起全部。
    public int OeeAlarmDowntimeMinLevel { get; set; } = 1;
    // 工厂日历（班次时区）的启动回退值。页面与 API 读写配置库中的厂级组态；本键只用于首次种子和测试。
    // 站点文件不要再写入此项。未配置时按服务器本地时区切日，历史小时桶仍按 UTC 整点（既有整点/半点回补规则见 HistoryDbFactory）。
    public string? ShiftTimeZone { get; set; }
    // 计算任务：运行状态落盘周期（断电最多丢失该时长的累计量）与脚本执行上限。
    public int CalcStatePersistSec { get; set; } = 10;
    // 发件箱中已发送/最终失败记录的保留天数。
    public int NotificationOutboxRetentionDays { get; set; } = 30;
    public int CalcScriptTimeoutMs { get; set; } = 50;
    public long CalcScriptMaxSteps { get; set; } = 100_000;
    // 通知发件箱：最多尝试次数、首次重试间隔（之后指数退避）与上限。
    // 默认 20 次、退避封顶 1800s，可覆盖约 7 小时的邮件/第三方通道离线窗口后再恢复投递。
    public int NotificationMaxAttempts { get; set; } = 20;
    public int NotificationRetryBaseSec { get; set; } = 30;
    public int NotificationRetryMaxSec { get; set; } = 1800;
    public int PushIntervalMs { get; set; } = 500;
    // 常值点周期校准（轻量心跳）间隔毫秒：采集在数值/质量不变时不推总线，缓存时间戳仍随采样推进；
    // 推送侧按此周期把时间戳已推进的常值点补发给界面，刷新新鲜度。0 关闭。
    public int RealtimeHeartbeatMs { get; set; } = 5000;
    // 实时订阅单次请求规模上限：客户端按批发送 Subscribe/Unsubscribe 与 Snapshot，超限时服务端返回明确错误。
    public int RealtimeMaxSubscribeBatchSize { get; set; } = 500;
    public int RealtimeMaxSnapshotBatchSize { get; set; } = 500;
    // 实时连接连续性：单客户端订阅总量上限（超出部分不生效并在结果中拒绝）。
    public int RealtimeMaxSubscriptionsPerClient { get; set; } = 5000;
    // 每客户端请求令牌桶：每秒补充令牌数；Subscribe/Unsubscribe/Snapshot/Resume 共享，心跳与确认不占用。
    public int RealtimeClientRateLimitPerSecond { get; set; } = 50;
    // 每客户端请求令牌桶突发容量，覆盖重连时的大批量快照/订阅请求。
    public int RealtimeClientRateLimitBurst { get; set; } = 200;
    // 每逻辑会话事件补发环形缓冲条数上限（超出淘汰最旧事件并标记补发截断）。
    public int RealtimeEventBufferCapacity { get; set; } = 4096;
    // 断线后保留停放订阅与补发缓冲的恢复窗口毫秒数，超时由巡检回收。
    public int RealtimeResumeWindowMs { get; set; } = 120_000;
    // 长时间未使用订阅回收：连接超过该时长没有任何订阅/快照/确认/心跳请求时，服务端清空其订阅并推进订阅版本。
    public int RealtimeSubscriptionIdleTimeoutMs { get; set; } = 300_000;
    // 慢客户端背压：单次发送超时后取消并断开慢连接、清空待发队列，避免消息无限堆积。
    public int RealtimeSlowClientSendTimeoutMs { get; set; } = 10_000;
    // 每连接出站队列按测点合并待发值的兜底上限（实际容量取与单客户端订阅上限的较大值）。
    public int RealtimeOutboundMaxPendingValues { get; set; } = 4096;
    // 每连接单次出站 values 消息最多携带的测点条数。
    public int RealtimeOutboundBatchSize { get; set; } = 256;
    // 实时订阅巡检周期（空闲回收、运行中无权限清理、过期断线会话回收）。
    public int RealtimeSubscriptionSweepIntervalMs { get; set; } = 5_000;
    public int CommandTimeoutMs { get; set; } = 5000;
    // 测点 Excel 导入的每张工作表最大数据行数，防止超大文件长时间占用内存与配置库写锁。
    public int TagImportMaxRows { get; set; } = 50000;
    // 停止一台设备时等待在途采集 I/O 退出的时长。超时后任务进入"已放弃"名单，
    // 仍不退出则由 CollectorStuckIoGraceSeconds 强制关链路兜底。
    public int CollectorWorkerStopGraceMs { get; set; } = 5000;
    // 旧采集 I/O 被判定卡死的时长：超过后强制关闭驱动与共享链路、放弃该任务并允许重启采集。
    // 0 表示永不放弃（保持旧行为，只提示不重启）。
    public int CollectorStuckIoGraceSeconds { get; set; } = 60;
    // 共享总线释放的最长等待：驱动卡在读操作里会一直占着总线，超时后强制拆链，避免停机被拖死。
    public int CollectorBusDisposeGraceMs { get; set; } = 5000;
    // 采集线程池最小线程数下限（0 不调整）。阻塞式驱动事务按线程计价，
    // 设备数量大时抬高该值可避免线程注入延迟造成的采集抖动。
    public int CollectorMinWorkerThreads { get; set; }
    // 连续失败重连退避：首次延迟 BaseMs，按 2 倍递增并封顶 MaxMs；连接稳定在线达到 StableMs 后才清零退避，
    // 防止闪断设备在一次偶然成功后回到最小间隔反复重连。离线期间写命令/探针不会绕过退避期限。
    public int CollectorReconnectBaseMs { get; set; } = 1000;
    public int CollectorReconnectMaxMs { get; set; } = 30_000;
    public int CollectorReconnectStableMs { get; set; } = 5000;
    // 慢设备自适应隔离：实测通信耗时连续超过目标周期的 SlowCommRatio 后逐级拉长该设备采集周期，
    // 低等级（L3～L5）档位用满 MaxSlowdownFactor，高等级（L1/L2）最多降速 2 倍；
    // 连续 RecoverySamples 次快速成功后逐级恢复。关闭后保持固定周期（故障隔离仅依赖退避）。
    public bool CollectorAdaptiveSchedulingEnabled { get; set; } = true;
    public double CollectorSlowCommRatio { get; set; } = 0.8;
    public int CollectorMaxSlowdownFactor { get; set; } = 4;
    public int CollectorSlowRecoverySamples { get; set; } = 3;
    // 采集负载预测：无实测耗时时的单块事务/整轮固定开销估算（毫秒），以及利用率预警与饱和阈值（百分比）。
    public double CollectorLoadBlockEstimateMs { get; set; } = 5;
    public double CollectorLoadPollOverheadMs { get; set; } = 2;
    public double CollectorLoadWarnPercent { get; set; } = 75;
    public double CollectorLoadSaturatedPercent { get; set; } = 100;
    // 未配置控制策略的测点是否也要求操作确认。默认要求；“确认”由服务端一次性凭据证明，不再信任客户端布尔。
    public bool ControlRequireConfirmByDefault { get; set; } = true;
    // 独立反馈等待的轮询间隔（毫秒）。每个控制服务实例按本配置运行，不再使用进程级静态可变属性。
    public int ControlFeedbackPollMs { get; set; } = 100;
    public int ConfigRefreshSeconds { get; set; } = 10;
    // 采集侧出站目标策略：默认只允许环回与内网地址，避免把公网 IP 误配成设备后对外发起连接。
    // 白名单支持精确 IP、CIDR（如 10.20.0.0/16）与 *.域 后缀；配置白名单后主机名也必须命中。
    public List<string> CollectorTargetAllowlist { get; set; } = [];
    public bool AllowPublicCollectorTargets { get; set; }
    // 通知出站白名单：公网 IP 必须命中此名单或内置云邮件/短信网关。域名默认放行。
    public List<string> NotificationTargetAllowlist { get; set; } = [];
    // 本机进程内采集。默认开启，保持一体化部署。
    // 设为 false 后 Server 不再连接现场设备；启用且未分配网关的设备会在保存、浏览与控制时被拒绝，
    // 采集改走已登记的 Gateway.Host（可与中心同机回环）。这不是驱动插件进程隔离。
    // 更改后需重启中心。回环 HTTP 还须同时打开 Gateway:AllowLoopbackHttp 与网关的 AllowLoopbackHttp。
    public bool LocalCollectionEnabled { get; set; } = true;
    public bool SeedDemoData { get; set; }
    public bool AggregationEnabled { get; set; } = true;
    // 桌面客户端集中运维：在线心跳阈值与版本门禁。
    public DesktopClientOptions DesktopClient { get; set; } = new();

    // 反向代理：默认关闭，只信任显式列出的代理地址。
    public ReverseProxyOptions ReverseProxy { get; set; } = new();
}

public sealed class BackupTargetOptions
{
    public string Name { get; set; } = "";
    // Directory 或 S3（任何 S3 兼容存储：AWS、MinIO、Ceph 等）。
    public string Type { get; set; } = "Directory";
    public string? Path { get; set; }
    public string? Endpoint { get; set; }
    public string? Bucket { get; set; }
    public string? Prefix { get; set; }
    public string Region { get; set; } = "us-east-1";
    public string? AccessKey { get; set; }
    [Sensitive]
    public string? SecretKey { get; set; }
    public int KeepLatest { get; set; } = 14;
}
