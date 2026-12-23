using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace Scada.Core.Licensing;

/// <summary>到期前的一档提醒：到期前多少天、对应日期、当前是否已经到达。</summary>
public sealed record LicenseReminderStage(int DaysBefore, DateTimeOffset DueAt, bool Reached);

/// <summary>到期前提示节奏：全部分档、当前所在档位、下一次提醒时间。</summary>
public sealed record LicenseReminderSchedule(
    IReadOnlyList<LicenseReminderStage> Stages,
    LicenseReminderStage? Current,
    DateTimeOffset? NextDueAt);

/// <summary>激活/预览时相对现有授权的变更类型：续期、换机、缩短或重签。</summary>
public enum LicenseChangeKind
{
    /// <summary>当前没有可比较的授权记录（试用或首次激活）。</summary>
    New,
    /// <summary>同一台机器，到期时间延后：续期。</summary>
    Renewal,
    /// <summary>绑定机器发生变化：工控机更换。</summary>
    MachineReplacement,
    /// <summary>同一台机器，到期时间提前。</summary>
    Shortened,
    /// <summary>同一台机器、同一到期时间，仅换授权编号或重签。</summary>
    Reissue
}

/// <summary>现场离线续期申请的用途。</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LicenseRenewalPurpose>))]
public enum LicenseRenewalPurpose
{
    /// <summary>原机器到期续期。</summary>
    Renewal,
    /// <summary>更换工控机（新机器生成申请，附原机器码）。</summary>
    MachineReplacement,
    /// <summary>恢复演练：使用测试许可在隔离站点走完整流程。</summary>
    RecoveryDrill
}

/// <summary>
/// 站点侧生成的离线续期/换机申请：断网站点把本文件或文本交给厂商，厂商据此离线签发新激活码。
/// 申请里只有机器码与当前授权摘要，不含任何私钥；校验码只用于发现抄写/传输损坏，不构成签名。
/// </summary>
public sealed record LicenseRenewalRequest
{
    public string RequestId { get; init; } = "";
    public LicenseRenewalPurpose Purpose { get; init; }
    public string SiteName { get; init; } = "";
    /// <summary>需要签发到的机器码：续期是当前机器，换机是新工控机。</summary>
    public string MachineId { get; init; } = "";
    /// <summary>换机时的原机器码（续期可为空）。</summary>
    public string PreviousMachineId { get; init; } = "";
    public string? LicenseId { get; init; }
    public string? Customer { get; init; }
    public DateTimeOffset? CurrentExpiresAt { get; init; }
    public string? Note { get; init; }
    public DateTimeOffset RequestedAt { get; init; }
    /// <summary>申请时站点设备用量（换机/续期时供厂商核对合同范围）。</summary>
    public int Devices { get; init; }
    /// <summary>申请时站点测点用量。</summary>
    public int Tags { get; init; }
    public string Checksum { get; init; } = "";

    /// <summary>供界面直接复制/展示的文本形式（序列化时随响应一起返回；不参与校验）。</summary>
    public string Text => ToText();

    public static LicenseRenewalRequest Sign(LicenseRenewalRequest request) =>
        request with { Checksum = ComputeChecksum(request) };

    public bool VerifyChecksum() =>
        string.Equals(Checksum, ComputeChecksum(this), StringComparison.OrdinalIgnoreCase);

    public static string ComputeChecksum(LicenseRenewalRequest request)
    {
        var canonical = string.Join('|',
            request.RequestId,
            request.Purpose.ToString(),
            request.SiteName ?? "",
            LicenseEvaluation.NormalizeMachineId(request.MachineId).ToUpperInvariant(),
            LicenseEvaluation.NormalizeMachineId(request.PreviousMachineId ?? "").ToUpperInvariant(),
            request.LicenseId ?? "",
            request.Customer ?? "",
            request.CurrentExpiresAt?.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "",
            request.Note ?? "",
            request.RequestedAt.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture));
        // 用量字段为追加项：旧申请（无用量或均为 0）保持原校验码不变，新申请把用量纳入校验防止运输中被改。
        if (request.Devices != 0 || request.Tags != 0)
        {
            canonical += "|" + request.Devices.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + "|" + request.Tags.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))[..16];
    }

    /// <summary>可直接粘贴到邮件/聊天窗口的文本块，与 JSON 文件内容等价。</summary>
    public string ToText()
    {
        var sb = new StringBuilder();
        sb.AppendLine("SCADA 离线续期申请");
        sb.Append("申请编号：").AppendLine(RequestId);
        sb.Append("用途：").AppendLine(PurposeText(Purpose));
        sb.Append("站点：").AppendLine(SiteName);
        sb.Append("机器码：").AppendLine(MachineId);
        if (!string.IsNullOrWhiteSpace(PreviousMachineId))
            sb.Append("原机器码：").AppendLine(PreviousMachineId);
        sb.Append("当前授权：").Append(LicenseId ?? "-").Append(" / ").Append(Customer ?? "-");
        if (CurrentExpiresAt is { } expires) sb.Append(" / 到期 ").Append(expires.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        sb.AppendLine();
        sb.Append("当前用量：设备 ").Append(Devices.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .Append(" / 测点 ").AppendLine(Tags.ToString(System.Globalization.CultureInfo.InvariantCulture));
        sb.Append("申请时间：").AppendLine(RequestedAt.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss 'UTC'", System.Globalization.CultureInfo.InvariantCulture));
        if (!string.IsNullOrWhiteSpace(Note)) sb.Append("备注：").AppendLine(Note);
        sb.Append("校验码：").AppendLine(Checksum);
        sb.AppendLine("请将本段或同内容 JSON 文件交给供应商离线签发新激活码；本申请不含私钥。");
        return sb.ToString();
    }

    public static string PurposeText(LicenseRenewalPurpose purpose) => purpose switch
    {
        LicenseRenewalPurpose.Renewal => "续期",
        LicenseRenewalPurpose.MachineReplacement => "换机（工控机更换）",
        LicenseRenewalPurpose.RecoveryDrill => "恢复演练",
        _ => purpose.ToString()
    };
}

/// <summary>到期前提示节奏、变更分类与续期申请的纯函数部分（无状态、可单测）。</summary>
public static class LicenseLifecycle
{
    public const int DefaultReminderDaysMax = 30;

    /// <summary>归一化提醒天数：正整数、去重、从大到小（最早提醒排最前）。</summary>
    public static int[] NormalizeReminderDays(IReadOnlyList<int>? reminderDays) =>
        (reminderDays ?? [])
            .Where(day => day > 0)
            .Distinct()
            .OrderByDescending(day => day)
            .ToArray();

    /// <summary>
    /// 按到期时间生成提醒节奏：到期前 N 天的时刻 = 到期时刻 - N 天，当前时间已越过该时刻即视为已到达。
    /// <paramref name="Current"/> 是离到期最近的已到达档位，<paramref name="NextDueAt"/> 是下一档的提醒时间。
    /// </summary>
    public static LicenseReminderSchedule Reminders(long expiresUnix, long nowUnix, IReadOnlyList<int>? reminderDays)
    {
        var stages = NormalizeReminderDays(reminderDays)
            .Select(days =>
            {
                var dueUnix = expiresUnix - days * 86_400L;
                return new LicenseReminderStage(days, DateTimeOffset.FromUnixTimeSeconds(dueUnix), nowUnix >= dueUnix);
            })
            .ToArray();
        var current = stages.LastOrDefault(stage => stage.Reached);
        var next = stages.FirstOrDefault(stage => !stage.Reached);
        return new LicenseReminderSchedule(stages, current, next?.DueAt);
    }

    /// <summary>
    /// 判断新激活码相对现有授权（按现有激活码解析出的载荷）的变更类型：
    /// 没有旧载荷 → 首次激活；旧授权绑定的是别的机器 → 换机；同一台机器按到期时间区分续期/缩短/重签。
    /// </summary>
    public static LicenseChangeKind ClassifyChange(LicensePayload? previous, LicensePayload next, string currentMachineId)
    {
        if (previous is null) return LicenseChangeKind.New;

        var previousMatchedCurrent = LicenseEvaluation.MatchesMachine(previous, currentMachineId);
        if (!previousMatchedCurrent && LicenseEvaluation.MatchesMachine(next, currentMachineId))
            return LicenseChangeKind.MachineReplacement;

        var previousMachine = LicenseEvaluation.NormalizeMachineId(previous.MachineId);
        var nextMachine = LicenseEvaluation.NormalizeMachineId(next.MachineId);
        if (!string.Equals(previousMachine, nextMachine, StringComparison.OrdinalIgnoreCase))
            return LicenseChangeKind.MachineReplacement;

        if (next.ExpiresAt > previous.ExpiresAt) return LicenseChangeKind.Renewal;
        if (next.ExpiresAt < previous.ExpiresAt) return LicenseChangeKind.Shortened;
        return LicenseChangeKind.Reissue;
    }
}