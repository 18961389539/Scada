using Scada.Core.Entities;
using Scada.Engine.Oee;
using Scada.Server.Oee.Dtos;

namespace Scada.Server.Oee.Validators;

public static class OeeRules
{
    public const long MaxRangeMs = 366 * OeeService.DayMs;
    public const string ConfirmedReasonRequired = "确认停机必须填写停机原因";

    public static string? TruncatedNote(string? s, int max = 500) => s is null ? null : s.Length <= max ? s : s[..max];

    public static string? RequireConfirmedReason(DowntimeEventRequest request)
    {
        if (!request.Confirmed) return null;
        return request.ReasonId is int id && id > 0 ? null : ConfirmedReasonRequired;
    }

    public static string? ValidateLine(ProductionLineRequest r)
    {
        if (string.IsNullOrWhiteSpace(r.Name)) return "名称不能为空";
        if (r.IdealCycleSec <= 0 && r.RatedUnitsPerHour is not > 0) return "须设置理想节拍或额定产量";
        if (r.StateFreshnessSec is < 0 or > 86400 || r.CountFreshnessSec is < 0 or > 86400)
            return "状态/计数新鲜度须为 0～86400 秒";
        if (r.CounterModulus is long modulus && (modulus < 0 || modulus == 1))
            return "计数器模须为 0 或 ≥2 的整数";
        return null;
    }

    public static string? ValidateProduct(ProductionProductRequest r)
    {
        if (string.IsNullOrWhiteSpace(r.Name)) return "名称不能为空";
        if (r.IdealCycleSec <= 0 && r.RatedUnitsPerHour is not > 0) return "须设置理想节拍或额定产量";
        return null;
    }

    public static string? ValidateShift(ProductionShiftRequest r)
    {
        if (string.IsNullOrWhiteSpace(r.Name)) return "名称不能为空";
        if (r.StartMinute is < 0 or > 1439 || r.EndMinute is < 0 or > 1439) return "班次起止分钟须为 0～1439";
        if (r.Days is < 1 or > 127) return "星期掩码无效";
        return null;
    }

    public static string? ValidateReason(DowntimeReasonRequest r) =>
        string.IsNullOrWhiteSpace(r.Code) || string.IsNullOrWhiteSpace(r.Name) ? "代码与名称不能为空" : null;

    public static string? ValidateDowntimeTime(long startTs, long? endTs) =>
        endTs is long end && end <= startTs ? "结束时间须晚于开始时间" : null;

    public static string? ValidateDowntimeQuery(long fromMs, long toMs) =>
        fromMs >= toMs || (double)toMs - fromMs > MaxRangeMs ? "请选择有效且不超过 366 天的时间范围" : null;

    public static string? ValidateCountCorrection(CountCorrectionRequest r)
    {
        if (r.PeriodTo <= r.PeriodFrom) return "结束时间须晚于开始时间";
        if (string.IsNullOrWhiteSpace(r.Reason)) return "须填写修正原因";
        if (r.ReasonCode is not null && !CorrectionReasonCodes.IsValid(r.ReasonCode))
            return $"修正原因代码不受支持：{r.ReasonCode}";
        return null;
    }

    public static string? ValidateCounterReset(long declaredTs, long now) =>
        declaredTs > now + 60_000 ? "复位声明时间不能晚于当前时间" : null;
}
