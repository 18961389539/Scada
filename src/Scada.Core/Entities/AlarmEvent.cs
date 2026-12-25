using Scada.Core.Enums;
using Scada.Core.Models;

namespace Scada.Core.Entities;

public class AlarmEvent
{
    public int Id { get; set; }
    public int? TagId { get; set; }
    public int? DeviceId { get; set; }
    public int? GatewayId { get; set; }
    public string? EndReason { get; set; }
    public int? RuleId { get; set; }
    public AlarmLevel Level { get; set; }
    // 事件级治理快照：规则后续修改类别/后果/响应时间时，历史报警仍按触发时的口径统计与筛选。
    public AlarmCategory Category { get; set; } = AlarmCategory.Process;
    public AlarmConsequence Consequence { get; set; } = AlarmConsequence.Major;
    public int ResponseTimeSec { get; set; }
    public double Value { get; set; }
    public long StartTs { get; set; }
    public long? EndTs { get; set; }
    public string? AckUser { get; set; }
    public long? AckTs { get; set; }
    // 首次确认时填写的处理说明（严重报警必填）；后续补充说明走 AlarmActivity(comment)。
    public string? AckNote { get; set; }
    public string Message { get; set; } = string.Empty;
    // 英文文案快照：界面按语言选择展示，规则删除后历史报警仍可读。
    public string? MessageEn { get; set; }
    // 暂挂/抑制/抖动标记：带标记的报警照常记录，但不发声、不外发。
    public bool Shelved { get; set; }
    public bool Suppressed { get; set; }
    public string? SuppressReason { get; set; }
    // 抑制来源：Condition（规则条件）/ Flood（报警洪水）/ Manual（人工抑制）/ Maintenance（设备维护自动屏蔽）。
    public string? SuppressSource { get; set; }
    public string? SuppressedBy { get; set; }
    public long? SuppressedTs { get; set; }
    // 人工抑制到期时间；为空表示需人工解除或随报警恢复结束。
    public long? SuppressUntilTs { get; set; }
    // 报警升级：未确认超时升级路由触发或人工升级后置位；确认后统一状态转为 Acknowledged。
    public bool Escalated { get; set; }
    public long? EscalatedTs { get; set; }
    public int EscalationCount { get; set; }
    // 因规则停用（OutOfService）结束的报警：统一状态为 OutOfService（确认后 Closed）。
    public bool OutOfService { get; set; }
    // 重复触发合并到同一条未关闭记录的次数（同一报警不会重复产生多条未关闭记录）。
    public int MergedCount { get; set; }
    // 报警洪水触发的系统级报警所属区域；普通测点/设备报警为空。
    public int? FloodAreaId { get; set; }
    // 触发/处理链路关联号：贯通报警活动、确认审计与通知投递追踪。
    public string? CorrelationId { get; set; }
    public bool Chattering { get; set; }
    // 洪水片段首出：该片段内最早的一条应报警报警，用于快速定位根因。
    public bool FirstOut { get; set; }
    // 设备级首出：同一设备本次报警片段中最早触发的一条，不受洪水窗口限制，用于定位根因。
    public bool FirstUp { get; set; }
    // 演练/仿真触发的报警：界面和 MCP 可见，官方 KPI 与 OEE 报警导入默认排除。
    public bool Simulated { get; set; }
}

// ISA-18.2 报警状态：活动未确认/活动已确认/恢复未确认/正常（恢复且已确认）。
public static class AlarmStates
{
    public const string Unack = "Unack";
    public const string Acked = "Acked";
    public const string RtnUnack = "RtnUnack";
    public const string Normal = "Normal";

    // 与 AlarmStateMachine.LifecycleOf 同一来源，避免状态字符串与状态转换表分叉。
    public static string Of(AlarmEvent alarm) => AlarmStateMachine.LifecycleOf(alarm).ToString();

    // 统一报警状态（9 态）：Normal/Active/Acknowledged/Shelved/Suppressed/OutOfService/Returned/Escalated/Closed。
    public static string Unified(AlarmEvent alarm) => AlarmStateMachine.StatusOf(alarm).ToString();

    // 是否需要向操作员报警（声光、外发）。
    public static bool Annunciated(AlarmEvent alarm) => !alarm.OutOfService && !alarm.Shelved && !alarm.Suppressed && !alarm.Chattering;
}

// 统一报警状态名称常量，供接口、文档与状态机断言共用。
public static class AlarmStatuses
{
    public const string Normal = "Normal";
    public const string Active = "Active";
    public const string Acknowledged = "Acknowledged";
    public const string Shelved = "Shelved";
    public const string Suppressed = "Suppressed";
    public const string OutOfService = "OutOfService";
    public const string Returned = "Returned";
    public const string Escalated = "Escalated";
    public const string Closed = "Closed";
}
