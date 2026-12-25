using System.Text.RegularExpressions;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Server.Recipes.Dtos;

namespace Scada.Server.Recipes.Validators;

public static class RecipeRules
{
    public const int MaxParameters = 200;
    private static readonly Regex KeyPattern = new("^[A-Za-z][A-Za-z0-9_]{0,39}$", RegexOptions.Compiled);

    // 模板参数校验（工程包导入共用）。
    public static string? ValidateParameters(List<RecipeParameter> parameters, IReadOnlyDictionary<int, Tag> tags, int? stagingApplyTagId = null)
    {
        if (parameters is null || parameters.Count is 0 or > MaxParameters) return $"参数须为 1～{MaxParameters} 个";
        var keys = new HashSet<string>(); var tagIds = new HashSet<int>();
        for (var i = 0; i < parameters.Count; i++)
        {
            var p = parameters[i]; var label = $"第 {i + 1} 个参数";
            p.Key = p.Key?.Trim() ?? ""; p.Name = p.Name?.Trim() ?? ""; p.Unit = string.IsNullOrWhiteSpace(p.Unit) ? null : p.Unit.Trim();
            if (!KeyPattern.IsMatch(p.Key)) return $"{label}的键须以字母开头，由字母、数字、下划线组成（最多 40 个字符）";
            if (!keys.Add(p.Key)) return $"参数键 {p.Key} 重复";
            if (p.Name.Length is 0 or > 100) return $"{label}名称须为 1～100 个字符";
            if (p.Unit?.Length > 20) return $"{label}单位最多 20 个字符";
            if (!tags.TryGetValue(p.TagId, out var tag) || tag.Kind != TagKind.Physical || !tag.Writable) return $"参数 {p.Name} 的测点不存在或不可写";
            if (!tagIds.Add(p.TagId)) return $"参数 {p.Name} 的测点与其他参数重复";
            if (p.Min is double a && p.Max is double b && a > b) return $"参数 {p.Name} 的下限不能大于上限";
            if (p.Min is double mn && !double.IsFinite(mn) || p.Max is double mx && !double.IsFinite(mx)) return $"参数 {p.Name} 的上下限无效";
            if (p.DefaultValue is double d && (p.Min is double lo && d < lo || p.Max is double hi && d > hi)) return $"参数 {p.Name} 的默认值超出上下限";
        }
        var stagingCount = parameters.Count(p => p.StagingTagId is not null);
        if (stagingApplyTagId is int applyTagId)
        {
            if (stagingCount != parameters.Count) return "配置了整组生效信号时，每个参数都必须绑定暂存区测点";
            if (!tags.TryGetValue(applyTagId, out var applyTag) || applyTag.Kind != TagKind.Physical || !applyTag.Writable) return "整组生效信号测点不存在或不可写";
            if (tagIds.Contains(applyTagId)) return "整组生效信号测点不能与参数测点相同";
            var stagingTagIds = new HashSet<int>();
            foreach (var p in parameters)
            {
                if (p.StagingTagId is not int stagingTagId) continue;
                if (stagingTagId == p.TagId) return $"参数 {p.Name} 的暂存区测点不能与参数测点相同";
                if (!tags.TryGetValue(stagingTagId, out var stagingTag) || stagingTag.Kind != TagKind.Physical || !stagingTag.Writable) return $"参数 {p.Name} 的暂存区测点不存在或不可写";
                if (stagingTagId == applyTagId) return $"参数 {p.Name} 的暂存区测点不能与整组生效信号相同";
                if (!stagingTagIds.Add(stagingTagId)) return $"参数 {p.Name} 的暂存区测点与其他参数重复";
            }
        }
        else if (stagingCount > 0) return "配置了暂存区测点时必须指定整组生效信号测点";
        return null;
    }

    public static bool RequiresManualVerification(RecipeDownload download, IReadOnlyList<RecipeParameterResult> results)
    {
        var partiallyWritten = download.Status is RecipeDownloadStatus.Failed or RecipeDownloadStatus.Aborted && download.Written > 0;
        return download.Status == RecipeDownloadStatus.PartiallyApplied || partiallyWritten
            || results.Any(x => x.Status is "unknown" or "staged");
    }

    public static bool HasUnreliableReadBack(RecipeDownload download, IReadOnlyList<RecipeParameterResult> results) =>
        (download.StagingApplyTagId is not null && download.StagingApplyStatus is "failed" or "unknown")
        || results.Any(x => x.ReadBack is null && x.Status is "unknown" or "failed" or "done" or "staged");

    public static string? ValidateVerifyRequest(RecipeVerifyRequest request, RecipeDownload download, IReadOnlyList<RecipeParameterResult> results)
    {
        if (request.Result is not (RecipeVerifyResult.Matched or RecipeVerifyResult.Adjusted or RecipeVerifyResult.Unresolved or RecipeVerifyResult.Pending))
            return "请选择核对结果";
        var note = request.Note?.Trim();
        if (note?.Length > 500) return "核对说明最多 500 字";
        if (!string.IsNullOrEmpty(note)) return null;
        if (request.Result is not RecipeVerifyResult.Matched) return "请填写现场处理说明或核对依据";
        if (HasUnreliableReadBack(download, results)) return "存在没有可靠回读的参数，记录“现场一致”时必须填写核对依据";
        return null;
    }
}
