namespace Scada.Server.Services;

/// <summary>验收结论的稳定字符串（接口、报告文件与导出共用，不随界面语言变化）。</summary>
public static class ProjectAcceptanceStatus
{
    public const string Pass = "pass";
    public const string Warning = "warning";
    public const string Fail = "fail";

    public static int Rank(string? status) => status switch
    {
        Fail => 3,
        Warning => 2,
        Pass => 1,
        _ => 0
    };

    public static string Worst(string? left, string? right) => Rank(left) >= Rank(right) ? left ?? Pass : right ?? Pass;

    /// <summary>0 通过，1 有条件通过（仅警告），2 不通过（存在失败项）。</summary>
    public static int ExitCode(string? status) => status == Fail ? 2 : status == Warning ? 1 : 0;
}

public static class ProjectAcceptanceSeverity
{
    public const string Error = "error";
    public const string Warning = "warning";
}

public sealed record ProjectAcceptanceRuleDefinition(
    string Key,
    string CategoryKey,
    string CategoryName,
    string Name,
    string Description,
    int Order);

public sealed record ProjectAcceptanceCategoryDefinition(
    string Key,
    string Name,
    string Description,
    int Order,
    IReadOnlyList<ProjectAcceptanceRuleDefinition> Rules);

/// <summary>
/// 交付前验收规则目录：11 个验收大类、29 条检查项。顺序即界面与导出报告中的展示顺序。
/// 每条规则都是只读检查；实际设备写入测试不在此目录内（见 ProjectAcceptanceService.RunWriteTestAsync）。
/// </summary>
public static class ProjectAcceptanceRuleCatalog
{
    public const string DeviceCommunication = "device-communication";
    public const string TagConfig = "tag-config";
    public const string AlarmConfig = "alarm-config";
    public const string HistoryData = "history-data";
    public const string Screens = "screens";
    public const string UserPermissions = "user-permissions";
    public const string Control = "control";
    public const string Backup = "backup";
    public const string Gateway = "gateway";
    public const string SystemResources = "system-resources";
    public const string SoftwareVersions = "software-versions";

    public const string DeviceOnlineRate = "device-online-rate";
    public const string DeviceCommTimeout = "device-comm-timeout";
    public const string DeviceAddress = "device-address";
    public const string TagDuplicateAddress = "tag-duplicate-address";
    public const string TagDanglingReference = "tag-dangling-reference";
    public const string TagTypeConflict = "tag-type-conflict";
    public const string AlarmLimits = "alarm-limits";
    public const string AlarmDeadband = "alarm-deadband";
    public const string AlarmInvalidRules = "alarm-invalid-rules";
    public const string HistoryArchive = "history-archive";
    public const string HistoryGaps = "history-gaps";
    public const string HistoryBacklog = "history-backlog";
    public const string ScreenInvalidElements = "screen-invalid-elements";
    public const string ScreenMissingBindings = "screen-missing-bindings";
    public const string ScreenNavigation = "screen-navigation";
    public const string RoleConfig = "role-config";
    public const string PermissionAnomalies = "permission-anomalies";
    public const string ControlUnfinished = "control-unfinished";
    public const string ControlLeases = "control-leases";
    public const string BackupRecent = "backup-recent";
    public const string BackupRestoreVerification = "backup-restore-verification";
    public const string GatewayConfigVersion = "gateway-config-version";
    public const string GatewayCache = "gateway-cache";
    public const string SystemCpu = "system-cpu";
    public const string SystemMemory = "system-memory";
    public const string SystemDisk = "system-disk";
    public const string VersionServer = "version-server";
    public const string VersionClient = "version-client";
    public const string VersionDatabase = "version-database";

    public static readonly IReadOnlyList<ProjectAcceptanceCategoryDefinition> Categories = BuildCategories();

    public static readonly IReadOnlyList<ProjectAcceptanceRuleDefinition> Rules =
        Categories.SelectMany(category => category.Rules).ToArray();

    public static readonly IReadOnlyDictionary<string, ProjectAcceptanceRuleDefinition> ByKey =
        Rules.ToDictionary(rule => rule.Key, StringComparer.Ordinal);

    public static ProjectAcceptanceRuleDefinition? Find(string? key) =>
        key is not null && ByKey.TryGetValue(key, out var rule) ? rule : null;

    private static IReadOnlyList<ProjectAcceptanceCategoryDefinition> BuildCategories()
    {
        static ProjectAcceptanceCategoryDefinition Category(string key, string name, string description, int order,
            params ProjectAcceptanceRuleDefinition[] rules) => new(key, name, description, order, rules);

        static ProjectAcceptanceRuleDefinition Rule(string categoryKey, string categoryName, string key, string name,
            string description, int order) => new(key, categoryKey, categoryName, name, description, order);

        var device = Category(DeviceCommunication, "设备通信", "在线率、通信超时与设备地址配置", 1,
            Rule(DeviceCommunication, "设备通信", DeviceOnlineRate, "设备在线率", "检查已启用设备是否在线，离线设备定位到具体设备", 1),
            Rule(DeviceCommunication, "设备通信", DeviceCommTimeout, "通信超时", "检查设备状态是否出现通信超时或连续失败", 2),
            Rule(DeviceCommunication, "设备通信", DeviceAddress, "地址异常", "检查设备端点、通道/网关归属与协议参数是否有效", 3));

        var tag = Category(TagConfig, "测点配置", "重复地址、失效引用与类型冲突", 2,
            Rule(TagConfig, "测点配置", TagDuplicateAddress, "重复地址", "检查同设备同区域/DB 内测点地址是否重叠", 1),
            Rule(TagConfig, "测点配置", TagDanglingReference, "失效引用", "检查测点、计算依赖、报警规则、控制点与顺控的引用是否仍然存在", 2),
            Rule(TagConfig, "测点配置", TagTypeConflict, "类型冲突", "检查同地址测点类型冲突、字符串长度及物理/计算测点配置", 3));

        var alarm = Category(AlarmConfig, "报警配置", "上下限、死区与无效规则", 3,
            Rule(AlarmConfig, "报警配置", AlarmLimits, "上下限", "检查阈值是否落在测点量程内、上下限是否交叉", 1),
            Rule(AlarmConfig, "报警配置", AlarmDeadband, "死区", "检查恢复死区、触发/恢复延时与位索引是否合法", 2),
            Rule(AlarmConfig, "报警配置", AlarmInvalidRules, "无效规则", "检查报警规则的目标测点、表达式、抑制测点与重复键", 3));

        var history = Category(HistoryData, "历史数据", "归档状态、数据缺口与积压量", 4,
            Rule(HistoryData, "历史数据", HistoryArchive, "归档状态", "检查历史归档目录、库文件与写入器健康状态", 1),
            Rule(HistoryData, "历史数据", HistoryGaps, "数据缺口", "检查历史丢失窗口、损坏行与隔离记录", 2),
            Rule(HistoryData, "历史数据", HistoryBacklog, "积压量", "检查历史写入待处理记录与暂存积压", 3));

        var screens = Category(Screens, "组态画面", "无效图元、失效绑定与跳转异常", 5,
            Rule(Screens, "组态画面", ScreenInvalidElements, "无效图元", "检查画面 JSON、图元定义、图库引用与发布状态", 1),
            Rule(Screens, "组态画面", ScreenMissingBindings, "失效绑定", "检查图元绑定的测点是否仍然存在", 2),
            Rule(Screens, "组态画面", ScreenNavigation, "跳转异常", "检查画面跳转/弹窗目标是否存在且已发布", 3));

        var users = Category(UserPermissions, "用户权限", "角色配置与异常权限分配", 6,
            Rule(UserPermissions, "用户权限", RoleConfig, "角色配置", "检查角色权限、角色分配引用与管理员账号可用性", 1),
            Rule(UserPermissions, "用户权限", PermissionAnomalies, "异常权限分配", "检查停用账号仍持有权限、区域作用域越权与口令未改等异常", 2));

        var control = Category(Control, "控制功能", "未完成控制与异常租约", 7,
            Rule(Control, "控制功能", ControlUnfinished, "未完成控制", "检查待复核、执行中、运行中的控制请求、命令与顺控", 1),
            Rule(Control, "控制功能", ControlLeases, "异常租约", "检查点动租约是否残留或过期未释放，以及挂牌与就地状态", 2));

        var backup = Category(Backup, "数据备份", "最近备份与恢复验证记录", 8,
            Rule(Backup, "数据备份", BackupRecent, "最近备份", "检查是否已有完整备份、最近备份时间与最近一次备份结果", 1),
            Rule(Backup, "数据备份", BackupRestoreVerification, "恢复验证记录", "检查恢复演练是否开启、最近备份是否通过恢复验证", 2));

        var gateway = Category(Gateway, "网关", "配置版本与缓存状态", 9,
            Rule(Gateway, "网关", GatewayConfigVersion, "配置版本", "检查已启用网关的在线状态、配置确认与配置版本一致性", 1),
            Rule(Gateway, "网关", GatewayCache, "缓存状态", "检查网关待传批次、死信、存储水位与健康五态", 2));

        var system = Category(SystemResources, "系统资源", "CPU、内存与磁盘余量", 10,
            Rule(SystemResources, "系统资源", SystemCpu, "CPU", "检查服务进程 CPU 占用是否过高", 1),
            Rule(SystemResources, "系统资源", SystemMemory, "内存", "检查系统内存占用是否过高", 2),
            Rule(SystemResources, "系统资源", SystemDisk, "磁盘余量", "检查数据目录所在磁盘剩余空间", 3));

        var versions = Category(SoftwareVersions, "软件版本", "服务端、客户端与数据库版本", 11,
            Rule(SoftwareVersions, "软件版本", VersionServer, "服务端", "记录服务端版本并检查版本信息是否完整", 1),
            Rule(SoftwareVersions, "软件版本", VersionClient, "客户端", "检查在线桌面客户端版本是否落后或不合规", 2),
            Rule(SoftwareVersions, "软件版本", VersionDatabase, "数据库", "检查配置库、运行库与历史库的迁移/文件状态", 3));

        return [device, tag, alarm, history, screens, users, control, backup, gateway, system, versions];
    }
}