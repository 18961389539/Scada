using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Security;
using Scada.Core.Versioning;
using Scada.Data;

namespace Scada.Server.Manual;

/// <summary>
/// 按岗位角色从当前配置库提取操作手册内容：只读配置快照，不读取实时缓存、不触发采集、不调用控制。
/// 角色不可见的对象（停用设备、未发布画面、停用报警规则等）不会进入手册；截图来自隔离副本与模拟值。
/// </summary>
public sealed class ManualSourceBuilder
{
    public const string RoleOperator = "operator";
    public const string RoleMaintenance = "maintenance";
    public const string RoleIntegrator = "integrator";
    public const string RoleDelivery = "delivery";

    public static readonly IReadOnlyList<(string Key, string Label)> Roles =
    [
        (RoleOperator, "操作员"),
        (RoleMaintenance, "维修员"),
        (RoleIntegrator, "集成商工程师"),
        (RoleDelivery, "交付管理员")
    ];

    public static string NormalizeRole(string? role)
    {
        if (string.IsNullOrWhiteSpace(role)) return RoleOperator;
        var value = role.Trim().ToLowerInvariant();
        return Roles.Any(item => item.Key == value)
            ? value
            : throw new ArgumentException($"未知的手册岗位角色：{role}（支持 operator、maintenance、integrator、delivery）");
    }

    public static string RoleLabel(string role) =>
        Roles.FirstOrDefault(item => item.Key == role).Label ?? role;

    public static Permission PermissionsFor(string role) => role switch
    {
        RoleOperator => Permission.View | Permission.Control | Permission.AckAlarm,
        RoleMaintenance => Permission.View | Permission.Control | Permission.AckAlarm | Permission.System,
        RoleIntegrator => Permission.View | Permission.Control | Permission.AckAlarm | Permission.Configure | Permission.System,
        RoleDelivery => Permission.All,
        _ => Permission.View
    };

    public static async Task<ManualSourceSnapshot> BuildAsync(IDbContextFactory<ConfigDbContext> factory,
        string role, string siteName, CancellationToken ct)
    {
        var normalizedRole = NormalizeRole(role);
        var permission = PermissionsFor(normalizedRole);
        await using var db = await factory.CreateDbContextAsync(ct);

        var devices = await db.Devices.AsNoTracking().OrderBy(item => item.Id).ToListAsync(ct);
        var areas = await db.Areas.AsNoTracking().OrderBy(item => item.Id).ToListAsync(ct);
        var tags = await db.Tags.AsNoTracking().OrderBy(item => item.Id).ToListAsync(ct);
        var screens = await db.ProcessScreens.AsNoTracking().OrderBy(item => item.Id).ToListAsync(ct);
        var recipes = await db.RecipeTemplates.AsNoTracking().OrderBy(item => item.Id).ToListAsync(ct);
        var alarmRules = await db.AlarmRules.AsNoTracking().OrderBy(item => item.Id).ToListAsync(ct);
        var controlPoints = await db.ControlPoints.AsNoTracking().OrderBy(item => item.Id).ToListAsync(ct);
        var sequences = await db.ControlSequences.AsNoTracking().OrderBy(item => item.Id).ToListAsync(ct);
        var latestVersion = await db.ConfigVersions.AsNoTracking().OrderByDescending(item => item.Id)
            .Select(item => new { item.Id, item.ContentSha256 }).FirstOrDefaultAsync(ct);

        var configVersion = latestVersion is null ? "未建立" : $"v{latestVersion.Id}";
        var configHash = latestVersion?.ContentSha256 ?? "";
        var areaNames = areas.ToDictionary(item => item.Id, item => item.Name);
        var tagMap = tags.ToDictionary(item => item.Id);

        // 角色可见对象：操作员只看启用设备、已发布画面与启用报警规则；配置/交付角色可看完整草稿。
        var operatorScoped = normalizedRole == RoleOperator;
        var visibleDevices = operatorScoped ? devices.Where(item => item.Enabled).ToList() : devices;
        var visibleScreens = operatorScoped
            ? screens.Where(item => !string.IsNullOrWhiteSpace(item.PublishedJson)).ToList()
            : screens;
        var visibleRules = operatorScoped ? alarmRules.Where(item => item.Enabled).ToList() : alarmRules;
        var visibleTags = operatorScoped
            ? tags.Where(item => item.DeviceId is not int deviceId || devices.Any(device => device.Id == deviceId && device.Enabled)).ToList()
            : tags;
        var permissionNames = string.Join("、", Permissions.Names(permission));

        string Lines(params string[] lines) => string.Join("\n", lines);
        string ListText(IEnumerable<string> names, int take = 16)
        {
            var list = names.Where(item => !string.IsNullOrWhiteSpace(item)).ToList();
            if (list.Count == 0) return "（当前无可列出的对象）";
            var shown = string.Join("、", list.Take(take));
            return list.Count > take ? $"{shown} 等共 {list.Count} 项" : shown;
        }

        var sections = new List<ManualSectionSource>();
        void Add(string key, string title, int order, string requiredPermission, string autoText, IEnumerable<string>? objects = null)
        {
            var hash = Sha256($"{key}\n{autoText}");
            sections.Add(new ManualSectionSource(key, title, order, requiredPermission, autoText, hash, (objects ?? []).ToList()));
        }

        // 01 概览
        Add("overview", "项目概览", 1, "View", Lines(
            $"站点：{siteName}",
            $"软件版本：{ProductVersion.Current}；配置版本：{configVersion}{(string.IsNullOrWhiteSpace(configHash) ? "" : $"（{configHash[..Math.Min(12, configHash.Length)]}…）")}",
            $"适用岗位：{RoleLabel(normalizedRole)}；权限：{permissionNames}",
            $"可见对象：设备 {visibleDevices.Count} 台（启用 {visibleDevices.Count(item => item.Enabled)} 台），测点 {visibleTags.Count} 个（可写 {visibleTags.Count(item => item.Writable)} 个），画面 {visibleScreens.Count} 个，报警规则 {visibleRules.Count} 条，配方模板 {recipes.Count} 个。",
            "本手册由系统按当前工程配置生成；截图均为隔离副本与模拟值标注，不代表现场实时状态，也不连接现场设备。"));

        // 02 登录与权限
        Add("login", "登录与权限", 2, "View", Lines(
            "登录后先核对当前账号、岗位与区域范围，确认看到的数据范围与职责一致。",
            $"岗位权限：{permissionNames}；区域范围决定可见的设备、测点与画面。",
            "首次登录必须按提示修改初始口令；离开工位请退出登录或锁屏，不得共用账号。",
            permission.HasFlag(Permission.Configure) || permission.HasFlag(Permission.ManageUsers)
                ? "具备配置或用户管理权限的岗位，变更前请先创建配置快照，变更后核对版本与审计记录。"
                : "当前岗位不含配置与用户管理权限；如需调整参数、账号或权限，请联系维修员、集成商工程师或交付管理员。"));

        // 03 画面导航
        Add("navigation", "画面导航", 3, "View", Lines(
            operatorScoped ? "菜单按岗位权限显示；操作员只列出已发布画面。" : "菜单按岗位权限显示；配置岗位可同时看到草稿与已发布画面。",
            $"可见画面：{ListText(visibleScreens.Select(screen => $"{screen.Name}（{(string.IsNullOrWhiteSpace(screen.PublishedJson) ? "草稿" : "已发布")}）"))}",
            "进入画面后先确认标题、区域与当前数据时间；画面中的按钮与输入框按岗位权限决定是否可操作。"),
            visibleScreens.Select(screen => screen.Name));

        // 04 操作控制
        var operationText = permission.HasFlag(Permission.Control)
            ? Lines(
                "操作前确认设备处于远程状态，现场无挂牌、检修或人员作业冲突。",
                "在控制或实时监视页选择目标测点，核对设备名、地址、当前值后再提交；启用确认的控制点必须完成确认。",
                "要求双人复核的控制策略由另一名有控制权限的用户批准后执行；未批准的请求不得重复提交。",
                $"可见控制策略 {controlPoints.Count} 项、顺控 {sequences.Count} 项、可写测点 {visibleTags.Count(item => item.Writable)} 个。",
                "设备动作验收测试必须使用独立的一次性授权并提交现场条件确认；未取得授权不得对现场设备写入。")
            : Lines(
                "当前岗位无控制权限，仅可查看实时数据、趋势与报警。",
                "如现场需要调整工艺参数或复位设备，请联系有控制权限的操作员或维修员。");
        Add("operations", "操作控制", 4, "Control", operationText,
            controlPoints.Select(point => tagMap.TryGetValue(point.TagId, out var tag) ? $"{tag.Name}（{(point.DualApproval ? "双人复核" : "单人确认")}）" : $"测点 #{point.TagId}"));

        // 05 配方
        var recipeText = Lines(
            "在配方管理页选择配方模板，核对目标设备、参数项、目标值与单位后再下发。",
            permission.HasFlag(Permission.Configure)
                ? "具备配置权限的岗位可维护模板与参数上下限；修改后先校验再移交操作岗位使用。"
                : "当前岗位只读使用已发布配方模板；模板本身的修改由具备配置权限的岗位完成。",
            $"配方模板：{ListText(recipes.Select(recipe => $"{recipe.Name}（{CountParameters(recipe.ParametersJson)} 项参数）"))}");
        Add("recipes", "配方管理", 5, "View", recipeText, recipes.Select(recipe => recipe.Name));

        // 06 报警
        var alarmText = Lines(
            "报警发生后在报警页核对发生时间、测点、级别、原因与处置建议，及时确认并记录处理过程。",
            "消音、旁路、搁置或停用报警规则需相应权限并填写原因；关键报警不得长期搁置。",
            $"可见报警规则：{ListText(visibleRules.Select(rule => $"{rule.Key}（{rule.Level}）"))}");
        Add("alarms", "报警与处置", 6, "View", alarmText, visibleRules.Select(rule => rule.Key));

        // 07 维护
        if (permission.HasFlag(Permission.System))
        {
            var maintenanceText = Lines(
                "设备离线或通信异常时先查看设备诊断、通道与设备状态，确认供电、网络、站号与寄存器地址。",
                "重启或变更采集参数应在维护窗口执行，并提前创建配置快照；受影响设备恢复后确认数据质量与报警状态。",
                $"设备清单：{ListText(visibleDevices.Select(device => $"{device.Name}（{(device.Enabled ? "启用" : "停用")}）"))}");
            Add("maintenance", "设备维护", 7, "System", maintenanceText, visibleDevices.Select(device => device.Name));
        }
        else
        {
            Add("maintenance", "设备维护", 7, "System",
                "当前岗位无设备维护权限；发现设备离线、通信异常或数据质量异常时，请记录发生时间与设备名称并联系维修员或集成商工程师。");
        }

        // 08 备份
        var backupText = permission.HasFlag(Permission.System)
            ? Lines(
                "配置与生产数据按备份计划归档；恢复前核对备份时间、摘要与目标版本，确认备份完整后再操作。",
                "恢复演练应在隔离副本进行，禁止直接覆盖生产数据；回退配置前保存当前版本快照。",
                "备份介质与恢复凭证由交付管理员登记保管，离线介质与在线备份分开保存。")
            : Lines(
                "当前岗位无备份与恢复权限；请勿自行拷贝或替换数据文件。需要备份、恢复或演练时联系交付管理员。");
        Add("backup", "备份与恢复", 8, "System", backupText);

        // 09 支持
        Add("support", "支持与故障上报", 9, "View", Lines(
            "故障上报请提供：发生时间、设备或测点名称、报警编号、影响范围、最近一次可复现步骤。",
            "可在系统健康或诊断页导出脱敏诊断包；请勿通过聊天工具发送账号口令、完整激活码或密钥文件。",
            "现场恢复后请核对配置版本、数据完整性与报警状态，并在交付记录中登记处理结果。",
            "支持联系：请填写项目交付负责人与联系方式（人工补充栏）。"));

        var screenshots = BuildScreenshots(visibleScreens, tagMap, areaNames);
        return new ManualSourceSnapshot(normalizedRole, RoleLabel(normalizedRole), siteName, configVersion, configHash,
            sections, screenshots);
    }

    private static int CountParameters(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.GetArrayLength() : 0;
        }
        catch (JsonException)
        {
            return 0;
        }
    }

    private static IReadOnlyList<ManualScreenshotView> BuildScreenshots(IReadOnlyList<ProcessScreen> screens,
        IReadOnlyDictionary<int, Tag> tags, IReadOnlyDictionary<int, string> areas)
    {
        var list = new List<ManualScreenshotView>();
        foreach (var screen in screens.Take(24))
        {
            var json = string.IsNullOrWhiteSpace(screen.PublishedJson) ? screen.DraftJson : screen.PublishedJson!;
            var area = screen.AreaId is int areaId && areas.TryGetValue(areaId, out var areaName) ? areaName : "全部区域";
            list.Add(BuildScreenshot(screen, json, area, tags));
        }
        return list;
    }

    private static ManualScreenshotView BuildScreenshot(ProcessScreen screen, string json, string area,
        IReadOnlyDictionary<int, Tag> tags)
    {
        var width = 1000;
        var height = 640;
        var background = "#101b2d";
        var nodes = new List<JsonElement>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (TryProperty(root, "width", out var widthElement) && widthElement.TryGetDouble(out var parsedWidth) && parsedWidth > 0)
                    width = (int)Math.Clamp(parsedWidth, 320, 4096);
                if (TryProperty(root, "height", out var heightElement) && heightElement.TryGetDouble(out var parsedHeight) && parsedHeight > 0)
                    height = (int)Math.Clamp(parsedHeight, 240, 4096);
                if (TryProperty(root, "background", out var backgroundElement) && backgroundElement.ValueKind == JsonValueKind.String)
                {
                    var color = backgroundElement.GetString();
                    if (!string.IsNullOrWhiteSpace(color) && color.Length <= 32 && color.StartsWith('#')
                        && color.Skip(1).All(Uri.IsHexDigit)) background = color!;
                }
                if (TryProperty(root, "nodes", out var nodeArray) && nodeArray.ValueKind == JsonValueKind.Array)
                    nodes = nodeArray.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object).Take(40)
                        .Select(item => item.Clone()).ToList();
            }
        }
        catch (JsonException)
        {
            // 无法解析的画面仍输出带标题的占位截图，明确标注不是现场画面。
        }

        var simulated = new List<ManualSimulatedValueView>();
        var sb = new StringBuilder();
        sb.Append($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {width} {height}\" role=\"img\" aria-label=\"隔离副本截图 {Xml(screen.Name)}\">");
        sb.Append($"<rect x=\"0\" y=\"0\" width=\"{width}\" height=\"{height}\" fill=\"{background}\"/>");
        sb.Append($"<rect x=\"12\" y=\"10\" width=\"{width - 24}\" height=\"34\" fill=\"#16243a\" stroke=\"#2f4563\"/>");
        sb.Append($"<text x=\"24\" y=\"33\" fill=\"#e6eefc\" font-size=\"18\" font-family=\"sans-serif\">{Xml(screen.Name)} · 隔离副本截图（模拟值，不连接现场）</text>");
        foreach (var node in nodes)
        {
            var type = GetString(node, "type", "node");
            var text = GetString(node, "text", "");
            var x = (float)GetDouble(node, "x", 0);
            var y = (float)GetDouble(node, "y", 0);
            var w = Math.Max(20f, (float)GetDouble(node, "width", 100));
            var h = Math.Max(18f, (float)GetDouble(node, "height", 40));
            var unit = GetString(node, "unit", "");
            var decimals = Math.Clamp((int)GetDouble(node, "decimals", 1), 0, 4);
            var isInput = type is "input" or "numberInput" or "inputNumber";
            if (type == "value" || isInput)
            {
                var min = GetDouble(node, "min", 0);
                var max = GetDouble(node, "max", 100);
                var tagRef = GetString(node, "tagRef", "");
                var simulatedValue = (min + max) / 2d;
                var foundTag = tags.Values.FirstOrDefault(tag => string.Equals(tag.Name, tagRef, StringComparison.Ordinal));
                if (foundTag?.MinValue is double minValue && foundTag.MaxValue is double maxValue && maxValue > minValue)
                    simulatedValue = (minValue + maxValue) / 2d;
                var display = $"{simulatedValue.ToString("F" + decimals, CultureInfo.InvariantCulture)}{unit}（模拟值）";
                simulated.Add(new ManualSimulatedValueView(string.IsNullOrWhiteSpace(text) ? tagRef : text, tagRef, display, true));
                sb.Append($"<rect x=\"{x}\" y=\"{y}\" width=\"{w}\" height=\"{h}\" rx=\"6\" fill=\"#16243a\" stroke=\"#2f4563\"/>");
                sb.Append($"<text x=\"{x + 10}\" y=\"{y + 20}\" fill=\"#9fb6d4\" font-size=\"13\" font-family=\"sans-serif\">{Xml(text)}</text>");
                sb.Append($"<text x=\"{x + 10}\" y=\"{y + h - 14}\" fill=\"#34d399\" font-size=\"20\" font-family=\"sans-serif\">{Xml(display)}</text>");
                if (isInput) sb.Append($"<text x=\"{x + w - 54}\" y=\"{y + 20}\" fill=\"#f59e0b\" font-size=\"11\" font-family=\"sans-serif\">仅示意</text>");
            }
            else if (type == "button")
            {
                sb.Append($"<rect x=\"{x}\" y=\"{y}\" width=\"{w}\" height=\"{h}\" rx=\"6\" fill=\"#243a5a\" stroke=\"#3b5b86\"/>");
                sb.Append($"<text x=\"{x + 10}\" y=\"{y + h / 2 + 5}\" fill=\"#dbe7f7\" font-size=\"14\" font-family=\"sans-serif\">{Xml(text)}（仅示意）</text>");
            }
            else if (!string.IsNullOrWhiteSpace(text))
            {
                sb.Append($"<text x=\"{x}\" y=\"{y + 18}\" fill=\"#e6eefc\" font-size=\"15\" font-family=\"sans-serif\">{Xml(text)}</text>");
            }
            else
            {
                sb.Append($"<rect x=\"{x}\" y=\"{y}\" width=\"{w}\" height=\"{h}\" fill=\"none\" stroke=\"#2f4563\" stroke-dasharray=\"4 3\"/>");
            }
        }
        sb.Append($"<text x=\"24\" y=\"{height - 16}\" fill=\"#8fa6c4\" font-size=\"12\" font-family=\"sans-serif\">隔离副本 · 模拟值标注 · 不读取现场实时值 · 不执行控制</text>");
        sb.Append("</svg>");

        return new ManualScreenshotView(screen.Id.ToString(CultureInfo.InvariantCulture),
            $"{screen.Name}（隔离副本截图）", area, width, height, sb.ToString(), simulated,
            "隔离副本截图，数值为模拟值，仅用于操作手册说明，不连接现场设备");
    }

    private static bool TryProperty(JsonElement obj, string name, out JsonElement value)
    {
        foreach (var property in obj.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private static string GetString(JsonElement obj, string name, string fallback) =>
        TryProperty(obj, name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? fallback : fallback;

    private static double GetDouble(JsonElement obj, string name, double fallback) =>
        TryProperty(obj, name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) ? number : fallback;

    private static string Xml(string? text) => (text ?? "")
        .Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")
        .Replace("\"", "&quot;").Replace("'", "&apos;");

    public static string Sha256(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
