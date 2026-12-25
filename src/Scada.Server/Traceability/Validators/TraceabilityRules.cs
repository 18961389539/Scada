using Scada.Core.Enums;
using Scada.Engine.Traceability;
using Scada.Server.Traceability.Dtos;

namespace Scada.Server.Traceability.Validators;

public static class TraceabilityRules
{
    public static string? ValidateManual(TraceabilityManualRecordRequest request)
    {
        var sn = request.Sn?.Trim() ?? "";
        if (sn.Length is < 1 or > 200) return "SN 长度须为 1～200 个字符。";
        try
        {
            TraceabilityCapture.NormalizeTextSn(request.Sn);
            TraceabilityCapture.NormalizeCycleNo(request.CycleNo);
        }
        catch (InvalidOperationException ex) { return ex.Message; }
        if (request.Reason is null || request.Reason.Trim().Length is < 1 or > 500) return "补录原因必填，且不超过 500 个字符。";
        if (request.Source is not ("Manual" or "Import" or "DeviceRecovery")) return "补录来源无效。";
        if (!Enum.IsDefined(request.Outcome)) return "补录判定结果无效。";
        if (request.Values is null || request.Values.Count is < 1 or > 64) return "补录至少需要 1～64 个采集值。";
        if (request.Values.Any(value => value is null || string.IsNullOrWhiteSpace(value.Name) || value.Name.Length > 100
            || value.TagId <= 0 || !double.IsFinite(value.Value))) return "补录采集值无效。";
        return request.Ts <= 0 ? "补录时间无效。" : null;
    }
}
