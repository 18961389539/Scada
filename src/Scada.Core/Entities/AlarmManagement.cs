using System.Text.Json.Serialization;
using Scada.Core.Enums;
using Scada.Core.Security;

namespace Scada.Core.Entities;

// 暂挂：操作员临时屏蔽某条报警规则，限时，到期自动恢复；ClearedTs 为空表示仍在暂挂。
public class AlarmShelve
{
    public int Id { get; set; }
    public int RuleId { get; set; }
    public string Reason { get; set; } = string.Empty;
    public string User { get; set; } = string.Empty;
    public long StartTs { get; set; }
    public long UntilTs { get; set; }
    public long? ClearedTs { get; set; }
    public string? ClearedBy { get; set; }
}

// 报警实例的处理时间线：触发、确认（含备注）、备注、暂挂、抑制、升级、外发、恢复。
public class AlarmActivity
{
    public long Id { get; set; }
    public int AlarmEventId { get; set; }
    // 新事件和活动记录同一次提交时，用导航让数据库先写出事件编号再写活动。接口不返回这层对象。
    [JsonIgnore] public AlarmEvent? Event { get; set; }
    public long Ts { get; set; }
    public string? User { get; set; }
    public string Action { get; set; } = string.Empty;
    public string? Note { get; set; }
    public string? CorrelationId { get; set; }
}

public class NotificationChannel
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public NotificationChannelType Type { get; set; }
    public bool Enabled { get; set; } = true;
    // 非敏感参数（JSON）：邮件 host/port/useSsl/userName/from；webhook/短信 url/headerName。
    public string SettingsJson { get; set; } = "{}";
    // 敏感参数（SMTP 口令、webhook/短信鉴权头的值）以 DataProtection 加密保存，接口永不回显。
    [Sensitive]
    public string? SecretProtected { get; set; }
    public long Revision { get; set; } = 1;
}

public class DutyShift
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    // 本地时间的分钟数（0..1439）；End <= Start 表示跨零点。
    public int StartMinute { get; set; }
    public int EndMinute { get; set; }
    // 星期掩码：bit0=周日 ... bit6=周六；按班次开始那天判断。
    public int Days { get; set; } = 127;
    public bool Enabled { get; set; } = true;
}

// 投递失败重试跨班时的去向：沿用原收件人 / 转交当班匹配路由 / 使用备用渠道。
public enum NotificationShiftSwitch
{
    Keep = 0,
    FollowOnDuty = 1,
    FallbackChannel = 2
}

public class NotificationRoute
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
    public int ChannelId { get; set; }
    // null 表示全部区域。
    public int? AreaId { get; set; }
    public AlarmLevel MinLevel { get; set; } = AlarmLevel.Warning;
    // null 表示不限班次。
    public int? ShiftId { get; set; }
    // 收件人：邮箱或手机号，逗号/换行分隔；webhook 可为空。
    public string Recipients { get; set; } = string.Empty;
    public bool OnRaise { get; set; } = true;
    public bool OnRecover { get; set; }
    // 有值时为升级路由：报警持续未确认达到该分钟数才发送一次，不参与触发/恢复通知。
    public int? EscalateAfterMinutes { get; set; }
    // 默认不外发演练报警；开启后主题、正文和载荷必须标明演练。
    public bool IncludeSimulated { get; set; }
    // 失败重试跨班时的切换规则；默认 Keep 保持历史行为。
    public NotificationShiftSwitch ShiftSwitch { get; set; } = NotificationShiftSwitch.Keep;
    // 备用渠道：主渠道失败时改投；沿用本路由收件人。null 表示未配置。
    public int? FallbackChannelId { get; set; }
    public long Revision { get; set; } = 1;
}

public class AlarmNotificationLog
{
    public long Id { get; set; }
    public int AlarmEventId { get; set; }
    public int RouteId { get; set; }
    public int ChannelId { get; set; }
    public string Action { get; set; } = string.Empty;
    public long Ts { get; set; }
    public bool Success { get; set; }
    public string? Error { get; set; }
}

// 通知发件箱：每条“事件×动作×渠道×接收方”一行，DedupKey/DeliveryKey 唯一保证幂等；
// 重试按退避推进，区分发送请求（CreatedTs）、服务商受理（AcceptedTs）与人员确认（ConfirmedTs）。
public class NotificationOutbox
{
    public long Id { get; set; }
    public string DedupKey { get; set; } = string.Empty;
    // 稳定投递标识：事件+动作+渠道+接收方的规范化摘要，重试与跨班保持不变，并作为下游幂等键。
    public string? DeliveryKey { get; set; }
    // 报警通知填 AlarmEventId；报表投递填 ReportRunId（此时 RouteId=0，收件人存于 Recipients）。
    public int? AlarmEventId { get; set; }
    public long? ReportRunId { get; set; }
    public string? Recipients { get; set; }
    public int RouteId { get; set; }
    public int ChannelId { get; set; }
    public string Action { get; set; } = string.Empty;
    public string Status { get; set; } = NotificationOutboxStatus.Pending;
    public int Attempts { get; set; }
    public int MaxAttempts { get; set; }
    public long NextAttemptTs { get; set; }
    public long? LeaseUntilTs { get; set; }
    public long CreatedTs { get; set; }
    public long? SentTs { get; set; }
    // 服务商受理时间：发送调用返回成功（HTTP 2xx / SMTP 已接收）时写入。
    public long? AcceptedTs { get; set; }
    // 人员确认：值班人员确认收到该通知，独立于报警确认，也不代表服务商最终送达。
    public long? ConfirmedTs { get; set; }
    public string? ConfirmedBy { get; set; }
    // 最近一次发送结果未知（例如请求已发出但应答超时），服务商可能已经接收。
    public bool OutcomeUnknown { get; set; }
    // 在结果未知后对非幂等渠道重试过：下游可能已产生重复通知，界面与审计必须明确提示。
    public bool MayDuplicate { get; set; }
    public string? LastError { get; set; }
    // 进入终态（Sent/Failed/Reassigned）的时间，用于 24 小时健康统计与保留期清理。
    public long? FinishedTs { get; set; }
    // 最终失败经人工“已知悉”后不再计入健康告警。
    public long? AcknowledgedTs { get; set; }
    public string? AcknowledgedBy { get; set; }
    // 来源逻辑事件编号（AlarmEventOutbox.EventId），用于从报警事件追踪到各路由投递行；历史行与报表行为空。
    public string? SourceEventId { get; set; }
}

public static class NotificationOutboxStatus
{
    public const string Pending = "Pending";
    public const string Sending = "Sending";
    public const string Sent = "Sent";
    public const string Failed = "Failed";
    // 已按值班切换规则转交当班路由或备用渠道，由新的投递行继续，本身不再发送。
    public const string Reassigned = "Reassigned";
}

// 报警事件发件箱：报警状态变更与事件记录在同一个运行库事务提交，
// 后台服务按持久化事件匹配路由并写入 NotificationOutbox，避免保存后仅进内存队列导致通知丢失。
public class AlarmEventOutbox
{
    public long Id { get; set; }
    // 事件唯一编号（GUID），供日志、诊断与投递行追踪。
    public string EventId { get; set; } = string.Empty;
    public int AlarmEventId { get; set; }
    // 新报警与事件同一次提交时用导航让数据库先写出报警编号再写事件。接口不返回这层对象。
    [JsonIgnore] public AlarmEvent? Event { get; set; }
    public string Action { get; set; } = string.Empty;
    public long CreatedTs { get; set; }
    public string Status { get; set; } = AlarmEventOutboxStatus.Pending;
    public int Attempts { get; set; }
    public long NextAttemptTs { get; set; }
    // 分发器抢占租约；处理中崩溃后租约过期由后台或接管主机继续处理。
    public long? LeaseUntilTs { get; set; }
    public long? ProcessedTs { get; set; }
    public string? LastError { get; set; }
    // 同一报警事件的逻辑版本（1 起递增），(AlarmEventId, EventVersion) 唯一保证重试/接管不重复入队。
    public int EventVersion { get; set; } = 1;
}

public static class AlarmEventOutboxStatus
{
    public const string Pending = "Pending";
    public const string Processing = "Processing";
    public const string Processed = "Processed";
    public const string Failed = "Failed";
}

// 投递生命周期阶段：发送请求 → 服务商受理 → 人员确认；失败/转交单独标示。
public static class NotificationDeliveryStage
{
    public const string Requested = "Requested";
    public const string Accepted = "Accepted";
    public const string Confirmed = "Confirmed";
    public const string Failed = "Failed";
    public const string Reassigned = "Reassigned";

    public static string Of(NotificationOutbox item) =>
        item.ConfirmedTs is not null ? Confirmed
        : item.AcceptedTs is not null ? Accepted
        : item.Status == NotificationOutboxStatus.Failed ? Failed
        : item.Status == NotificationOutboxStatus.Reassigned ? Reassigned
        : Requested;
}
