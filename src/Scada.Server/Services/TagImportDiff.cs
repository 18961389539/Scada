using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Protocols;
using Scada.Data;
using Scada.Engine.Control;
using Scada.Protocols;

namespace Scada.Server.Services;

/// <summary>
/// 导入错误/校验问题。行号与表头字段一一对应（表头为第 1 行，数据从第 2 行开始），
/// 前端可直接定位到单元格，不再只给一句带行号的文本。
/// </summary>
public sealed record ImportIssue(int Row, string Field, string Message, string? Code = null);

/// <summary>单个测点字段在导入前后的差异。MeaningChange 标记会改变数值解释的字段（地址、偏移、字节序、位号、倍率、单位、字符串长度、可写性等）。</summary>
public sealed record TagImportFieldChange(string Field, string? Before, string? After, bool MeaningChange = false, bool ReadOnlyToWritable = false);

public sealed record TagImportChange(int Row, string Device, string Name, string Action, IReadOnlyList<TagImportFieldChange> Fields);

/// <summary>设备级差异：字节序在设备上配置一次，但会改变该设备所有多字测点的解码。</summary>
public sealed record TagImportDeviceChange(int Row, string Device, string Field, string? Before, string? After);

/// <summary>量程变化对报警阈值（alarm）、配方目标（recipe）与趋势上下限（trend）的影响，只提示不自动改写。</summary>
public sealed record TagImportRangeImpact(string TagName, string Category, string Name, string Detail, double? Value = null);

/// <summary>预览样例：用固定原始值演示换算与写回结果（只读测点不写回，字符串演示 UTF-8 字节长度与截断）。</summary>
public sealed record TagImportSample(
    int Row,
    string Device,
    string Name,
    string DataType,
    string? Unit,
    string RawValue,
    string ConvertedValue,
    string WriteBack,
    bool WriteBackOk);

public static class TagImportDiff
{
    public const string FieldAddress = "地址";
    public const string FieldOffset = "偏移";
    public const string FieldByteOrder = "字节序";
    public const string FieldBitOffset = "位偏移";
    public const string FieldScale = "系数";
    public const string FieldUnit = "单位";
    public const string FieldTextLength = "文本长度(字节)";
    public const string FieldWritable = "可写";

    private const string SampleText = "中文样例";

    /// <summary>校验器使用实体属性名；导入场景一律翻译成表头列名，保证错误能落到具体单元格。</summary>
    public static string FieldForProperty(string? property) => property switch
    {
        nameof(Tag.Name) => "测点名称",
        nameof(Tag.Description) => "描述",
        nameof(Tag.Area) => "区域",
        nameof(Tag.Address) => FieldAddress,
        nameof(Tag.DbNumber) => "DB编号",
        nameof(Tag.BitOffset) => FieldBitOffset,
        nameof(Tag.NodeId) => "NodeId/地址",
        nameof(Tag.DataType) => "数据类型",
        nameof(Tag.TextLength) => FieldTextLength,
        nameof(Tag.Scale) => FieldScale,
        nameof(Tag.Offset) => FieldOffset,
        nameof(Tag.Unit) => FieldUnit,
        nameof(Tag.Writable) => FieldWritable,
        nameof(Tag.ArchiveMode) => "存储方式",
        nameof(Tag.Deadband) => "死区",
        nameof(Tag.ArchivePeriodSec) => "存储周期(秒)",
        nameof(Tag.MinValue) => "最小值",
        nameof(Tag.MaxValue) => "最大值",
        nameof(Tag.ScanRateMs) => "采集周期(ms)",
        nameof(Tag.DeviceId) => "设备名称",
        nameof(Tag.Kind) => "测点类型",
        null or "" => "测点",
        _ => property
    };

    public static string FormatNumber(double value)
    {
        if (value == 0) value = 0;
        return value.ToString("0.###############", CultureInfo.InvariantCulture);
    }

    public static string RangeText(double? min, double? max) =>
        $"{(min is double lo ? FormatNumber(lo) : "未设置")}～{(max is double hi ? FormatNumber(hi) : "未设置")}";

    private static string? Normalize(string? value) => string.IsNullOrEmpty(value) ? null : value;

    /// <summary>
    /// 生成导入差异。<paramref name="before"/> 为 null 表示新建；更新时只列出发生变化的字段。
    /// 导入指令明确要求单列的字段（地址偏移、字节序、位号、倍率、单位、字符串字节长度、只读转可写）都会各自成项。
    /// </summary>
    public static IReadOnlyList<TagImportFieldChange> Build(Tag? before, Tag after, string? byteOrderBefore, string? byteOrderAfter)
    {
        var changes = new List<TagImportFieldChange>();
        void Compare(string field, string? beforeValue, string? afterValue, bool meaningChange, bool readOnlyToWritable = false)
        {
            var b = Normalize(beforeValue);
            var a = Normalize(afterValue);
            if (before is null)
            {
                if (a is not null) changes.Add(new(field, null, a, meaningChange, readOnlyToWritable));
                return;
            }
            if (string.Equals(b, a, StringComparison.Ordinal)) return;
            changes.Add(new(field, b, a, meaningChange, readOnlyToWritable));
        }

        Compare(FieldAddress, before is null ? null : before.Address.ToString(CultureInfo.InvariantCulture), after.Address.ToString(CultureInfo.InvariantCulture), true);
        Compare(FieldOffset, before is null ? null : FormatNumber(before.Offset), FormatNumber(after.Offset), true);
        Compare(FieldByteOrder, byteOrderBefore, byteOrderAfter, true);
        Compare(FieldBitOffset, before is null ? null : before.BitOffset.ToString(CultureInfo.InvariantCulture), after.BitOffset.ToString(CultureInfo.InvariantCulture), true);
        Compare(FieldScale, before is null ? null : FormatNumber(before.Scale), FormatNumber(after.Scale), true);
        Compare(FieldUnit, before?.Unit, after.Unit, true);
        Compare(FieldTextLength, before is null ? null : before.TextLength.ToString(CultureInfo.InvariantCulture), after.TextLength.ToString(CultureInfo.InvariantCulture), true);
        Compare(FieldWritable,
            before is null ? null : before.Writable ? "是" : "否",
            after.Writable ? "是" : "否",
            true,
            before is not null && !before.Writable && after.Writable);
        Compare("描述", before?.Description, after.Description, false);
        Compare("区域", before?.Area.ToString(), after.Area.ToString(), false);
        Compare("数据类型", before?.DataType.ToString(), after.DataType.ToString(), true);
        Compare("存储方式", before?.ArchiveMode.ToString(), after.ArchiveMode.ToString(), false);
        Compare("死区", before is null ? null : FormatNumber(before.Deadband), FormatNumber(after.Deadband), false);
        Compare("存储周期(秒)", before is null ? null : before.ArchivePeriodSec.ToString(CultureInfo.InvariantCulture), after.ArchivePeriodSec.ToString(CultureInfo.InvariantCulture), false);
        Compare("最小值", before?.MinValue is double bMin ? FormatNumber(bMin) : null, after.MinValue is double aMin ? FormatNumber(aMin) : null, false);
        Compare("最大值", before?.MaxValue is double bMax ? FormatNumber(bMax) : null, after.MaxValue is double aMax ? FormatNumber(aMax) : null, false);
        Compare("DB编号", before is null ? null : before.DbNumber.ToString(CultureInfo.InvariantCulture), after.DbNumber.ToString(CultureInfo.InvariantCulture), false);
        Compare("NodeId/地址", before?.NodeId, after.NodeId, false);
        Compare("采集周期(ms)", before?.ScanRateMs?.ToString(CultureInfo.InvariantCulture), after.ScanRateMs?.ToString(CultureInfo.InvariantCulture), false);
        return changes;
    }

    /// <summary>
    /// 用固定样例演示原始值、换算值与写回结果：数值型取原始值 100、开关量取 1、字符串取“中文样例”（UTF-8 12 字节）。
    /// 写回走与运行期相同的 CommandValuePolicy + RegisterValueCodec，因此只读、超量程、反算非整数与文本超长都会在预览里暴露。
    /// </summary>
    public static TagImportSample Sample(int row, Device device, Tag tag)
    {
        if (tag.DataType == TagDataType.String)
        {
            var needBytes = Encoding.UTF8.GetByteCount(SampleText);
            var raw = $"{SampleText}（{needBytes} 字节）";
            string writeBack;
            bool ok;
            if (!tag.Writable)
            {
                writeBack = "只读，不写回";
                ok = false;
            }
            else if (tag.TextLength <= 0)
            {
                writeBack = "写回失败：文本长度未设置";
                ok = false;
            }
            else
            {
                var encoded = RegisterValueCodec.EncodeString(SampleText, tag.TextLength);
                var stored = RegisterValueCodec.DecodeString(encoded, 0, tag.TextLength);
                var storedBytes = Encoding.UTF8.GetByteCount(stored);
                if (needBytes <= tag.TextLength)
                {
                    writeBack = $"写回 {needBytes} 字节，完整写入（上限 {tag.TextLength} 字节）";
                    ok = true;
                }
                else
                {
                    writeBack = $"写回 {storedBytes} 字节“{stored}”，样例超长被截断（上限 {tag.TextLength} 字节）";
                    ok = false;
                }
            }
            return new(row, device.Name, tag.Name, tag.DataType.ToString(), tag.Unit, raw, SampleText, writeBack, ok);
        }

        var rawSample = tag.DataType == TagDataType.Bool ? 1d : 100d;
        var engineering = tag.DataType == TagDataType.Bool ? rawSample : rawSample * tag.Scale + tag.Offset;
        var rawText = FormatNumber(rawSample);
        var convertedText = FormatNumber(engineering);
        string result;
        bool writeBackOk;
        if (!tag.Writable)
        {
            result = "只读，不写回";
            writeBackOk = false;
        }
        else if (tag.DataType == TagDataType.Bool)
        {
            var bytes = RegisterValueCodec.EncodeRegister(rawSample, TagDataType.Bool, device.ByteOrder);
            result = $"写回原始值 {rawText}（{device.ByteOrder}：{Convert.ToHexString(bytes)}）";
            writeBackOk = true;
        }
        else if (!CommandValuePolicy.TryGetRawValue(tag, engineering, out var rawBack, out var error))
        {
            result = $"写回失败：{error}";
            writeBackOk = false;
        }
        else
        {
            var bytes = new byte[RegisterValueCodec.ByteCount(tag.DataType)];
            if (!RegisterValueCodec.TryEncodeRegister(rawBack, tag.DataType, device.ByteOrder, bytes, out var encodeError))
            {
                result = $"写回失败：{encodeError}";
                writeBackOk = false;
            }
            else
            {
                result = $"写回原始值 {FormatNumber(rawBack)}（{device.ByteOrder}：{Convert.ToHexString(bytes)}）";
                writeBackOk = true;
            }
        }
        return new(row, device.Name, tag.Name, tag.DataType.ToString(), tag.Unit, rawText, convertedText, result, writeBackOk);
    }
}

/// <summary>
/// 量程变化的影响分析：报警阈值、配方目标（模板上下限/默认值、各配方版本目标值）与趋势上下限
/// （测点量程推导的趋势纵轴、画面趋势图目标线、仪表/控件显示上下限）是否被新量程甩在外面。
/// 只计算影响供预览确认，不自动改动任何引用配置。
/// </summary>
public static class TagRangeImpactAnalyzer
{
    private const int MaxImpacts = 200;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static async Task<IReadOnlyList<TagImportRangeImpact>> AnalyzeAsync(
        ConfigDbContext db, IReadOnlyList<(Tag Before, Tag After)> changes, CancellationToken ct)
    {
        var impacts = new List<TagImportRangeImpact>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var truncated = false;
        void Record(string tagName, string category, string name, string detail, double? value = null)
        {
            if (truncated) return;
            if (!seen.Add($"{tagName}|{category}|{name}|{detail}")) return;
            if (impacts.Count >= MaxImpacts) { truncated = true; return; }
            impacts.Add(new(tagName, category, name, detail, value));
        }

        var ranged = changes
            .Where(c => c.After.DataType != TagDataType.String)
            .Where(c => c.Before.MinValue != c.After.MinValue || c.Before.MaxValue != c.After.MaxValue)
            .ToList();
        if (ranged.Count == 0) return impacts;

        var ids = ranged.Select(c => c.After.Id).Where(id => id > 0).Distinct().ToList();
        var rules = ids.Count == 0
            ? []
            : await db.AlarmRules.AsNoTracking().Where(r => ids.Contains(r.TagId)).ToListAsync(ct);
        var templates = await db.RecipeTemplates.AsNoTracking().ToListAsync(ct);
        var recipes = await db.Recipes.AsNoTracking().ToListAsync(ct);
        var recipeIds = recipes.Select(r => r.Id).ToList();
        var versions = recipeIds.Count == 0
            ? []
            : await db.RecipeVersions.AsNoTracking().Where(v => recipeIds.Contains(v.RecipeId)).ToListAsync(ct);
        var screens = await db.ProcessScreens.AsNoTracking().ToListAsync(ct);
        var templatesInLibrary = await db.HmiLibrary.AsNoTracking().Where(x => x.Kind == "template").ToListAsync(ct);

        foreach (var (before, after) in ranged)
        {
            var oldRange = TagImportDiff.RangeText(before.MinValue, before.MaxValue);
            var newRange = TagImportDiff.RangeText(after.MinValue, after.MaxValue);
            // 趋势纵轴上下限由测点量程推导：量程变化本身即趋势上下限变化。
            Record(after.Name, "trend", "趋势上下限", $"趋势上下限 {oldRange} → {newRange}");

            foreach (var rule in rules.Where(r => r.TagId == after.Id))
            {
                if (rule.Type is not (AlarmRuleType.High or AlarmRuleType.HighHigh or AlarmRuleType.Low or AlarmRuleType.LowLow)) continue;
                if (!OutOfRange(rule.Threshold, after)) continue;
                var ruleName = string.IsNullOrWhiteSpace(rule.Message)
                    ? $"报警规则 #{rule.Id}（{rule.Type}·{rule.Level}）"
                    : $"报警规则 #{rule.Id}（{rule.Type}·{rule.Level}）「{rule.Message}」";
                Record(after.Name, "alarm", ruleName, $"报警阈值 {TagImportDiff.FormatNumber(rule.Threshold)} 超出新量程 {newRange}", rule.Threshold);
            }

            foreach (var template in templates)
            {
                List<RecipeParameter> parameters;
                try { parameters = RecipeService.Parameters(template); }
                catch (JsonException) { continue; }
                var bound = parameters.Where(p => p.TagId == after.Id).ToList();
                if (bound.Count == 0) continue;
                foreach (var parameter in bound)
                {
                    if (OutOfRange(parameter.Min, after) || OutOfRange(parameter.Max, after))
                        Record(after.Name, "recipe", $"配方模板「{template.Name}」参数「{parameter.Name}」",
                            $"模板上下限 {TagImportDiff.RangeText(parameter.Min, parameter.Max)} 超出新量程 {newRange}");
                    if (parameter.DefaultValue is double defaultTarget && OutOfRange(defaultTarget, after))
                        Record(after.Name, "recipe", $"配方模板「{template.Name}」参数「{parameter.Name}」",
                            $"默认目标 {TagImportDiff.FormatNumber(defaultTarget)} 超出新量程 {newRange}", defaultTarget);
                }
                var templateRecipes = recipes.Where(r => r.TemplateId == template.Id).ToDictionary(r => r.Id);
                if (templateRecipes.Count == 0) continue;
                foreach (var version in versions.Where(v => templateRecipes.ContainsKey(v.RecipeId)))
                {
                    List<RecipeParameter> versionParameters;
                    List<RecipeValue> values;
                    try
                    {
                        versionParameters = RecipeService.Parameters(version, template);
                        values = RecipeService.Values(version);
                    }
                    catch (JsonException) { continue; }
                    var parameterByKey = versionParameters
                        .Where(p => !string.IsNullOrEmpty(p.Key))
                        .GroupBy(p => p.Key, StringComparer.Ordinal)
                        .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
                    foreach (var value in values)
                    {
                        if (!parameterByKey.TryGetValue(value.Key, out var parameter) || parameter.TagId != after.Id) continue;
                        if (!OutOfRange(value.Value, after)) continue;
                        Record(after.Name, "recipe", $"配方「{templateRecipes[version.RecipeId].Name}」v{version.Version}",
                            $"目标值 {TagImportDiff.FormatNumber(value.Value)}（{parameter.Name}）超出新量程 {newRange}", value.Value);
                    }
                }
            }

            foreach (var (screenName, documentJson) in EnumerateScreens(screens, templatesInLibrary))
            {
                var document = ParseDocument(documentJson);
                if (document?.Nodes is not { Count: > 0 } nodes) continue;
                foreach (var node in nodes)
                {
                    var referencesTag = node.TagId == after.Id || (node.Tags?.Contains(after.Id) ?? false);
                    if (!referencesTag) continue;
                    if (node.ChartOptions?.TargetLines is { } lines)
                    {
                        foreach (var line in lines.Where(line => OutOfRange(line.Value, after)))
                        {
                            var label = string.IsNullOrWhiteSpace(line.Label) ? "" : $"（{line.Label}）";
                            Record(after.Name, "trend", $"画面「{screenName}」图元 {node.Id}",
                                $"趋势目标线 {TagImportDiff.FormatNumber(line.Value)}{label} 超出新量程 {newRange}", line.Value);
                        }
                    }
                    if (node.Type is "gauge" or "dial" or "slider" or "spinner" or "input"
                        && ((after.MinValue is double newMin && node.Min > newMin) || (after.MaxValue is double newMax && node.Max < newMax)))
                    {
                        Record(after.Name, "trend", $"画面「{screenName}」图元 {node.Id}",
                            $"显示上下限 {TagImportDiff.FormatNumber(node.Min)}～{TagImportDiff.FormatNumber(node.Max)} 未覆盖新量程 {newRange}");
                    }
                }
            }
        }
        return impacts;
    }

    private static bool OutOfRange(double? value, Tag tag) =>
        value is double v && ((tag.MinValue is double min && v < min) || (tag.MaxValue is double max && v > max));

    private static IEnumerable<(string Name, string Json)> EnumerateScreens(IEnumerable<ProcessScreen> screens, IEnumerable<HmiLibraryItem> templates)
    {
        foreach (var screen in screens)
        {
            if (!string.IsNullOrWhiteSpace(screen.DraftJson)) yield return (screen.Name, screen.DraftJson);
            if (!string.IsNullOrWhiteSpace(screen.PublishedJson)) yield return (screen.PublishedName ?? screen.Name, screen.PublishedJson);
        }
        foreach (var template in templates)
        {
            if (!string.IsNullOrWhiteSpace(template.DocumentJson)) yield return ($"模板 {template.Name}", template.DocumentJson);
        }
    }

    private static ScreenDocument? ParseDocument(string json)
    {
        try { return JsonSerializer.Deserialize<ScreenDocument>(json, Json); }
        catch (JsonException) { return null; }
    }
}