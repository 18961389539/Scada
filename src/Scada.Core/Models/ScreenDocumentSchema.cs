using System.Reflection;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Scada.Core.Models;

/// <summary>画面配置的当前结构版本与内嵌 JSON Schema。</summary>
public static class ScreenDocumentSchema
{
    public const int CurrentVersion = 1;
    public const int LegacyVersion = 0;
    public const string MediaType = "application/schema+json";
    public const string ResourceName = "Scada.Core.screen-document.schema.json";

    private static readonly Lazy<string> SchemaJson = new(() =>
    {
        using var stream = typeof(ScreenDocumentSchema).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Missing embedded screen schema: {ResourceName}");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }, LazyThreadSafetyMode.ExecutionAndPublication);

    public static string Json => SchemaJson.Value;
}

/// <summary>一次自动迁移的结果；Steps 用于审计，不改变调用方传入的原始版本。</summary>
public sealed record ScreenDocumentMigration(int FromVersion, int ToVersion, IReadOnlyList<string> Steps)
{
    public bool Changed => FromVersion != ToVersion || Steps.Count > 0;

    public static ScreenDocumentMigration None(int version = ScreenDocumentSchema.CurrentVersion) =>
        new(version, version, []);
}

/// <summary>
/// HMI 画面 JSON 的统一读写与自动迁移入口。
/// 当前版本为 v1；缺失 schemaVersion 或 schemaVersion=0 的历史配置按 v0 处理，
/// 自动补齐画布、图元和动作默认值后升级到 v1。高于当前版本的配置拒绝加载/发布，避免静默丢字段。
/// </summary>
public static class ScreenDocumentCodec
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// 解析并自动迁移画面 JSON。requireNodes=true 用于发布等强校验入口：
    /// 会对迁移后的 v1 文档执行内嵌 JSON Schema 校验，并以 JSON 路径定位缺失/类型错误；
    /// requireNodes=false 保留读取兼容性，允许历史 v1 最小文档由模型默认值补齐后继续读取。
    /// </summary>
    public static bool TryParse(
        string? json,
        bool requireNodes,
        [NotNullWhen(true)] out ScreenDocument? document,
        out ScreenDocumentMigration migration,
        out string? error)
    {
        document = null;
        migration = ScreenDocumentMigration.None();
        error = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            error = "画面内容不能为空";
            return false;
        }

        JsonObject root;
        try
        {
            root = JsonNode.Parse(json) as JsonObject ?? throw new JsonException("画面文档必须是 JSON 对象");
        }
        catch (JsonException ex)
        {
            error = "画面内容无法解析: " + ex.Message;
            return false;
        }

        if (!TryReadVersion(root, out var version, out var versionError))
        {
            error = versionError;
            return false;
        }
        if (version > ScreenDocumentSchema.CurrentVersion)
        {
            error = $"画面格式版本 {version} 高于当前支持版本 {ScreenDocumentSchema.CurrentVersion}";
            return false;
        }

        var steps = new List<string>();
        if (version == ScreenDocumentSchema.LegacyVersion)
        {
            if (!MigrateLegacyJson(root, requireNodes, steps, out error))
                return false;
            migration = new ScreenDocumentMigration(version, ScreenDocumentSchema.CurrentVersion, steps);
            json = root.ToJsonString(Json);
        }
        else
        {
            migration = ScreenDocumentMigration.None(version);
        }

        // 发布路径（requireNodes=true）在迁移后执行内嵌 JSON Schema 严格校验：必填属性、类型、范围、枚举和
        // 嵌套结构都在反序列化前检查，错误信息带 JSON 路径（例如 $.nodes[0].color），便于精确定位。
        // 读取/统计路径保持向后兼容：历史已发布文档或项目包中的最小结构由 C# 默认值补齐，不因新增 Schema 约束而失效。
        if (requireNodes)
        {
            var violations = ScreenDocumentSchemaValidator.Validate(root);
            if (violations.Count > 0)
            {
                error = FormatSchemaViolations(violations);
                return false;
            }
        }

        try
        {
            document = JsonSerializer.Deserialize<ScreenDocument>(json!, Json);
        }
        catch (JsonException ex)
        {
            error = "画面内容无法解析: " + ex.Message;
            return false;
        }
        if (document is null)
        {
            error = "画面内容不能为空";
            return false;
        }
        return true;
    }

    public static ScreenDocument Parse(string? json, bool requireNodes = false)
    {
        if (!TryParse(json, requireNodes, out var document, out _, out var error))
            throw new JsonException(error);
        return document!;
    }

    /// <summary>对已反序列化的草稿做迁移；v1 与更高版本保持不变由验证器判定。</summary>
    public static ScreenDocumentMigration Migrate(ScreenDocument document)
    {
        if (document.SchemaVersion != ScreenDocumentSchema.LegacyVersion)
            return ScreenDocumentMigration.None(document.SchemaVersion);

        var steps = new List<string>();
        document.SchemaVersion = ScreenDocumentSchema.CurrentVersion;
        steps.Add("v0→v1：补齐 schemaVersion=1");
        if (!double.IsFinite(document.Width) || document.Width <= 0) document.Width = 1200;
        if (!double.IsFinite(document.Height) || document.Height <= 0) document.Height = 720;
        if (string.IsNullOrWhiteSpace(document.Background)) document.Background = "#101b2d";
        document.Nodes ??= [];
        steps.Add("v0→v1：补齐画布默认值");
        var filled = 0;
        for (var index = 0; index < document.Nodes.Count; index++)
        {
            var node = document.Nodes[index];
            if (node is null)
            {
                document.Nodes[index] = new ScreenNode { Id = $"node_{index + 1}" };
                filled++;
                continue;
            }
            if (MigrateLegacyNode(node)) filled++;
        }
        if (filled > 0)
            steps.Add($"v0→v1：补齐 {filled} 个图元的默认字段");
        return new ScreenDocumentMigration(ScreenDocumentSchema.LegacyVersion, ScreenDocumentSchema.CurrentVersion, steps);
    }

    public static string Serialize(ScreenDocument document) => JsonSerializer.Serialize(document, Json);

    private static bool TryReadVersion(JsonObject root, out int version, out string? error)
    {
        version = ScreenDocumentSchema.LegacyVersion;
        error = null;
        if (!TryProperty(root, "schemaVersion", out var node) || node is null)
            return true;
        if (node is not JsonValue value || !value.TryGetValue<int>(out version))
        {
            error = "schemaVersion 必须为整数";
            return false;
        }
        if (version < 0)
        {
            error = "schemaVersion 不能为负数";
            return false;
        }
        return true;
    }

    private static bool MigrateLegacyJson(JsonObject root, bool requireNodes, List<string> steps, out string? error)
    {
        error = null;
        // 显式 v0 配置也必须升级版本号，不能只处理缺少版本号的旧文档。
        SetProperty(root, "schemaVersion", 1);
        steps.Add("v0→v1：补齐 schemaVersion=1");
        SetIfMissing(root, "width", 1200d);
        SetIfMissing(root, "height", 720d);
        SetIfMissing(root, "background", "#101b2d");
        steps.Add("v0→v1：补齐画布默认值");

        if (!TryProperty(root, "nodes", out var nodesNode) || nodesNode is null)
        {
            if (requireNodes)
            {
                error = "画面内容缺少 nodes 数组";
                return false;
            }
            root["nodes"] = new JsonArray();
            steps.Add("v0→v1：创建空图元列表");
            return true;
        }
        if (nodesNode is not JsonArray nodes)
        {
            error = "nodes 必须为数组";
            return false;
        }
        var filled = 0;
        for (var index = 0; index < nodes.Count; index++)
        {
            if (nodes[index] is not JsonObject node)
            {
                error = $"nodes[{index}] 必须为对象";
                return false;
            }
            if (MigrateLegacyNode(node)) filled++;
        }
        if (filled > 0)
            steps.Add($"v0→v1：补齐 {filled} 个图元的默认字段");
        return true;
    }

    private static bool MigrateLegacyNode(JsonObject node)
    {
        var before = node.ToJsonString();
        SetIfMissing(node, "id", $"node_{Guid.NewGuid():N}"[..12]);
        SetIfMissing(node, "type", "text");
        SetIfMissing(node, "x", 0d);
        SetIfMissing(node, "y", 0d);
        SetIfMissing(node, "width", 120d);
        SetIfMissing(node, "height", 80d);
        SetIfMissing(node, "rotation", 0d);
        SetIfMissing(node, "text", "");
        SetIfMissing(node, "color", "#7394b8");
        SetIfMissing(node, "activeColor", "#34d399");
        SetIfMissing(node, "unit", "");
        SetIfMissing(node, "decimals", 1);
        SetIfMissing(node, "min", 0d);
        SetIfMissing(node, "max", 100d);
        SetIfMissing(node, "activeThreshold", 0.5d);
        // v1 Schema 要求该属性存在（可为 null），历史配置未写出时显式补 null。
        SetIfMissing(node, "tagId", null);
        if (!TryProperty(node, "action", out var actionNode) || actionNode is null)
        {
            node["action"] = new JsonObject
            {
                ["type"] = "none",
                ["screenId"] = null,
                ["tagId"] = null,
                ["value"] = 0d
            };
        }
        else if (actionNode is JsonObject action)
        {
            SetIfMissing(action, "type", "none");
            SetIfMissing(action, "screenId", null);
            SetIfMissing(action, "tagId", null);
            SetIfMissing(action, "value", 0d);
        }
        return before != node.ToJsonString();
    }

    private static string FormatSchemaViolations(IReadOnlyList<ScreenSchemaViolation> violations)
    {
        const int displayLimit = 6;
        var text = string.Join("；", violations.Take(displayLimit).Select(item => $"{item.Path}：{item.Message}"));
        return violations.Count > displayLimit ? $"{text}；另有 {violations.Count - displayLimit} 项" : text;
    }

    private static bool MigrateLegacyNode(ScreenNode node)
    {
        var before = JsonSerializer.Serialize(node, Json);
        if (string.IsNullOrWhiteSpace(node.Id)) node.Id = $"node_{Guid.NewGuid():N}"[..12];
        if (string.IsNullOrWhiteSpace(node.Type)) node.Type = "text";
        if (string.IsNullOrEmpty(node.Text)) node.Text = "";
        if (string.IsNullOrWhiteSpace(node.Color)) node.Color = "#7394b8";
        if (string.IsNullOrWhiteSpace(node.ActiveColor)) node.ActiveColor = "#34d399";
        node.Unit ??= "";
        if (!double.IsFinite(node.Width) || node.Width <= 0) node.Width = 120;
        if (!double.IsFinite(node.Height) || node.Height <= 0) node.Height = 80;
        if (!double.IsFinite(node.Decimals)) node.Decimals = 1;
        if (!double.IsFinite(node.Min)) node.Min = 0;
        if (!double.IsFinite(node.Max) || node.Max <= node.Min) node.Max = 100;
        if (!double.IsFinite(node.ActiveThreshold)) node.ActiveThreshold = 0.5;
        node.Action ??= new ScreenAction();
        if (string.IsNullOrWhiteSpace(node.Action.Type)) node.Action.Type = "none";
        return before != JsonSerializer.Serialize(node, Json);
    }

    private static void SetIfMissing(JsonObject obj, string name, object? value)
    {
        if (TryProperty(obj, name, out var existing) && existing is not null) return;
        SetProperty(obj, name, value);
    }

    private static void SetProperty(JsonObject obj, string name, object? value)
    {
        var key = obj.Select(pair => pair.Key)
            .FirstOrDefault(existing => string.Equals(existing, name, StringComparison.OrdinalIgnoreCase)) ?? name;
        obj[key] = value is null ? null : JsonSerializer.SerializeToNode(value, Json);
    }

    private static bool TryProperty(JsonObject obj, string name, out JsonNode? value)
    {
        foreach (var pair in obj)
        {
            if (!string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase)) continue;
            value = pair.Value;
            return true;
        }
        value = null;
        return false;
    }
}

/// <summary>对象模板 JSON 的自动迁移入口；内嵌面板复用画面文档迁移。</summary>
public static class ObjectTemplateCodec
{
    public static ObjectTemplateDocument Parse(string? json)
    {
        if (!TryParse(json, out var document, out _, out var error))
            throw new JsonException(error);
        return document!;
    }

    public static bool TryParse(
        string? json,
        [NotNullWhen(true)] out ObjectTemplateDocument? document,
        out ScreenDocumentMigration migration,
        out string? error)
    {
        document = null;
        migration = ScreenDocumentMigration.None();
        error = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            error = "模板内容不能为空";
            return false;
        }
        var version = 0;
        try
        {
            var node = JsonNode.Parse(json) as JsonObject ?? throw new JsonException("模板文档必须是 JSON 对象");
            foreach (var pair in node)
            {
                if (!string.Equals(pair.Key, "schemaVersion", StringComparison.OrdinalIgnoreCase)) continue;
                if (pair.Value is null) break;
                if (pair.Value is not JsonValue raw || !raw.TryGetValue<int>(out version))
                {
                    error = "schemaVersion 必须为整数";
                    return false;
                }
                break;
            }
            if (version > ScreenDocumentSchema.CurrentVersion)
            {
                error = $"模板格式版本 {version} 高于当前支持版本 {ScreenDocumentSchema.CurrentVersion}";
                return false;
            }
            if (version < 0)
            {
                error = "schemaVersion 不能为负数";
                return false;
            }
            document = ObjectTemplateJson.Read<ObjectTemplateDocument>(json);
        }
        catch (JsonException ex)
        {
            error = "模板内容无法解析: " + ex.Message;
            return false;
        }
        if (document is null)
        {
            error = "模板内容不能为空";
            return false;
        }
        if (version == ScreenDocumentSchema.LegacyVersion)
            document.SchemaVersion = ScreenDocumentSchema.LegacyVersion;
        migration = Migrate(document);
        return true;
    }

    public static ScreenDocumentMigration Migrate(ObjectTemplateDocument document)
    {
        if (document.SchemaVersion != ScreenDocumentSchema.LegacyVersion)
            return ScreenDocumentMigration.None(document.SchemaVersion);
        var steps = new List<string>();
        document.SchemaVersion = ScreenDocumentSchema.CurrentVersion;
        steps.Add("v0→v1：补齐 schemaVersion=1");
        document.Tags ??= [];
        document.Alarms ??= [];
        document.Bindings ??= [];
        document.ActionBindings ??= [];
        document.Panel ??= new ScreenDocument { Width = 800, Height = 480 };
        document.Panel.SchemaVersion = ScreenDocumentSchema.LegacyVersion;
        var panel = ScreenDocumentCodec.Migrate(document.Panel);
        steps.AddRange(panel.Steps);
        if (panel.Steps.Count == 0)
        {
            document.Panel.SchemaVersion = ScreenDocumentSchema.CurrentVersion;
            steps.Add("v0→v1：补齐模板默认集合与面板");
        }
        return new ScreenDocumentMigration(ScreenDocumentSchema.LegacyVersion, ScreenDocumentSchema.CurrentVersion, steps);
    }
}
