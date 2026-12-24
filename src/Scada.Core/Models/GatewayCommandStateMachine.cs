namespace Scada.Core.Models;

public enum GatewayCommandState
{
    Queued,
    Reserved,
    Authorized,
    Completed,
    Unknown
}

public enum GatewayCommandEvent
{
    Queue,
    Reserve,
    Authorize,
    DuplicateAuthorize,
    CompleteConfirmed,
    CompleteFailed,
    CompleteNotSent,
    Expire,
    Cancel,
    PathChange,
    LateReceiptRefine,
    ReceiptUnknown,
    ReceiptDuplicate
}

/// <summary>
/// 网关命令状态机：Queued → Reserved → Authorized → Completed/Unknown；
/// 授权超时/会话结束/切换路径后的 Authorized 只能收口为 Unknown；
/// 已过期或已完成的命令不能再被授权；迟到但验签通过的持久回执允许把 Unknown 细化为 Completed，不重新执行。
/// </summary>
public static class GatewayCommandStateMachine
{
    public const string NameValue = "gateway-command";

    public static IReadOnlyList<StateMachineTransitionRow> Table { get; } =
    [
        new(NameValue, "command", nameof(GatewayCommandEvent.Queue), nameof(GatewayCommandState.Queued), nameof(GatewayCommandState.Queued), "受理入队：等待网关轮询预留"),
        new(NameValue, "command", nameof(GatewayCommandEvent.Reserve), nameof(GatewayCommandState.Queued), nameof(GatewayCommandState.Reserved), "网关轮询预留：设置执行时限并下发"),
        new(NameValue, "command", nameof(GatewayCommandEvent.Authorize), nameof(GatewayCommandState.Reserved), nameof(GatewayCommandState.Authorized), "网关确认执行并签发一次性执行令牌"),
        new(NameValue, "command", nameof(GatewayCommandEvent.DuplicateAuthorize), nameof(GatewayCommandState.Authorized), nameof(GatewayCommandState.Authorized), "重复授权：返回同一执行令牌，不重复执行"),
        new(NameValue, "command", nameof(GatewayCommandEvent.CompleteConfirmed), nameof(GatewayCommandState.Authorized), nameof(GatewayCommandState.Completed), "权威回执 Confirmed：记录回读并完成"),
        new(NameValue, "command", nameof(GatewayCommandEvent.CompleteConfirmed), nameof(GatewayCommandState.Reserved), nameof(GatewayCommandState.Completed), "回执 Confirmed：完成"),
        new(NameValue, "command", nameof(GatewayCommandEvent.CompleteFailed), nameof(GatewayCommandState.Authorized), nameof(GatewayCommandState.Completed), "权威回执 Failed：记录失败并完成"),
        new(NameValue, "command", nameof(GatewayCommandEvent.CompleteNotSent), nameof(GatewayCommandState.Queued), nameof(GatewayCommandState.Completed), "未离队即过期/取消/失联：明确未下发"),
        new(NameValue, "command", nameof(GatewayCommandEvent.CompleteNotSent), nameof(GatewayCommandState.Reserved), nameof(GatewayCommandState.Completed), "预留后失效：明确未下发"),
        new(NameValue, "command", nameof(GatewayCommandEvent.Expire), nameof(GatewayCommandState.Queued), nameof(GatewayCommandState.Completed), "排队超时：未下发"),
        new(NameValue, "command", nameof(GatewayCommandEvent.Expire), nameof(GatewayCommandState.Reserved), nameof(GatewayCommandState.Completed), "预留超时：未下发"),
        new(NameValue, "command", nameof(GatewayCommandEvent.Expire), nameof(GatewayCommandState.Authorized), nameof(GatewayCommandState.Unknown), "授权超时：执行结果未知，不自动重发"),
        new(NameValue, "command", nameof(GatewayCommandEvent.Cancel), nameof(GatewayCommandState.Queued), nameof(GatewayCommandState.Completed), "调用方取消（未授权）：明确未下发"),
        new(NameValue, "command", nameof(GatewayCommandEvent.Cancel), nameof(GatewayCommandState.Reserved), nameof(GatewayCommandState.Completed), "调用方取消（未授权）：明确未下发"),
        new(NameValue, "command", nameof(GatewayCommandEvent.Cancel), nameof(GatewayCommandState.Authorized), nameof(GatewayCommandState.Unknown), "调用方取消（已授权）：结果未知"),
        new(NameValue, "command", nameof(GatewayCommandEvent.PathChange), nameof(GatewayCommandState.Queued), nameof(GatewayCommandState.Completed), "采集路径变更（未授权）：明确未下发"),
        new(NameValue, "command", nameof(GatewayCommandEvent.PathChange), nameof(GatewayCommandState.Reserved), nameof(GatewayCommandState.Completed), "采集路径变更（未授权）：明确未下发"),
        new(NameValue, "command", nameof(GatewayCommandEvent.PathChange), nameof(GatewayCommandState.Authorized), nameof(GatewayCommandState.Unknown), "采集路径变更（已授权）：结果未知"),
        new(NameValue, "command", nameof(GatewayCommandEvent.LateReceiptRefine), nameof(GatewayCommandState.Unknown), nameof(GatewayCommandState.Completed), "迟到但验签通过的持久回执：细化未知结果，不重新执行"),
        new(NameValue, "command", nameof(GatewayCommandEvent.ReceiptUnknown), nameof(GatewayCommandState.Authorized), nameof(GatewayCommandState.Unknown), "权威回执 Unknown：保持结果未知，不自动重发"),
        new(NameValue, "command", nameof(GatewayCommandEvent.ReceiptUnknown), nameof(GatewayCommandState.Unknown), nameof(GatewayCommandState.Unknown), "迟到未知回执：保留未知状态并补充回执细节"),
        new(NameValue, "command", nameof(GatewayCommandEvent.ReceiptDuplicate), nameof(GatewayCommandState.Completed), nameof(GatewayCommandState.Completed), "完全相同回执重放：幂等确认，不改写结果"),
        new(NameValue, "command", nameof(GatewayCommandEvent.Authorize), nameof(GatewayCommandState.Queued), nameof(GatewayCommandState.Queued), "未预留的命令不能授权", false, "gateway.command.not_reserved", "命令尚未下发给网关预留"),
        new(NameValue, "command", nameof(GatewayCommandEvent.Authorize), nameof(GatewayCommandState.Completed), nameof(GatewayCommandState.Completed), "终态命令不能授权", false, "command_not_executable", "命令不可执行"),
        new(NameValue, "command", nameof(GatewayCommandEvent.Authorize), nameof(GatewayCommandState.Unknown), nameof(GatewayCommandState.Unknown), "结果未知命令不能授权", false, "command_not_executable", "命令不可执行"),
        new(NameValue, "command", "AnyComplete", nameof(GatewayCommandState.Completed), nameof(GatewayCommandState.Completed), "完成态拒绝新结果回执覆盖", false, "gateway.receipt.conflict", "已确认命令回执不能改写"),
        new(NameValue, "command", "AnyComplete", nameof(GatewayCommandState.Unknown), nameof(GatewayCommandState.Unknown), "未知态只接受验签通过的迟到持久回执细化", false, "gateway.receipt.conflict", "已确认命令回执不能改写")
    ];

    public static IReadOnlyList<StateMachineRejectReason> Rejects { get; } =
    [
        new("gateway.command.invalid_request", "命令标识、操作账户或数值无效"),
        new("gateway.command.payload_conflict", "相同命令 ID 的账户或内容不一致"),
        new("gateway.command.not_ready", "网关或设备未在线确认当前配置"),
        new("gateway.command.queue_full", "网关闭待处理命令已达到限额"),
        new("gateway.command.text_unsupported", "网关版本不支持字符串写入"),
        new("gateway.command.expired_not_sent", "命令未授权即过期，明确未下发"),
        new("gateway.command.execution_unknown", "执行授权已发出但结果未知，不自动重发"),
        new("gateway.command.not_executable", "命令当前不可执行"),
        new("gateway.command.already_terminal", "命令已进入终态"),
        new("command_not_executable", "命令不可执行"),
        new("gateway.command.not_reserved", "命令尚未下发给网关预留"),
        new("gateway.receipt.conflict", "已确认命令回执不能改写"),
        new("gateway.receipt.stream_mismatch", "回执不属于当前安装数据流"),
        new("gateway.receipt.token_invalid", "命令执行授权无效"),
        new("gateway.receipt.invalid", "命令回执无效"),
        new("gateway.command.already_authorized", "命令已授权"),
        new("gateway.command.not_found", "命令不存在"),
        new("gateway.session.expired", "缺少有效的网关会话，请先握手"),
        new(StateMachineRejectCodes.UnknownEvent, "未知网关命令事件")
    ];

    public static IReadOnlyList<string> States { get; } = Enum.GetNames<GatewayCommandState>();
    public static IReadOnlyList<string> Events { get; } = Enum.GetNames<GatewayCommandEvent>();
    public static IReadOnlyList<StateMachineTransitionRow> Transitions => Table;

    public static GatewayCommandState Parse(string? state) => state switch
    {
        nameof(GatewayCommandState.Reserved) => GatewayCommandState.Reserved,
        nameof(GatewayCommandState.Authorized) => GatewayCommandState.Authorized,
        nameof(GatewayCommandState.Completed) => GatewayCommandState.Completed,
        nameof(GatewayCommandState.Unknown) => GatewayCommandState.Unknown,
        _ => GatewayCommandState.Queued
    };

    public static string ToStateString(GatewayCommandState state) => state.ToString();

    public static StateMachineDecision<GatewayCommandState> Decide(GatewayCommandState from, GatewayCommandEvent evt)
    {
        var reject = (string code, string why) => new StateMachineDecision<GatewayCommandState>(false, from, from, why, new(code, why));
        switch (evt)
        {
            case GatewayCommandEvent.Queue:
                return new(true, from, GatewayCommandState.Queued, "受理入队");
            case GatewayCommandEvent.Reserve:
                return from switch
                {
                    GatewayCommandState.Queued => new(true, from, GatewayCommandState.Reserved, "网关轮询预留"),
                    GatewayCommandState.Reserved => new(true, from, from, "已预留：幂等保持"),
                    GatewayCommandState.Authorized => new(true, from, from, "已授权：保持"),
                    _ => reject("gateway.command.already_terminal", "命令已结束")
                };
            case GatewayCommandEvent.Authorize or GatewayCommandEvent.DuplicateAuthorize:
                return from switch
                {
                    GatewayCommandState.Reserved => new(true, from, GatewayCommandState.Authorized, "网关确认执行并签发执行令牌"),
                    GatewayCommandState.Authorized when evt == GatewayCommandEvent.DuplicateAuthorize =>
                        new(true, from, from, "重复授权：返回同一执行令牌"),
                    GatewayCommandState.Queued => reject("gateway.command.not_reserved", "命令尚未下发给网关预留"),
                    _ => reject("command_not_executable", "命令不可执行")
                };
            case GatewayCommandEvent.CompleteConfirmed:
                return from switch
                {
                    GatewayCommandState.Authorized or GatewayCommandState.Reserved =>
                        new(true, from, GatewayCommandState.Completed, "权威回执 Confirmed：记录回读并完成"),
                    GatewayCommandState.Unknown =>
                        new(true, from, GatewayCommandState.Completed, "迟到但验签通过的持久回执：细化未知结果，不重新执行"),
                    GatewayCommandState.Completed => new(true, from, from, "重复回执：幂等保持"),
                    _ => reject("gateway.receipt.conflict", "当前状态不接受确认回执")
                };
            case GatewayCommandEvent.CompleteFailed:
                return from switch
                {
                    GatewayCommandState.Authorized or GatewayCommandState.Reserved =>
                        new(true, from, GatewayCommandState.Completed, "权威回执 Failed：记录失败并完成"),
                    GatewayCommandState.Unknown =>
                        new(true, from, GatewayCommandState.Completed, "迟到但验签通过的失败回执：细化未知结果"),
                    GatewayCommandState.Completed => new(true, from, from, "重复回执：幂等保持"),
                    _ => reject("gateway.receipt.conflict", "当前状态不接受失败回执")
                };
            case GatewayCommandEvent.CompleteNotSent:
                return from switch
                {
                    GatewayCommandState.Queued or GatewayCommandState.Reserved =>
                        new(true, from, GatewayCommandState.Completed, "明确未下发：进入完成态"),
                    GatewayCommandState.Completed => new(true, from, from, "已完成：幂等保持"),
                    GatewayCommandState.Authorized => reject("gateway.receipt.conflict", "已授权命令不能标记为未下发"),
                    _ => reject("gateway.receipt.conflict", "未知结果不接受未下发回执")
                };
            case GatewayCommandEvent.Expire:
            case GatewayCommandEvent.Cancel:
            case GatewayCommandEvent.PathChange:
                return from switch
                {
                    GatewayCommandState.Queued or GatewayCommandState.Reserved =>
                        new(true, from, GatewayCommandState.Completed, "未授权阶段结束：明确未下发"),
                    GatewayCommandState.Authorized =>
                        new(true, from, GatewayCommandState.Unknown, "授权已发出但未收到回执：结果未知，不自动重发"),
                    _ => new(true, from, from, "终态：幂等保持")
                };
            case GatewayCommandEvent.LateReceiptRefine:
                return from == GatewayCommandState.Unknown
                    ? new(true, from, GatewayCommandState.Completed, "迟到持久回执细化未知结果")
                    : reject("gateway.receipt.conflict", "只有结果未知命令可细化");
            case GatewayCommandEvent.ReceiptUnknown:
                return from switch
                {
                    GatewayCommandState.Authorized or GatewayCommandState.Reserved or GatewayCommandState.Unknown =>
                        new(true, from, GatewayCommandState.Unknown, "权威回执 Unknown：保持结果未知，不自动重发"),
                    _ => reject("gateway.receipt.conflict", "已确认命令回执不能改写")
                };
            case GatewayCommandEvent.ReceiptDuplicate:
                return new(true, from, from, "完全相同的回执重放：幂等确认");
            default:
                return reject(StateMachineRejectCodes.UnknownEvent, "未知网关命令事件");
        }
    }
}
