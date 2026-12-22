using Scada.Core.Models;

namespace Scada.Engine.Control;

// 控制条件数据校验的拒绝类别。
public enum ControlConditionFailure
{
    None = 0,
    TagMissing,
    NoValue,
    QualityBad,
    QualityUncertain,
    QualityUnavailable,
    Stale,
    FutureTimestamp,
    Simulated,
    NonFinite
}

// 一条控制条件引用测点的校验结果。Ok=false 时 Reason 包含测点名称、数据时间、有效期/超时与拒绝原因，
// 可直接用于操作界面拒绝提示、顺控步骤说明和操作审计日志。
public sealed record ControlConditionResult(
    bool Ok,
    int TagId,
    string? TagName,
    double? Value,
    long? DataTs,
    long? StaleAfterMs,
    string? Reason,
    ControlConditionFailure Failure = ControlConditionFailure.None)
{
    // 供 ControlRefusal.Code 拼接的稳定短码（不含领域前缀）。
    public string Code => Failure switch
    {
        ControlConditionFailure.TagMissing => "missing",
        ControlConditionFailure.NoValue => "novalue",
        ControlConditionFailure.QualityBad or ControlConditionFailure.QualityUncertain or ControlConditionFailure.QualityUnavailable => "quality",
        ControlConditionFailure.Stale => "stale",
        ControlConditionFailure.FutureTimestamp => "future",
        ControlConditionFailure.Simulated => "simulated",
        ControlConditionFailure.NonFinite => "nonfinite",
        _ => "condition"
    };

    public static ControlConditionResult Pass(int tagId, string tagName, TagValue value, long staleAfterMs) =>
        new(true, tagId, tagName, value.Value, value.Ts, staleAfterMs, null);

    public static ControlConditionResult Reject(int tagId, string? tagName, ControlConditionFailure failure, string reason,
        double? value = null, long? dataTs = null, long? staleAfterMs = null) =>
        new(false, tagId, tagName, value, dataTs, staleAfterMs, reason, failure);
}