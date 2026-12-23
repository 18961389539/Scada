namespace Scada.Server.Services;

/// <summary>验收结论的稳定字符串（接口、报告文件与导出共用，不随界面语言变化）。</summary>
public static class ProjectAcceptanceStatus
{
    public const string Pass = "pass";
    public const string Warning = "warning";
    public const string NotExecuted = "not-executed";
    public const string NotApplicable = "not-applicable";
    public const string Fail = "fail";
    /// <summary>空状态兜底值；无法识别的原始状态码在展示时保留原码，不归入通过。</summary>
    public const string Unknown = "unknown";

    /// <summary>严重度排序：不适用 &lt; 通过 &lt; 警告 &lt; 未执行 &lt; 未知 &lt; 失败。未知状态比未执行更严重，不能被其它状态吞掉，也不能签收。</summary>
    public static int Rank(string? status) => status switch
    {
        Fail => 5,
        NotExecuted => 3,
        Warning => 2,
        Pass => 1,
        NotApplicable => 0,
        _ => 4
    };

    /// <summary>只把五种已知状态视为已知；任何拼写差异、空值或未来新增码都按未知处理。</summary>
    public static bool IsKnown(string? status) =>
        status is Pass or Warning or NotExecuted or NotApplicable or Fail;

    public static string Worst(string? left, string? right)
    {
        var normalizedLeft = string.IsNullOrWhiteSpace(left) ? Unknown : left;
        var normalizedRight = string.IsNullOrWhiteSpace(right) ? Unknown : right;
        return Rank(normalizedLeft) >= Rank(normalizedRight) ? normalizedLeft : normalizedRight;
    }

    public static bool IsPass(string? status) => status == Pass || status == NotApplicable;

    /// <summary>正式签收只接受明确的通过；未知状态、未执行、警告、失败、不适用均不可签收。</summary>
    public static bool CanSignOff(string? status) => status == Pass;

    public static string ResultText(string? status) => status switch
    {
        Pass => "通过",
        Fail => "不通过",
        NotExecuted => "未完成",
        Warning => "有条件通过",
        NotApplicable => "不适用",
        _ => "未知状态"
    };

    public static string Label(string? status) => status switch
    {
        Pass => "通过",
        Fail => "不通过",
        NotExecuted => "未执行",
        NotApplicable => "不适用",
        Warning => "警告",
        _ => string.IsNullOrWhiteSpace(status) ? "未知状态（空）" : $"未知状态（{status}）"
    };

    /// <summary>0 通过，1 有条件通过（仅警告），2 不通过、未执行或未知状态（均不能签收）。</summary>
    public static int ExitCode(string? status) => status == Pass ? 0 : status == Warning ? 1 : 2;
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
/// 面向客户交付的统一验收规则目录：11 个验收大类、36 条只读检查项，覆盖
/// 设备通信、测点、报警、历史、HMI、控制、网关、主备、数据库、性能与配置。
/// 顺序即界面与导出报告中的展示顺序。每条规则都只读取快照；涉及设备动作的测试
/// 不在此目录内，必须经独立授权与现场条件确认后单独执行（见 ProjectAcceptanceService.RunWriteTestAsync）。
/// </summary>
public static class ProjectAcceptanceRuleCatalog
{
    public const string DeviceCommunication = "device-communication";
    public const string Tags = "tags";
    public const string Alarms = "alarms";
    public const string History = "history";
    public const string Hmi = "hmi";
    public const string Control = "control";
    public const string Gateway = "gateway";
    public const string HighAvailability = "ha";
    public const string Database = "database";
    public const string Performance = "performance";
    public const string Config = "config";

    public const string DeviceOnlineRate = "device-online-rate";
    public const string DeviceCommTimeout = "device-comm-timeout";
    public const string DeviceCommLatency = "device-comm-latency";
    public const string TagAddress = "tag-address";
    public const string TagDataType = "tag-data-type";
    public const string TagQuality = "tag-quality";
    public const string TagValidity = "tag-validity";
    public const string AlarmTrigger = "alarm-trigger";
    public const string AlarmRecovery = "alarm-recovery";
    public const string AlarmAck = "alarm-ack";
    public const string AlarmDelay = "alarm-delay";
    public const string HistoryStorage = "history-storage";
    public const string HistoryQuery = "history-query";
    public const string HistoryGaps = "history-gaps";
    public const string HmiInvalidBindings = "hmi-invalid-bindings";
    public const string HmiPageLoad = "hmi-page-load";
    public const string HmiControlAnomalies = "hmi-control-anomalies";
    public const string ControlPermission = "control-permission";
    public const string ControlInterlock = "control-interlock";
    public const string ControlFeedback = "control-feedback";
    public const string ControlAudit = "control-audit";
    public const string GatewayOfflineCache = "gateway-offline-cache";
    public const string GatewayReconnect = "gateway-reconnect";
    public const string HaSync = "ha-sync";
    public const string HaTakeover = "ha-takeover";
    public const string HaWriteIsolation = "ha-write-isolation";
    public const string DatabaseCapacity = "database-capacity";
    public const string DatabaseBackup = "database-backup";
    public const string DatabaseRestore = "database-restore";
    public const string PerformanceCpu = "perf-cpu";
    public const string PerformanceMemory = "perf-memory";
    public const string PerformanceLatency = "perf-latency";
    public const string ConfigVersion = "config-version";
    public const string ConfigDependencies = "config-dependencies";
    public const string ConfigCompatibility = "config-compatibility";
    public const string ConfigScenarios = "config-scenarios";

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

        var device = Category(DeviceCommunication, "设备通信", "在线率、超时与通信耗时", 1,
            Rule(DeviceCommunication, "设备通信", DeviceOnlineRate, "在线率", "检查已启用设备是否在线，离线设备定位到具体设备", 1),
            Rule(DeviceCommunication, "设备通信", DeviceCommTimeout, "超时", "检查设备是否出现通信超时、连续失败或周期超过超时阈值", 2),
            Rule(DeviceCommunication, "设备通信", DeviceCommLatency, "通信耗时", "统计已在线设备的最近采集周期耗时并检查是否超过轮询周期或超时阈值", 3));

        var tags = Category(Tags, "测点", "地址、数据类型、质量与有效期", 2,
            Rule(Tags, "测点", TagAddress, "地址", "检查同设备同区域/DB 内测点地址是否重叠", 1),
            Rule(Tags, "测点", TagDataType, "数据类型", "检查同地址测点类型冲突、字符串长度、量程与物理/计算测点配置", 2),
            Rule(Tags, "测点", TagQuality, "质量", "检查已启用设备测点的当前实时质量（坏值、可疑值、无采样）", 3),
            Rule(Tags, "测点", TagValidity, "有效期", "检查测点实时值是否超过有效期（陈旧）或缺失采样", 4));

        var alarms = Category(Alarms, "报警", "触发、恢复、确认与延时", 3,
            Rule(Alarms, "报警", AlarmTrigger, "触发", "检查报警规则目标、阈值/量程/顺序、表达式、位索引与规则键是否有效", 1),
            Rule(Alarms, "报警", AlarmRecovery, "恢复", "检查恢复死区、恢复延时及恢复死区与高低限是否交叉", 2),
            Rule(Alarms, "报警", AlarmAck, "确认", "检查允许响应时间配置，以及活动报警是否超时未确认", 3),
            Rule(Alarms, "报警", AlarmDelay, "延时", "检查触发延时与响应时间配置是否在合理范围", 4));

        var history = Category(History, "历史", "存储、查询与数据缺口", 4,
            Rule(History, "历史", HistoryStorage, "存储", "检查历史归档目录、库文件、写入器健康、写入失败与内存/暂存积压", 1),
            Rule(History, "历史", HistoryQuery, "查询", "执行一次只读历史查询探针，验证历史查询链路可用且耗时在超时阈值内", 2),
            Rule(History, "历史", HistoryGaps, "数据缺口", "检查历史丢失窗口、损坏行与隔离记录", 3));

        var hmi = Category(Hmi, "HMI", "无效绑定、页面加载与控件异常", 5,
            Rule(Hmi, "HMI", HmiInvalidBindings, "无效绑定", "检查图元绑定的测点、设备或对象是否仍然存在", 1),
            Rule(Hmi, "HMI", HmiPageLoad, "页面加载", "检查画面 JSON 解析、发布状态、草稿未发布修改与页面结构问题", 2),
            Rule(Hmi, "HMI", HmiControlAnomalies, "控件异常", "检查控件不可写、单位不一致、隐藏动作、区域跳转受限与跳转目标异常", 3));

        var control = Category(Control, "控制", "权限、联锁、反馈与审计", 6,
            Rule(Control, "控制", ControlPermission, "权限", "检查角色配置、异常权限分配与管理员账号可用性", 1),
            Rule(Control, "控制", ControlInterlock, "联锁", "检查操作挂牌、就地控制状态与联锁/许可配置", 2),
            Rule(Control, "控制", ControlFeedback, "反馈", "检查控制反馈配置，以及未完成控制请求、命令、顺控、配方下发与残留点动租约", 3),
            Rule(Control, "控制", ControlAudit, "审计", "检查审计发件箱投递状态、损坏隔离记录与最近控制审计记录", 4));

        var gateway = Category(Gateway, "网关", "离线缓存与断线恢复", 7,
            Rule(Gateway, "网关", GatewayOfflineCache, "离线缓存", "检查已启用网关待传批次、死信、存储水位、暂停区间与健康五态", 1),
            Rule(Gateway, "网关", GatewayReconnect, "断线恢复", "检查已启用网关在线状态、心跳租约、配置确认与配置版本一致性", 2));

        var ha = Category(HighAvailability, "主备", "同步、接管与写入隔离", 8,
            Rule(HighAvailability, "主备", HaSync, "同步", "启用主备时检查配置/运行库/历史复制延迟与复制错误", 1),
            Rule(HighAvailability, "主备", HaTakeover, "接管", "启用主备时检查主机资格、仲裁状态与接管记录验证", 2),
            Rule(HighAvailability, "主备", HaWriteIsolation, "写入隔离", "启用主备时检查备机只读、主机控制许可与会话可信状态", 3));

        var database = Category(Database, "数据库", "容量、备份与恢复", 9,
            Rule(Database, "数据库", DatabaseCapacity, "容量", "检查配置库/运行库/历史库文件大小与磁盘剩余空间", 1),
            Rule(Database, "数据库", DatabaseBackup, "备份", "检查是否已有完整备份、最近备份时间与最近一次备份结果", 2),
            Rule(Database, "数据库", DatabaseRestore, "恢复", "检查恢复演练是否开启、最近备份是否通过恢复验证", 3));

        var performance = Category(Performance, "性能", "CPU、内存与延迟", 10,
            Rule(Performance, "性能", PerformanceCpu, "CPU", "检查服务进程 CPU 占用是否过高", 1),
            Rule(Performance, "性能", PerformanceMemory, "内存", "检查系统内存占用是否过高", 2),
            Rule(Performance, "性能", PerformanceLatency, "延迟", "统计设备采集周期延迟，检查最大耗时是否超过轮询周期或超时阈值", 3));

        var config = Category(Config, "配置", "版本、依赖关系与兼容性", 11,
            Rule(Config, "配置", ConfigVersion, "版本", "记录软件与配置版本并检查版本信息是否完整、配置版本是否已建立", 1),
            Rule(Config, "配置", ConfigDependencies, "依赖关系", "检查设备通道/网关、测点、计算依赖、报警、控制点与顺控之间的引用完整性", 2),
            Rule(Config, "配置", ConfigCompatibility, "兼容性", "检查数据库迁移/文件状态与在线桌面客户端版本兼容性", 3),
            Rule(Config, "配置", ConfigScenarios, "业务场景回归", "在隔离仿真中执行已启用的业务回归场景，检查模拟输入下的报警、停机计时、产量计数与测点质量是否符合预期", 4));

        return [device, tags, alarms, history, hmi, control, gateway, ha, database, performance, config];
    }
}