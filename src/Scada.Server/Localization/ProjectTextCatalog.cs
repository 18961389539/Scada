using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Scada.Server.Projects;

namespace Scada.Server.Localization;

/// <summary>文本目录条目：以稳定 ID（分区+对象键+字段路径的哈希）和字段路径定位，源文变化可被导入校验发现。</summary>
public sealed record ProjectTextEntry(
    string TextId, string Section, string SectionLabel, string ObjectKey, string FieldPath, string SourceText, bool Critical);

public sealed record ProjectTextCatalogSummary(
    int Total, int Sections, int Critical, IReadOnlyDictionary<string, int> BySection);

public sealed record ProjectTextCatalogResult(
    IReadOnlyList<ProjectTextEntry> Entries, ProjectTextCatalogSummary Summary, string CatalogSha256);

/// <summary>文本资源条目：目录快照 + 译文 + 审核状态；未译时运行时回退源文。</summary>
public sealed record ProjectTextResourceEntry(
    string TextId, string Section, string ObjectKey, string FieldPath, string SourceText, string Translation, bool Critical, bool Reviewed);

/// <summary>
/// 项目文本目录提取：只提取面向用户显示的文案（画面文本、按钮/标签、报警信息/原因/处置、配方说明与参数名），
/// 排除自然键、地址、表达式、脚本、单位与协议/样式等技术字段；同一工程包重复提取结果与顺序一致。
/// </summary>
public static class ProjectTextCatalog
{
    /// <summary>可直接作为界面文案的字段名白名单。</summary>
    public static readonly HashSet<string> TextFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "text", "title", "label", "subtitle", "tooltip", "placeholder", "hint", "caption", "header", "footer", "description", "message", "legend"
    };

    /// <summary>显式排除字段：自然键、地址、表达式/脚本、单位、协议与配色样式字段，即使出现在嵌套节点也不提取。</summary>
    public static readonly HashSet<string> ExcludedFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "key", "name", "id", "address", "host", "port", "stationNumber", "expression", "script", "publishedScript",
        "permitExpression", "feedbackExpression", "confirmExpression", "unit", "protocol", "dataType", "area", "color",
        "activeColor", "background", "fontFamily", "type", "tagRef", "deviceRef", "areaRef", "folderRef", "screenRef",
        "screenRefs", "tagRefs", "action", "keyId", "machineId", "serialNumber", "closure", "code", "document", "svg"
    };

    private static readonly Regex PlaceholderPattern = new(@"\{\{[^{}]+\}\}|\{[A-Za-z0-9_]+\}", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex OnlyPlaceholders = new(@"^(\s*\{\{[^{}]+\}\}\s*)+$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static ProjectTextCatalogResult Build(ProjectPackage package)
    {
        var entries = new List<ProjectTextEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var section in ProjectFormat.Sections)
        {
            var label = ProjectFormat.SectionLabels.GetValueOrDefault(section, section);
            foreach (var item in package.Section(section).OrderBy(x => x.Key, StringComparer.Ordinal))
            {
                foreach (var (path, text, critical) in Extract(section, item.Data))
                {
                    if (!seen.Add(section + "\u001f" + item.Key + "\u001f" + path)) continue;
                    entries.Add(new ProjectTextEntry(TextId(section, item.Key, path), section, label, item.Key, path, text, critical));
                }
            }
        }
        var bySection = entries.GroupBy(x => x.Section, StringComparer.Ordinal)
            .OrderBy(x => x.Key, StringComparer.Ordinal).ToDictionary(x => x.Key, x => x.Count(), StringComparer.Ordinal);
        var summary = new ProjectTextCatalogSummary(entries.Count, bySection.Count, entries.Count(x => x.Critical), bySection);
        var builder = new StringBuilder();
        foreach (var entry in entries)
            builder.Append(entry.TextId).Append('\u001f').Append(entry.Critical ? '1' : '0').Append('\u001f').Append(entry.SourceText).Append('\n');
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()))).ToLowerInvariant();
        return new ProjectTextCatalogResult(entries, summary, hash);
    }

    public static string TextId(string section, string objectKey, string fieldPath)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{section}\u001f{objectKey}\u001f{fieldPath}"));
        return "T-" + Convert.ToHexString(hash)[..16];
    }

    private static IEnumerable<(string Path, string Text, bool Critical)> Extract(string section, JsonObject data)
    {
        if (section == "alarmRules")
        {
            var critical = IsCriticalAlarm(data);
            foreach (var field in new[] { "message", "cause", "action" })
                if (data[field] is JsonValue value && value.TryGetValue<string>(out var text) && IsTranslatable(text))
                    yield return (field, text, critical);
            yield break;
        }
        if (section == "recipeTemplates")
        {
            if (data["description"] is JsonValue description && description.TryGetValue<string>(out var descText) && IsTranslatable(descText))
                yield return ("description", descText, false);
            if (data["parameters"] is JsonArray parameters)
            {
                for (var i = 0; i < parameters.Count; i++)
                    if (parameters[i] is JsonObject parameter && parameter["name"] is JsonValue pname && pname.TryGetValue<string>(out var paramText) && IsTranslatable(paramText))
                        yield return ($"parameters[{i}].name", paramText, false);
            }
            if (data["recipes"] is JsonArray recipes)
            {
                for (var i = 0; i < recipes.Count; i++)
                {
                    if (recipes[i] is not JsonObject recipe) continue;
                    if (recipe["description"] is JsonValue rdesc && rdesc.TryGetValue<string>(out var recipeText) && IsTranslatable(recipeText))
                        yield return ($"recipes[{i}].description", recipeText, false);
                }
            }
            yield break;
        }
        foreach (var found in Walk(data, "")) yield return (found.Path, found.Text, false);
    }

    private static IEnumerable<(string Path, string Text)> Walk(JsonNode? node, string path)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var pair in obj)
                {
                    var childPath = path.Length == 0 ? pair.Key : $"{path}.{pair.Key}";
                    if (ExcludedFields.Contains(pair.Key))
                    {
                        // name 在配方参数等显示字段中由专门逻辑处理；其他对象名称/键/技术字段一律不进目录。
                        continue;
                    }
                    if (TextFields.Contains(pair.Key))
                    {
                        if (pair.Value is JsonValue value && value.TryGetValue<string>(out var text) && IsTranslatable(text))
                            yield return (childPath, text);
                        continue;
                    }
                    foreach (var child in Walk(pair.Value, childPath)) yield return child;
                }
                break;
            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                    foreach (var child in Walk(array[i], $"{path}[{i}]")) yield return child;
                break;
        }
    }

    private static bool IsCriticalAlarm(JsonObject data)
    {
        static string Read(JsonObject obj, string field) =>
            obj[field] is JsonValue value ? (value.TryGetValue<string>(out var text) ? text : value.ToJsonString()) : "";
        var level = Read(data, "level");
        var category = Read(data, "category");
        var consequence = Read(data, "consequence");
        return level.Equals("Critical", StringComparison.OrdinalIgnoreCase)
            || category.Equals("Safety", StringComparison.OrdinalIgnoreCase)
            || consequence.Equals("Severe", StringComparison.OrdinalIgnoreCase)
            || consequence.Equals("Safety", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsTranslatable(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (OnlyPlaceholders.IsMatch(text)) return false;
        // 纯数字/符号（如仅 "0"、"-"）不进入目录；带字母或中文的文本才需要翻译。
        return text.Any(char.IsLetter);
    }

    public static IReadOnlyList<string> Placeholders(string text)
    {
        if (string.IsNullOrEmpty(text)) return [];
        return PlaceholderPattern.Matches(text).Select(m => m.Value).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToList();
    }

    /// <summary>公式型译文：首字符为 = + - @ 的文本在电子表格中可能被当公式执行，导入时拒绝。</summary>
    public static bool IsFormulaLike(string? translation)
    {
        var text = (translation ?? "").TrimStart();
        if (text.Length == 0) return false;
        return text[0] is '=' or '+' or '-' or '@' or '\t' or '\r';
    }

    public static string Resolve(string? translation, string sourceText) =>
        string.IsNullOrWhiteSpace(translation) ? sourceText : translation;
}
