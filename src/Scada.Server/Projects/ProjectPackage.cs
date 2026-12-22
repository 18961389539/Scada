using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;

namespace Scada.Server.Projects;

public sealed class ProjectException(string message, int status = 400) : Exception(message) { public int Status { get; } = status; }

// 工程包：按“自然键”（名称）而不是数据库编号互相引用，便于跨环境迁移与版本比较。
// 引用字段统一改名为 xxxRef（如 areaRef、tagRef），表达式/脚本中的测点写作 #{键}。
public sealed class ProjectItem
{
    public string Key { get; set; } = "";
    // 所属区域名称（区域内对象）；全局对象为空。用于授权与可见性过滤。
    public string[] Areas { get; set; } = [];
    public JsonObject Data { get; set; } = new();
}

public sealed class ProjectPackage
{
    public int Format { get; set; } = 1;
    public string Product { get; set; } = "Scada";
    public long ExportedTs { get; set; }
    public string ExportedBy { get; set; } = "";
    // 按导出人权限过滤过（不是完整工程）；此类包不能用于回滚。
    public bool Partial { get; set; }
    public Dictionary<string, List<ProjectItem>> Sections { get; set; } = new();
    public List<ProjectItem> Section(string name) => Sections.TryGetValue(name, out var list) ? list : Sections[name] = [];
    // 旧版本工程包/旧快照加载时自动完成的兼容升级（不参与序列化与内容哈希）。
    [JsonIgnore] public List<string> CompatibilityUpgrades { get; } = [];
}

public static class ProjectFormat
{
    public static readonly string[] Sections = ["areas", "roles", "channels", "devices", "tags", "scriptLibraries", "calcJobs", "alarmRules", "reportTemplates", "objectTemplates", "hmiLibrary", "screenFolders", "screens", "hmiLayouts", "kioskPlaylists", "processUnits", "controlPoints", "controlSequences", "recipeTemplates", "productionLines", "productionProducts", "productionShifts", "downtimeReasons", "annunciatorPanels"];
    public static readonly Dictionary<string, string> SectionLabels = new()
    {
        ["areas"] = "区域", ["roles"] = "角色", ["channels"] = "采集通道", ["devices"] = "设备", ["tags"] = "测点", ["scriptLibraries"] = "脚本库", ["calcJobs"] = "计算任务", ["alarmRules"] = "报警规则",
        ["reportTemplates"] = "报表模板", ["objectTemplates"] = "对象模板", ["hmiLibrary"] = "图库", ["screenFolders"] = "画面文件夹", ["screens"] = "画面", ["hmiLayouts"] = "运行布局", ["kioskPlaylists"] = "Kiosk 播放列表", ["processUnits"] = "过程单元", ["controlPoints"] = "控制策略", ["controlSequences"] = "顺控", ["recipeTemplates"] = "配方", ["productionLines"] = "产线", ["productionProducts"] = "产品", ["productionShifts"] = "生产班次", ["downtimeReasons"] = "停机原因", ["annunciatorPanels"] = "声光面板"
    };
    public static readonly HashSet<string> GlobalSections = ["areas", "roles", "scriptLibraries", "objectTemplates", "hmiLibrary", "hmiLayouts", "kioskPlaylists"];
    // 引用字段 → 被引用的分区；null 表示环境对象（网关、通知通道），不随工程迁移，只按名称匹配。
    public static readonly Dictionary<string, string?> RefTargets = new()
    {
        ["areaRef"] = "areas", ["deviceRef"] = "devices", ["gatewayRef"] = null, ["standbyGatewayRef"] = null, ["emailChannelRef"] = null, ["jobRef"] = "calcJobs",
        ["tagRef"] = "tags", ["tagRefs"] = "tags", ["alarmTagRef"] = "tags", ["inputTagRef"] = "tags", ["suppressTagRef"] = "tags", ["readTagRefs"] = "tags", ["writeTagRefs"] = "tags", ["publishedReadTagRefs"] = "tags", ["publishedWriteTagRefs"] = "tags", ["screenRef"] = "screens", ["screenRefs"] = "screens",
        ["stateTagRef"] = "tags", ["goodCountTagRef"] = "tags", ["rejectCountTagRef"] = "tags", ["totalCountTagRef"] = "tags", ["productRef"] = "productionProducts",
        ["stagingTagRef"] = "tags", ["stagingApplyTagRef"] = "tags",
        ["acquisitionChannelRef"] = "channels", ["standbyChannelRef"] = "channels", ["lineRef"] = "productionLines", ["unitRef"] = "processUnits", ["folderRef"] = "screenFolders", ["parentRef"] = "screenFolders"
    };
    public static readonly HashSet<string> ExpressionFields = ["expression", "script", "publishedScript", "permitExpression", "feedbackExpression", "confirmExpression"];
    public static readonly Regex KeyReference = new(@"#\{([^}]*)\}", RegexOptions.Compiled);
    public static readonly Regex IdReference = new(@"#(\d+)", RegexOptions.Compiled);

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() }, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    public static readonly JsonSerializerOptions Pretty = new(Json) { WriteIndented = true };

    public static string KeyOf(string section, JsonObject data, string? previousKey = null) => section switch
    {
        "controlPoints" => data["tagRef"]?.GetValue<string>() ?? "",
        "hmiLibrary" => data["key"]?.GetValue<string>() ?? "",
        "tags" => data["deviceRef"]?.GetValue<string>() is string device ? $"{device}/{Name(data)}" : $"@{Name(data)}",
        "alarmRules" => data["key"]?.GetValue<string>() is { Length: > 0 } ruleKey ? $"{data["tagRef"]?.GetValue<string>()}|{ruleKey}"
            : LegacyRuleKey(data, previousKey),
        "productionShifts" => $"{data["areaRef"]?.GetValue<string>()}/{Name(data)}",
        "processUnits" => $"{data["areaRef"]?.GetValue<string>()}/{Name(data)}",
        "screenFolders" => data["parentRef"]?.GetValue<string>() is { Length: > 0 } parent
            ? $"{parent}/{Name(data)}"
            : $"{data["areaRef"]?.GetValue<string>() ?? "@"}/{Name(data)}",
        "downtimeReasons" => data["code"]?.GetValue<string>() ?? Name(data),
        _ => Name(data)
    };
    public static string Name(JsonObject data) => data["name"]?.GetValue<string>() ?? "";

    // 旧布局只有 document，原来保存即运行；新格式明确区分草稿与发布，空发布必须保留。
    public static JsonObject LayoutData(JsonObject source)
    {
        var data = (JsonObject)source.DeepClone();
        if (!data.ContainsKey("draft") && data.ContainsKey("document"))
        {
            data["draft"] = data["document"]?.DeepClone();
            data["published"] = data["document"]?.DeepClone();
        }
        data.Remove("document");
        if (!data.ContainsKey("published")) data["published"] = null;
        data["publishedName"] = data["published"] is null ? null : data["publishedName"]?.GetValue<string>() ?? Name(data);
        return data;
    }
    // 旧格式（无稳定键）报警规则的键：测点|类型|同测点同类型内按编号排序的序号。
    public static string LegacyRuleKey(JsonObject data, string? previousKey) => $"{data["tagRef"]?.GetValue<string>()}|{data["type"]?.GetValue<string>()}|{Ordinal(previousKey)}";

    // 兼容旧工程包/旧快照：给无稳定键的报警规则补键。优先按旧键（测点|类型|序号）对应到当前库中的规则沿用其稳定键，
    // 否则用确定性的 legacy-类型-序号，保证同一个旧包重复导入得到同一个键。
    public static void UpgradeLegacyRules(ProjectPackage package, IReadOnlyDictionary<string, string> currentLegacyKeys)
    {
        var rules = package.Section("alarmRules");
        var upgraded = 0;
        for (var i = 0; i < rules.Count; i++)
        {
            var item = rules[i];
            if (item.Data["key"]?.GetValue<string>() is { Length: > 0 }) continue;
            var legacy = LegacyRuleKey(item.Data, item.Key);
            item.Data["key"] = currentLegacyKeys.GetValueOrDefault(legacy) ?? $"legacy-{item.Data["type"]?.GetValue<string>()?.ToLowerInvariant()}-{Ordinal(item.Key)}";
            item.Key = KeyOf("alarmRules", item.Data);
            upgraded++;
        }
        if (upgraded > 0 && !package.CompatibilityUpgrades.Any(x => x.Contains("报警规则", StringComparison.Ordinal)))
            package.CompatibilityUpgrades.Add($"旧版报警规则（无稳定键）已自动补全 {upgraded} 条稳定键");
        var dup = rules.GroupBy(x => x.Key).FirstOrDefault(g => g.Count() > 1);
        if (dup is not null) throw new ProjectException($"报警规则 键重复：{dup.Key}");
    }

    public static int Ordinal(string? key) => key is not null && int.TryParse(key[(key.LastIndexOf('|') + 1)..], out var n) ? n : 1;

    // 内容哈希：只覆盖各分区内容（键排序），与导出时间、导出人无关。
    public static string ContentHash(ProjectPackage package)
    {
        var root = new JsonObject();
        foreach (var section in Sections)
            // 新增分区为空时不参与哈希，旧工程包/旧快照的内容哈希保持不变。
            if (section is not ("hmiLibrary" or "hmiLayouts" or "kioskPlaylists" or "productionLines" or "productionProducts" or "productionShifts" or "downtimeReasons" or "annunciatorPanels" or "processUnits" or "screenFolders") || package.Section(section).Count > 0) root[section] = new JsonArray(package.Section(section).OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => (JsonNode)new JsonObject { ["key"] = x.Key, ["data"] = x.Data.DeepClone() }).ToArray());
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.ToJsonString())));
    }

    // 原始内容哈希：不做任何旧格式升级，用于校验版本快照自保存以来内容没有被篡改/损坏。
    // 旧版本快照保存时也是按原始内容算的哈希，所以旧格式版本仍能通过完整性校验。
    public static string? RawContentHash(string json)
    {
        try
        {
            var package = JsonSerializer.Deserialize<ProjectPackage>(json, Json);
            return package is null ? null : ContentHash(package);
        }
        catch (JsonException) { return null; }
    }

    public static Dictionary<string, int> Summary(ProjectPackage package) => Sections.ToDictionary(x => x, x => package.Section(x).Count);

    public static ProjectPackage Parse(string json)
    {
        ProjectPackage? package;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new ProjectException("工程包格式无效：根节点必须是对象");
            var hasFormat = root.TryGetProperty("format", out var formatElement) || root.TryGetProperty("Format", out formatElement);
            var rawFormat = 1;
            if (hasFormat)
            {
                if (formatElement.ValueKind != JsonValueKind.Number || !formatElement.TryGetInt32(out rawFormat))
                    throw new ProjectException("工程包格式无效：format 必须是数字");
                if (rawFormat is not (0 or 1))
                    throw new ProjectException($"工程包版本不受支持（format={rawFormat}，当前程序支持 format=1）");
            }
            package = JsonSerializer.Deserialize<ProjectPackage>(json, Json);
            if (package is null) throw new ProjectException("工程包格式无效：内容为空");
            package.Format = 1;
            // 旧版工程包没有 format 或写 0：按 format=1 兼容加载；缺少的新分区随后由 Section() 自动补空列表。
            if (!hasFormat || rawFormat == 0)
                package.CompatibilityUpgrades.Add(hasFormat ? "旧版工程包 format=0 已按 format=1 自动兼容" : "旧版工程包缺少 format，已按 format=1 自动兼容");
        }
        catch (JsonException ex) { throw new ProjectException($"工程包格式无效：{ex.Message}"); }
        package.Sections ??= new Dictionary<string, List<ProjectItem>>();
        foreach (var name in package.Sections.Keys) if (!Sections.Contains(name)) throw new ProjectException($"未知分区：{name}");
        var legacyLayouts = 0;
        foreach (var section in Sections)
        {
            var items = package.Section(section);
            for (var i = items.Count - 1; i >= 0; i--) if (items[i] is null) items.RemoveAt(i);
            foreach (var item in items)
            {
                item.Key ??= "";
                if (item.Data is null) throw new ProjectException($"{SectionLabels[section]} {item.Key} 缺少内容");
                // 旧版运行布局只有 document：统一升级成 draft/published，原行为保持不变。
                if (section == "hmiLayouts" && !item.Data.ContainsKey("draft") && item.Data.ContainsKey("document"))
                {
                    item.Data = LayoutData(item.Data);
                    legacyLayouts++;
                }
            }
            var dup = items.GroupBy(x => x.Key).FirstOrDefault(g => g.Count() > 1);
            if (dup is not null) throw new ProjectException($"{SectionLabels[section]} 键重复：{dup.Key}");
        }
        if (legacyLayouts > 0)
            package.CompatibilityUpgrades.Add($"旧版运行布局 document 已自动升级为草稿/发布结构（{legacyLayouts} 项）");
        return package;
    }
}

// 从数据库导出工程包。include(section, 区域编号集合) 决定是否包含某项（按权限过滤）。
public static class ProjectExporter
{
    private static readonly string[] FixedOutputs = ["hours", "periodHours", "sinceMaintenance", "starts", "periodStarts", "maintenanceDue"];

    // 当前库中报警规则的旧格式键（测点|类型|序号）→ 稳定键，用于兼容旧工程包与旧快照。
    public static async Task<Dictionary<string, string>> LegacyRuleKeysAsync(ConfigDbContext db, CancellationToken ct)
    {
        var deviceNames = await db.Devices.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var tagKeys = await db.Tags.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.DeviceId is int d ? $"{deviceNames.GetValueOrDefault(d)}/{x.Name}" : $"@{x.Name}", ct);
        var result = new Dictionary<string, string>();
        foreach (var group in (await db.AlarmRules.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct)).GroupBy(x => (x.TagId, x.Type)))
        {
            var n = 0;
            foreach (var rule in group) result[$"{tagKeys.GetValueOrDefault(rule.TagId)}|{rule.Type}|{++n}"] = rule.Key;
        }
        return result;
    }

    public static async Task<ProjectPackage> ExportAsync(ConfigDbContext db, AccessModel model, Func<string, int[], bool>? include, string exportedBy, CancellationToken ct)
    {
        var areas = await db.Areas.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
        var roles = await db.AccessRoles.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
        var devices = await db.Devices.AsNoTracking().IncludeAcquisitionPaths().OrderBy(x => x.Id).ToListAsync(ct);
        var tags = await db.Tags.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
        var jobs = await db.CalcJobs.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
        var libraries = await db.ScriptLibraries.AsNoTracking().OrderBy(x => x.Name).ToListAsync(ct);
        var rules = await db.AlarmRules.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
        var reports = await db.ReportTemplates.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
        var controlPoints = await db.ControlPoints.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
        var sequences = await db.ControlSequences.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
        var recipeTemplates = await db.RecipeTemplates.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
        var recipes = await db.Recipes.AsNoTracking().OrderBy(x => x.Name).ToListAsync(ct);
        var productionLines = await db.ProductionLines.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
        var productionProducts = await db.ProductionProducts.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
        var productionShifts = await db.ProductionShifts.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
        var downtimeReasons = await db.DowntimeReasons.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
        var recipeVersions = (await db.RecipeVersions.AsNoTracking().ToListAsync(ct)).ToDictionary(x => (x.RecipeId, x.Version));
        var templates = await db.ObjectTemplates.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
        var versions = await db.ObjectTemplateVersions.AsNoTracking().OrderBy(x => x.Version).ToListAsync(ct);
        var screens = await db.ProcessScreens.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
        var screenFolders = await db.ProcessScreenFolders.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
        var processUnits = await db.ProcessUnits.AsNoTracking().OrderBy(x => x.AreaId).ThenBy(x => x.Name).ToListAsync(ct);
        var acquisitionChannels = await db.Channels.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
        var library = await db.HmiLibrary.AsNoTracking().OrderBy(x => x.Key).ToListAsync(ct);
        var layouts = await db.HmiLayouts.AsNoTracking().OrderBy(x => x.Name).ToListAsync(ct);
        var gateways = await db.Gateways.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var channels = await db.NotificationChannels.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct);

        var areaNames = areas.ToDictionary(x => x.Id, x => x.Name);
        var deviceNames = devices.ToDictionary(x => x.Id, x => x.Name);
        var deviceArea = devices.ToDictionary(x => x.Id, x => x.AreaId);
        var jobNames = jobs.ToDictionary(x => x.Id, x => x.Name);
        var screenNames = screens.ToDictionary(x => x.Id, x => x.Name);
        var unitKeys = processUnits.ToDictionary(x => x.Id, x => $"{areaNames.GetValueOrDefault(x.AreaId, $"#{x.AreaId}")}/{x.Name}");
        var folderById = screenFolders.ToDictionary(x => x.Id);
        string FolderKey(ProcessScreenFolder folder)
        {
            var area = folder.AreaId is int folderArea ? areaNames.GetValueOrDefault(folderArea, $"#{folderArea}") : "@";
            if (folder.ParentId is int parentId && folderById.TryGetValue(parentId, out var parent))
                return $"{FolderKey(parent)}/{folder.Name}";
            return $"{area}/{folder.Name}";
        }
        var folderKeys = screenFolders.ToDictionary(x => x.Id, FolderKey);
        var channelNames = acquisitionChannels.ToDictionary(x => x.Id, x => x.Name);
        var lineNames = productionLines.ToDictionary(x => x.Id, x => x.Name);
        var tagKeys = tags.ToDictionary(x => x.Id, x => x.DeviceId is int d ? $"{deviceNames.GetValueOrDefault(d)}/{x.Name}" : $"@{x.Name}");
        foreach (var key in tagKeys.Values.Concat(deviceNames.Values)) if (key.Contains('}')) throw new ProjectException($"名称不能包含 }}：{key}");
        int[] TagAreaIds(Tag t) => t.DeviceId is int d ? [deviceArea.GetValueOrDefault(d, Area.DefaultId)] : t.AreaId is int a ? [a] : model.AreasOfTag(t.Id);
        string[] Names(IEnumerable<int> ids) => ids.Distinct().Select(x => areaNames.GetValueOrDefault(x, $"#{x}")).OrderBy(x => x).ToArray();

        var package = new ProjectPackage { ExportedTs = ScadaTime.NowMs(), ExportedBy = exportedBy };
        bool Add(string section, string key, int[] areaIds, JsonObject data)
        {
            if (include is not null && !include(section, areaIds)) { package.Partial = true; return false; }
            package.Section(section).Add(new ProjectItem { Key = key, Areas = Names(areaIds), Data = data });
            return true;
        }
        var channelAreas = new Dictionary<int, List<int>>();
        JsonObject Node(object entity, params string[] strip)
        {
            var node = JsonSerializer.SerializeToNode(entity, entity.GetType(), ProjectFormat.Json)!.AsObject();
            foreach (var name in strip.Append("id")) node.Remove(name);
            return node;
        }
        static void Ref(JsonObject node, string idField, string refField, IReadOnlyDictionary<int, string> names)
        {
            var value = node[idField]; node.Remove(idField);
            node[refField] = value is null ? null : names.TryGetValue(value.GetValue<int>(), out var name) ? name : $"#缺失:{value.GetValue<int>()}";
        }
        string Rewrite(string text) => ProjectFormat.IdReference.Replace(text, m => tagKeys.TryGetValue(int.Parse(m.Groups[1].Value), out var key) ? "#{" + key + "}" : m.Value);
        JsonArray Refs(string ids) => new(CalcScriptIds(ids).Select(id => (JsonNode?)JsonValue.Create(tagKeys.TryGetValue(id, out var key) ? key : $"#缺失:{id}")).ToArray());

        foreach (var area in areas) Add("areas", area.Name, [], Node(area));
        foreach (var role in roles) Add("roles", role.Name, [], Node(role));
        foreach (var channel in acquisitionChannels)
            Add("channels", channel.Name, [], Node(channel));
        foreach (var device in devices)
        {
            // revision 是并发令牌，activeGatewayId/configuredStandby 是运行期叠加字段：都不属于工程内容，
            // 否则同一份工程在导入/回滚后会被判成“有差异”，运行期主备切换也会改变内容哈希。
            var node = Node(device, "hasOpcPassword", "disabledSinceTs", "revision", "activeGatewayId", "configuredStandby");
            Ref(node, "areaId", "areaRef", areaNames); Ref(node, "gatewayId", "gatewayRef", gateways);
            Ref(node, "standbyGatewayId", "standbyGatewayRef", gateways);
            Ref(node, "channelId", "acquisitionChannelRef", channelNames);
            Ref(node, "standbyChannelId", "standbyChannelRef", channelNames);
            if (!Add("devices", device.Name, [device.AreaId], node) || device.ChannelId is not int channelId) continue;
            if (!channelAreas.TryGetValue(channelId, out var channelAreaList)) channelAreas[channelId] = channelAreaList = [];
            channelAreaList.Add(device.AreaId);
        }
        foreach (var channel in acquisitionChannels.Where(x => channelAreas.ContainsKey(x.Id) && !package.Section("channels").Any(item => item.Key == x.Name)))
        {
            var channelAreaIds = channelAreas[channel.Id].Distinct().ToArray();
            package.Section("channels").Add(new ProjectItem { Key = channel.Name, Areas = Names(channelAreaIds), Data = Node(channel) });
        }
        foreach (var tag in tags.Where(x => x.Kind != TagKind.Derived))
        {
            var node = Node(tag, "byteCount", "registerCount", "calculationRevision", "jobId", "jobOutput");
            Ref(node, "deviceId", "deviceRef", deviceNames); Ref(node, "areaId", "areaRef", areaNames);
            node["expression"] = Rewrite(tag.Expression);
            Add("tags", tagKeys[tag.Id], TagAreaIds(tag), node);
        }
        foreach (var scriptLibrary in libraries)
        {
            var node = Node(scriptLibrary, "revision", "updatedTs", "userName");
            Add("scriptLibraries", scriptLibrary.Name, [], node);
        }
        foreach (var job in jobs)
        {
            var node = Node(job, "revision", "updatedTs", "runAsUserId", "runAsUserName", "readTags", "writeTags", "publishedReadTags", "publishedWriteTags", "isScript");
            Ref(node, "areaId", "areaRef", areaNames); Ref(node, "inputTagId", "inputTagRef", tagKeys);
            node["script"] = job.Kind == CalcJobKind.CSharp ? job.Script : Rewrite(job.Script);
            if (job.Kind == CalcJobKind.CSharp)
            {
                var bindings = new JsonObject();
                foreach (var tagId in CalcScriptIds(job.ReadTags).Concat(CalcScriptIds(job.WriteTags)).Distinct())
                    bindings[tagId.ToString(System.Globalization.CultureInfo.InvariantCulture)] = tagKeys.GetValueOrDefault(tagId);
                node["scriptTagBindings"] = bindings;
            }
            node["readTagRefs"] = Refs(job.ReadTags); node["writeTagRefs"] = Refs(job.WriteTags);
            node["publishedReadTagRefs"] = Refs(job.PublishedReadTags); node["publishedWriteTagRefs"] = Refs(job.PublishedWriteTags);
            node["unit"] = tags.FirstOrDefault(t => t.Kind == TagKind.Derived && t.JobId == job.Id && !FixedOutputs.Contains(t.JobOutput))?.Unit ?? "";
            Add("calcJobs", job.Name, [job.AreaId], node);
        }
        foreach (var rule in rules.OrderBy(x => x.Id))
        {
            var node = Node(rule, "outOfService", "outOfServiceReason");
            Ref(node, "tagId", "tagRef", tagKeys); Ref(node, "suppressTagId", "suppressTagRef", tagKeys);
            var tag = tags.FirstOrDefault(x => x.Id == rule.TagId);
            Add("alarmRules", $"{tagKeys.GetValueOrDefault(rule.TagId)}|{rule.Key}", tag is null ? [] : TagAreaIds(tag), node);
        }
        foreach (var report in reports)
        {
            var node = Node(report, "revision", "updatedTs", "scheduleSinceTs", "columnsJson");
            Ref(node, "areaId", "areaRef", areaNames); Ref(node, "emailChannelId", "emailChannelRef", channels);
            var columns = JsonNode.Parse(string.IsNullOrWhiteSpace(report.ColumnsJson) ? "[]" : report.ColumnsJson)!.AsArray();
            foreach (var column in columns.OfType<JsonObject>())
            {
                if (column.ContainsKey("tagId")) Ref(column, "tagId", "tagRef", tagKeys);
                if (column.ContainsKey("jobId")) Ref(column, "jobId", "jobRef", jobNames);
            }
            node["columns"] = columns;
            Add("reportTemplates", report.Name, [report.AreaId], node);
        }
        foreach (var template in templates)
            Add("objectTemplates", template.Name, [], new JsonObject
            {
                ["name"] = template.Name, ["draft"] = JsonNode.Parse(template.DraftJson),
                ["versions"] = new JsonArray(versions.Where(v => v.TemplateId == template.Id).Select(v => (JsonNode)new JsonObject { ["version"] = v.Version, ["document"] = JsonNode.Parse(v.DocumentJson) }).ToArray())
            });
        foreach (var item in library)
        {
            var doc = item.DocumentJson is null ? null : JsonNode.Parse(item.DocumentJson); ScreenRefs(doc, tagKeys, screenNames, jobNames, lineNames);
            Add("hmiLibrary", item.Key, [], new JsonObject
            {
                ["key"] = item.Key, ["name"] = item.Name, ["category"] = item.Category, ["kind"] = item.Kind, ["svg"] = item.Svg, ["document"] = doc,
                ["placeholders"] = JsonNode.Parse(item.PlaceholdersJson), ["width"] = item.Width, ["height"] = item.Height
            });
        }
        foreach (var unit in processUnits)
        {
            var node = Node(unit, "updatedTs", "updatedBy");
            Ref(node, "areaId", "areaRef", areaNames);
            Add("processUnits", unitKeys[unit.Id], [unit.AreaId], node);
        }
        foreach (var folder in screenFolders.OrderBy(x => folderKeys[x.Id], StringComparer.Ordinal))
        {
            var node = Node(folder, "parentId");
            Ref(node, "areaId", "areaRef", areaNames);
            node["parentRef"] = folder.ParentId is int parentId && folderKeys.TryGetValue(parentId, out var parentKey) ? parentKey : null;
            Add("screenFolders", folderKeys[folder.Id], folder.AreaId is int folderOwned ? [folderOwned] : [], node);
        }
        foreach (var screen in screens)
        {
            JsonNode? Doc(string? json) { if (json is null) return null; var node = JsonNode.Parse(json); ScreenRefs(node, tagKeys, screenNames, jobNames, lineNames); return node; }
            var screenNode = new JsonObject { ["name"] = screen.Name, ["draft"] = Doc(screen.DraftJson), ["published"] = Doc(screen.PublishedJson), ["publishedName"] = screen.PublishedName };
            screenNode["areaRef"] = screen.AreaId is int screenArea && areaNames.TryGetValue(screenArea, out var screenAreaName) ? screenAreaName : null;
            screenNode["folderRef"] = screen.FolderId is int screenFolder && folderKeys.TryGetValue(screenFolder, out var screenFolderKey) ? screenFolderKey : null;
            Add("screens", screen.Name, screen.AreaId is int owned ? [owned] : [], screenNode);
        }
        // 运行布局入包（画面按名称引用）；工作站及其分配属于现场环境，不入包。
        foreach (var layout in layouts)
        {
            JsonNode? Doc(string? json) { if (json is null) return null; var node = JsonNode.Parse(json); ScreenRefs(node, tagKeys, screenNames, jobNames, lineNames); return node; }
            Add("hmiLayouts", layout.Name, [], new JsonObject
            {
                ["name"] = layout.Name, ["draft"] = Doc(layout.DocumentJson),
                ["published"] = Doc(layout.PublishedJson), ["publishedName"] = layout.PublishedName
            });
        }
        var playlists = await db.KioskPlaylists.AsNoTracking().OrderBy(x => x.Name).ToListAsync(ct);
        foreach (var playlist in playlists)
        {
            Scada.Core.Kiosk.KioskPlaylistRules.TryParseScreenIds(playlist.ScreenIdsJson, out var ids, out _);
            var refs = new JsonArray(ids.Select(id => screenNames.GetValueOrDefault(id)).Where(name => !string.IsNullOrEmpty(name)).Select(name => (JsonNode)name!).ToArray());
            Add("kioskPlaylists", playlist.Name, [], new JsonObject
            {
                ["name"] = playlist.Name,
                ["screenRefs"] = refs,
                ["intervalSeconds"] = playlist.IntervalSeconds,
                ["monitorOnly"] = playlist.MonitorOnly,
                ["pauseOnAlarm"] = playlist.PauseOnAlarm,
                ["pauseAlarmLevels"] = new JsonArray(Scada.Core.Kiosk.KioskPlaylistRules.ParsePauseLevels(playlist.AlarmPauseLevelsJson, playlist.PauseOnAlarm).Select(level => (JsonNode)level).ToArray())
            });
        }
        // 控制策略与顺控是工程设计的一部分，入包；挂牌、就地/远程、复核请求与运行记录是运行状态，不入包。
        string? Expr(string? text) => text is null ? null : Rewrite(text);
        foreach (var point in controlPoints)
        {
            var node = Node(point, "updatedTs", "updatedBy");
            Ref(node, "tagId", "tagRef", tagKeys);
            node["permitExpression"] = Expr(point.PermitExpression); node["feedbackExpression"] = Expr(point.FeedbackExpression);
            var tag = tags.FirstOrDefault(x => x.Id == point.TagId);
            Add("controlPoints", tagKeys.GetValueOrDefault(point.TagId) ?? $"#缺失:{point.TagId}", tag is null ? [] : TagAreaIds(tag), node);
        }
        foreach (var sequence in sequences)
        {
            var node = Node(sequence, "revision", "updatedTs", "updatedBy", "stepsJson");
            Ref(node, "areaId", "areaRef", areaNames);
            Ref(node, "unitId", "unitRef", unitKeys);
            var steps = Scada.Engine.Control.ControlWorkflowService.Steps(sequence);
            // 纯线性写步骤按旧格式导出（与旧工程包/旧快照逐字一致，比较时不产生无意义差异）；含分支等新字段时导出完整步骤图。
            var legacy = steps.Select((x, i) => x.Type == "write" && x.Id == $"s{i + 1}" && x.Next is null && x.OnFailure is null && x.OnFailureGoto is null).All(x => x);
            string[] legacyFields = ["name", "tagRef", "value", "confirmExpression", "timeoutMs", "delayMs"];
            node["steps"] = new JsonArray(steps.Select(step =>
            {
                var s = Node(step); Ref(s, "tagId", "tagRef", tagKeys); s["confirmExpression"] = Expr(step.ConfirmExpression); s["expression"] = Expr(step.Expression);
                if (legacy) { foreach (var k in s.Select(x => x.Key).Where(k => !legacyFields.Contains(k)).ToList()) s.Remove(k); }
                else
                {
                    s["id"] = step.Id;
                    foreach (var k in s.Where(x => x.Value is null && x.Key is not ("confirmExpression" or "tagRef")).Select(x => x.Key).ToList()) s.Remove(k);
                }
                return (JsonNode)s;
            }).ToArray());
            Add("controlSequences", sequence.Name, [sequence.AreaId], node);
        }
        // 配方模板连同其配方（各取当前版本的值）作为一项入包；版本历史与下发记录属于运行记录，不入包。
        foreach (var template in recipeTemplates)
        {
            var node = Node(template, "revision", "updatedTs", "updatedBy", "parametersJson");
            Ref(node, "areaId", "areaRef", areaNames);
            Ref(node, "unitId", "unitRef", unitKeys);
            Ref(node, "stagingApplyTagId", "stagingApplyTagRef", tagKeys);
            node["parameters"] = new JsonArray(Scada.Engine.Control.RecipeService.Parameters(template).Select(p => { var n = Node(p); Ref(n, "tagId", "tagRef", tagKeys); Ref(n, "stagingTagId", "stagingTagRef", tagKeys); return (JsonNode)n; }).ToArray());
            node["recipes"] = new JsonArray(recipes.Where(x => x.TemplateId == template.Id).Select(r => (JsonNode)new JsonObject
            {
                ["name"] = r.Name, ["description"] = r.Description,
                ["values"] = new JsonArray((recipeVersions.TryGetValue((r.Id, r.CurrentVersion), out var v) ? Scada.Engine.Control.RecipeService.Values(v) : [])
                    .Select(x => (JsonNode)new JsonObject { ["key"] = x.Key, ["value"] = x.Value }).ToArray())
            }).ToArray());
            Add("recipeTemplates", template.Name, [template.AreaId], node);
        }
        foreach (var product in productionProducts)
        {
            var node = Node(product, "revision", "updatedTs", "updatedBy");
            Ref(node, "areaId", "areaRef", areaNames);
            Add("productionProducts", product.Name, product.AreaId is int pa ? [pa] : [], node);
        }
        var productNames = productionProducts.ToDictionary(x => x.Id, x => x.Name);
        foreach (var line in productionLines)
        {
            var node = Node(line, "revision", "updatedTs", "updatedBy");
            Ref(node, "areaId", "areaRef", areaNames);
            Ref(node, "stateTagId", "stateTagRef", tagKeys);
            Ref(node, "goodCountTagId", "goodCountTagRef", tagKeys);
            Ref(node, "rejectCountTagId", "rejectCountTagRef", tagKeys);
            Ref(node, "totalCountTagId", "totalCountTagRef", tagKeys);
            if (line.ProductId is int pid) node["productRef"] = productNames.GetValueOrDefault(pid);
            node.Remove("productId");
            Add("productionLines", line.Name, [line.AreaId], node);
        }
        foreach (var shift in productionShifts)
        {
            var node = Node(shift, "revision", "updatedTs", "updatedBy");
            Ref(node, "areaId", "areaRef", areaNames);
            Add("productionShifts", $"{areaNames.GetValueOrDefault(shift.AreaId)}/{shift.Name}", [shift.AreaId], node);
        }
        foreach (var reason in downtimeReasons)
        {
            var node = Node(reason, "revision", "updatedTs", "updatedBy");
            Ref(node, "areaId", "areaRef", areaNames);
            node["category"] = reason.Category.ToString();
            Add("downtimeReasons", reason.Code, reason.AreaId is int ra ? [ra] : [], node);
        }
        var annunciatorPanels = await db.AnnunciatorPanels.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
        var annunciatorOutputs = await db.AnnunciatorOutputs.AsNoTracking().ToListAsync(ct);
        var annunciatorMaps = await db.AnnunciatorLevelMaps.AsNoTracking().ToListAsync(ct);
        foreach (var panel in annunciatorPanels)
        {
            var node = Node(panel, "revision", "updatedTs", "updatedBy");
            Ref(node, "areaId", "areaRef", areaNames);
            node["outputs"] = new JsonArray(annunciatorOutputs.Where(o => o.PanelId == panel.Id).OrderBy(o => o.Kind).Select(o =>
            {
                var n = Node(o, "panelId"); Ref(n, "tagId", "tagRef", tagKeys); n["kind"] = o.Kind.ToString(); return (JsonNode)n;
            }).ToArray());
            node["levels"] = new JsonArray(annunciatorMaps.Where(m => m.PanelId == panel.Id).OrderByDescending(m => m.Level).Select(m =>
            {
                var n = Node(m, "panelId"); n["level"] = m.Level.ToString(); return (JsonNode)n;
            }).ToArray());
            Add("annunciatorPanels", panel.Name, panel.AreaId is int pa ? [pa] : [], node);
        }
        foreach (var section in ProjectFormat.Sections) package.Section(section).Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
        return package;
    }

    internal static IEnumerable<int> CalcScriptIds(string ids) =>
        (ids ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => int.TryParse(x.TrimStart('#'), out var id) ? id : 0).Where(x => x > 0).Order();

    // 画面文档内 tagId/screenId → tagRef/screenRef（递归）。
    private static void ScreenRefs(JsonNode? node, IReadOnlyDictionary<int, string> tags, IReadOnlyDictionary<int, string> screens, IReadOnlyDictionary<int, string> jobs, IReadOnlyDictionary<int, string> lines)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var (field, target, refField) in new[] { ("tagId", tags, "tagRef"), ("alarmTagId", tags, "alarmTagRef"), ("screenId", screens, "screenRef"), ("jobId", jobs, "jobRef"), ("lineId", lines, "lineRef") })
                    if (obj.ContainsKey(field))
                    {
                        var value = obj[field]; obj.Remove(field);
                        obj[refField] = value is null || value.GetValueKind() == JsonValueKind.Null
                            ? null
                            : target.TryGetValue(value.GetValue<int>(), out var key) ? key : $"#缺失:{value.GetValue<int>()}";
                    }
                if (obj["tags"] is JsonArray tagIds)
                {
                    obj.Remove("tags");
                    obj["tagRefs"] = new JsonArray(tagIds.Select(value =>
                    {
                        var id = value!.GetValue<int>();
                        return (JsonNode?)JsonValue.Create(tags.TryGetValue(id, out var key) ? key : $"#缺失:{id}");
                    }).ToArray());
                }
                foreach (var child in obj.Select(x => x.Value).ToList()) ScreenRefs(child, tags, screens, jobs, lines);
                break;
            case JsonArray array:
                foreach (var child in array) ScreenRefs(child, tags, screens, jobs, lines);
                break;
        }
    }
}
