namespace Scada.Server.Services;

public sealed record DeliveryChecklistDefinition(
    string Key,
    int Sequence,
    string Category,
    string Title,
    string Method,
    string Expected,
    string Nature,
    string Binding,
    bool Required,
    string EvidenceHint,
    string? CommandHint = null);

/// <summary>
/// 16 项现场交付检查标准目录。Nature：automatic 由系统采集，field-test 必须现场实做留证，
/// archive 核对交付证据。定义版本进入运行计划摘要；任何文案或绑定调整都应递增版本。
/// </summary>
public static class DeliveryChecklistCatalog
{
    public const string Version = "delivery-checklist-2026.12-v1";
    public const string NatureAutomatic = "automatic";
    public const string NatureFieldTest = "field-test";
    public const string NatureArchive = "archive";

    public static readonly IReadOnlyList<DeliveryChecklistDefinition> Items =
    [
        new("DC-01", 1, "交付基线", "数据库备份", "执行完整备份，并用 BackupTool 校验备份摘要与恢复演练结果。", "备份完整可读，校验通过，恢复抽查数据一致。", NatureFieldTest, "backup-verify", true, "备份校验或恢复演练报告 JSON", "dotnet Scada.BackupTool.dll verify --backup <完整备份.zip>"),
        new("DC-02", 2, "交付基线", "配置版本", "创建检查单时绑定当前配置版本、内容摘要，并核对软件版本一致。", "配置版本已建立，版本和内容摘要固定且与软件版本匹配。", NatureAutomatic, "config", true, "系统自动生成配置版本摘要"),
        new("DC-03", 3, "交付基线", "网关版本", "读取全部启用网关上报的 AgentVersion 与配置修订。", "启用网关均上报版本；未部署网关时须有明确不适用说明。", NatureAutomatic, "gateway", true, "系统自动生成网关版本清单"),
        new("DC-04", 4, "交付基线", "驱动版本", "核对项目中已启用设备所用协议驱动的安装状态与版本。", "所有使用中的驱动均已安装，内置或插件版本可追溯。", NatureAutomatic, "driver", true, "系统自动生成驱动清单"),
        new("DC-05", 5, "交付基线", "证书状态", "读取报表签名证书和对外 TLS 证书的主体、指纹与有效期。", "已配置证书均在有效期内；未配置时须说明不适用。", NatureAutomatic, "certificate", true, "系统自动生成证书状态清单"),
        new("DC-06", 6, "交付基线", "许可证状态", "读取当前授权状态、到期时间和被阻断情况。", "授权有效或处于试用期，未被过期、无效或篡改状态阻断。", NatureAutomatic, "license", true, "系统自动生成授权状态快照"),
        new("DC-07", 7, "运行验证", "设备连接", "关联当前版本的自动验收报告，核对启用设备在线率与通信异常。", "启用设备均在线，无持续通信失败。", NatureAutomatic, "acceptance:device-online-rate", true, "关联自动验收报告或补充现场记录"),
        new("DC-08", 8, "运行验证", "测点质量", "核对自动验收中的测点质量、有效期和坏值情况，并现场抽查。", "测点质量良好、采样未过期，无未说明的坏值。", NatureAutomatic, "acceptance:tag-quality,tag-validity", true, "关联自动验收报告或补充测点抽查记录"),
        new("DC-09", 9, "运行验证", "报警测试", "现场触发一次真实或经批准的模拟报警，核对触发、延时、确认、恢复与通知。", "报警按规则触发并可确认、恢复，记录与预期一致。", NatureFieldTest, "alarm-test", true, "报警测试记录、截图或导出文件"),
        new("DC-10", 10, "运行验证", "控制测试", "按授权流程执行控制写入并回读，核对权限、联锁、反馈和审计。", "写入与回读一致，授权、现场确认和审计记录完整。", NatureFieldTest, "control-test", true, "写入测试记录、回读结果和审计截图"),
        new("DC-11", 11, "运行验证", "历史写入", "检查历史写入健康、暂存积压，并查询最近样本验证可读。", "历史写入正常，无未说明的缺口，最近样本可查询。", NatureAutomatic, "acceptance:history-storage", true, "关联自动验收报告或补充历史查询结果"),
        new("DC-12", 12, "运行验证", "报表导出", "实际导出一次交付报表并核对文件名、内容、摘要与打开结果。", "报表可生成并打开，导出内容完整且摘要可核对。", NatureFieldTest, "report-export", true, "实际导出的报表文件或摘要", "Invoke-ProjectAcceptance.ps1 -ReportId <报告编号> -DeliveryExport xlsx -DeliveryDoc all -OutputDir .\\delivery"),
        new("DC-13", 13, "韧性演练", "主备切换", "执行主备接管演练并记录接管时间、写入隔离、旧主回归与数据一致性。", "备机成功接管、无双写，恢复后数据与证据一致。", NatureFieldTest, "ha-failover", true, "接管日志、演练报告或截图；未启用主备时记录不适用原因"),
        new("DC-14", 14, "韧性演练", "断网恢复", "断开采集网络或网关链路，观察离线与缓存，再恢复网络核对续传。", "断网状态可感知，恢复后自动重连，缓存数据无丢失或重复。", NatureFieldTest, "network-recovery", true, "断网恢复演练日志或验收报告"),
        new("DC-15", 15, "韧性演练", "断电恢复", "执行受控断电重启，核对服务、历史、配置、锁存状态及未完成命令。", "重启后系统恢复，历史与配置一致，无重复执行命令。", NatureFieldTest, "power-recovery", true, "断电恢复演练报告、启动日志和见证记录"),
        new("DC-16", 16, "证据归档", "FAT/SAT 证据", "核对 FAT 或 SAT 报告、问题闭环、双签认、扫描件和归档离线校验结果。", "阶段证据齐套、摘要一致、双签认完整且归档校验通过。", NatureArchive, "delivery-archive", true, "最终签认归档 ZIP 及离线校验报告；签认前核对证据索引草稿", "node tools/drills/delivery-archive.mjs <交付归档.zip> --expected-run-id <运行号> --expected-phase <fat|sat> --expected-sha256 <SHA-256>")
    ];

    public static DeliveryChecklistDefinition? Find(string key) =>
        Items.FirstOrDefault(x => string.Equals(x.Key, key, StringComparison.OrdinalIgnoreCase));
}

public sealed record DeliveryChecklistDefinitionView(
    string Key,
    int Sequence,
    string Category,
    string Title,
    string Method,
    string Expected,
    string Nature,
    string Binding,
    bool Required,
    string EvidenceHint,
    string? CommandHint);

public sealed record DeliveryChecklistCreateRequest(
    string? Phase,
    string? Environment = null,
    string? Title = null,
    string? Note = null,
    string? AcceptanceReportId = null);

public sealed record DeliveryChecklistRecordRequest(string? Status, string? Actual, string? Note);

public sealed record DeliveryChecklistCountsView(
    int Total,
    int Passed,
    int Failed,
    int NotExecuted,
    int NotApplicable,
    int Evidence,
    int Signoffs);

public sealed record DeliveryChecklistItemView(
    int Id,
    string Key,
    int Sequence,
    string Category,
    string Title,
    string Method,
    string Expected,
    string Nature,
    string Binding,
    bool Required,
    string EvidenceHint,
    string? CommandHint,
    string Status,
    string Actual,
    string Note,
    string? Operator,
    long? ExecutedTs,
    int EvidenceCount,
    IReadOnlyList<AcceptanceEvidenceView> Evidence);

public sealed record DeliveryChecklistRunView(
    string Id,
    string TemplateVersion,
    string Phase,
    string Environment,
    string Status,
    bool Locked,
    string Title,
    string Note,
    string ProductVersion,
    string ConfigVersion,
    string ConfigContentHash,
    string PlanSha256,
    string? AcceptanceReportId,
    string CreatedBy,
    long CreatedTs,
    string UpdatedBy,
    long UpdatedTs,
    long? SignedTs,
    string? SignatureHash,
    long? LockedTs,
    string? ScanFileName,
    bool HasScan,
    AcceptanceRunReadinessView Readiness,
    DeliveryChecklistCountsView Counts,
    IReadOnlyList<DeliveryChecklistItemView> Items,
    IReadOnlyList<AcceptanceSignoffView> Signoffs,
    string PlainText);

public sealed record DeliveryChecklistRunSummary(
    string Id,
    string Phase,
    string Status,
    bool Locked,
    string Title,
    string ProductVersion,
    string ConfigVersion,
    string CreatedBy,
    long CreatedTs,
    long? SignedTs,
    int Total,
    int Passed,
    int Failed,
    int NotExecuted,
    int OpenFindings = 0);
