using Scada.Core.Entities;
using Scada.Core.Enums;

namespace Scada.Server.Quality.Validators;

/// <summary>质量检验的纯业务规则：不依赖 EF、HTTP 或最小 API。</summary>
public static class QualityInspectionRules
{
    public static string? RequireReason(string? reason)
    {
        var text = reason?.Trim() ?? "";
        if (text.Length == 0) return "必须填写修订或删除原因";
        return text.Length > 500 ? "修订或删除原因不能超过 500 字" : null;
    }

    public static QualityMatchSource ParseMatchSource(string? value) =>
        Enum.TryParse<QualityMatchSource>(value, true, out var parsed) ? parsed : QualityMatchSource.Manual;

    public static bool InTolerance(double measured, double? nominal, double? lower, double? upper)
    {
        if (nominal is null || (lower is null && upper is null)) return true;
        var min = nominal.Value + (lower ?? double.NegativeInfinity);
        var max = nominal.Value + (upper ?? double.PositiveInfinity);
        return measured >= min && measured <= max;
    }

    public static bool EvaluateItem(bool required, double? measured, double? nominal, double? lower, double? upper) =>
        measured is null ? !required : InTolerance(measured.Value, nominal, lower, upper);

    public static bool HasOutOfToleranceItem(IEnumerable<QualityInspectionItem> items) =>
        items.Any(item => !item.Passed);

    /// <summary>SN 最终状态由未结处置、报废结案和最后一次检验共同决定。</summary>
    public static string ResolveFinalStatus(
        IReadOnlyCollection<QualityDisposition> dispositions, QualityResult latestResult)
    {
        if (dispositions.Any(x => x.Status != QualityDispositionStatus.Closed)) return "Pending";
        if (dispositions.Any(x => x.Status == QualityDispositionStatus.Closed &&
                                  x.Method == QualityDispositionMethod.Scrap)) return "Rejected";
        return latestResult == QualityResult.Passed ? "Released" : "Pending";
    }
}
