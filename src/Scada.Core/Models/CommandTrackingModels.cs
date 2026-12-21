using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Scada.Core.Models;

/// <summary>
/// 本机控制命令的载荷类型。旧记录没有该字段，按数值解释。
/// </summary>
public static class CommandPayloadTypes
{
    public const string Number = "Number";
    public const string Text = "Text";

    public static string Normalize(string? payloadType) =>
        string.Equals(payloadType, Text, StringComparison.OrdinalIgnoreCase) ? Text : Number;
}

/// <summary>
/// 命令内容标识：同编号复用时比对载荷类型与内容标识，不能只看数值或展示文本。
/// </summary>
public static class CommandPayloadIdentity
{
    public static string Hash(string payloadType, double value, string? text)
    {
        var normalized = CommandPayloadTypes.Normalize(payloadType);
        var canonical = normalized == CommandPayloadTypes.Text
            ? "T:" + (text ?? "")
            : "N:" + value.ToString("R", CultureInfo.InvariantCulture);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }
}

public sealed record CommandApprovalInfo(
    Guid Id, string Kind, string Status, int? TagId, double? Value, string? Text,
    string RequestedBy, int RequestedByUserId, long RequestedTs, long ExpiresTs,
    string? DecidedBy, int? DecidedByUserId, long? DecidedTs, string? Comment, string? Message);

public sealed record CommandFeedbackEntry(long Ts, string UserName, string Action, string Result);

/// <summary>
/// 命令追踪统一视图：汇总本机账本、网关命令表、双人复核记录与最终操作反馈。
/// 结果未知时 ManualCheckRequired 为 true，提示人工核对现场状态，不自动重发。
/// </summary>
public sealed record CommandTrackingStatus(
    Guid Id,
    string Source,
    string PayloadType,
    int? GatewayId,
    int? DeviceId,
    int? TagId,
    double? Value,
    string? Text,
    string State,
    long CreatedTs,
    long? ExpiresTs,
    long? CompletedTs,
    GatewayCommandResult? Result,
    CommandApprovalInfo? Approval,
    IReadOnlyList<CommandFeedbackEntry> Feedback,
    bool ManualCheckRequired,
    string? ManualCheckMessage);
