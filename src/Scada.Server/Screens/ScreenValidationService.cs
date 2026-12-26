using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Hmi;

namespace Scada.Server.Screens;

// 组态画面发布前自动检查：把结构校验、引用校验与新增的 12 类检查统一成
// 带规则编号 / 等级 / 图元定位信息的结果。检查只读取配置库，不修改任何画面状态：
// 检查本身失败时只返回阻断结果（由调用方取消发布），线上正在运行的已发布画面不受影响。
public class ScreenValidationService(HmiComponentCatalog? components = null)
{
    public HmiComponentCatalog? Catalog => components;
    // 单个画面订阅测点的建议上限（运行端经共享连接批量订阅，超过后实时刷新开销明显上升）。
    public const int MaxSubscribedTags = 200;
    // 同一位置“大量重叠”的判定：同一连通组内至少 5 个可见图元彼此高度重叠。
    public const int OverlapCrowdedThreshold = 5;
    // 两个图元的重叠面积达到较小图元面积的 80% 视为在同一位置严重重叠。
    public const double OverlapStrongRatio = 0.8;
    public const int MaxScreenVariables = 64;
    public const int MaxVariableValueLength = 500;

    private static readonly HashSet<string> BuiltInVariables = new(StringComparer.Ordinal) { "date", "time" };
    private static readonly HashSet<string> ValueRangeErrors = new(StringComparer.Ordinal)
    {
        "值无效", "值超出测点允许范围", "开关量只接受 0 或 1", "测点倍率或偏移无效，无法反算原始值",
        "工程量反算后超出设备数据类型范围", "工程量不能映射为整数寄存器值"
    };
    private static readonly Regex ExpressionPattern = new(@"\$\{([^{}]*)\}", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex VariableNamePattern = new(@"^[A-Za-z_][A-Za-z0-9_]{0,31}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex HexColorPattern = new("^#[0-9a-fA-F]{6}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public async Task<ScreenValidationResult> ValidateAsync(
        ConfigDbContext db, ScreenDocument document, int? selfId, CancellationToken cancellationToken,
        AccessContext? access = null)
    {
        var watch = Stopwatch.StartNew();
        var items = new List<ScreenValidationItem>();
        ScreenDocument? expanded = null;
        // 旧版本（v0）在进入结构校验前先自动迁移；不支持的更高版本保持原样，由结构规则明确拒绝。
        ScreenDocumentCodec.Migrate(document);

        // 1. 既有发布校验管线（结构、模板展开、引用对象、符号快照）保持权威；只按规则归类，不重复报错。
        try
        {
            var tags = await db.Tags.AsNoTracking().ToDictionaryAsync(x => x.Id, cancellationToken);
            var templates = await db.HmiLibrary.AsNoTracking().Where(x => x.Kind == "template")
                .Select(x => new TemplateGraphRow(x.Key, x.DocumentJson)).ToListAsync(cancellationToken);
            var publishedScreens = await db.ProcessScreens.AsNoTracking().Where(x => x.PublishedJson != null)
                .Select(x => new NavigationGraphRow(x.Id, x.PublishedName ?? x.Name, x.PublishedJson!)).ToListAsync(cancellationToken);
            Run(items, ScreenValidationRules.ComponentIncompatible, () => CheckComponentCompatibility(document, items));
            Run(items, ScreenValidationRules.ComponentCycle, () => CheckComponentCycles(document, templates, items));
            Run(items, ScreenValidationRules.ScreenNavigationCycle, () => CheckNavigationCycles(document, selfId, publishedScreens, items));
            var publication = await ScreenPublication.PrepareAsync(db, document, selfId, cancellationToken, access: access);
            expanded = publication.Document;
            AddClassified(items, publication.Issues, document, tags, warning: false);
            AddClassified(items, publication.Warnings, document, tags, warning: true);
            if (expanded is not null && components is not null)
            {
                var componentIssues = components.PinVersions(expanded, tags);
                var rule = ScreenValidationRules.Get(ScreenValidationRules.ComponentPackageInvalid);
                foreach (var issue in componentIssues.Distinct())
                    items.Add(new(rule.Id, rule.Title, rule.Severity, issue.NodeId ?? "", issue.Message));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var failed = ScreenValidationRules.Get(ScreenValidationRules.ValidationFailed);
            items.Add(new(failed.Id, failed.Title, failed.Severity, "", $"发布前检查执行失败：{ex.Message}"));
            return ScreenValidationResult.Create(items, watch.Elapsed, null);
        }

        // 2. 新增检查项：逐项隔离执行，任一检查项异常只记为该项失败（阻断发布），不影响其他检查项与已发布画面。
        var scan = expanded ?? document;
        Run(items, ScreenValidationRules.NodeOutsideCanvas, () => CheckRotatedOverflow(scan, items));
        Run(items, ScreenValidationRules.OverlapCrowded, () => CheckOverlap(scan, items));
        Run(items, ScreenValidationRules.TooManyTagSubscriptions, () => CheckSubscriptionVolume(scan, items));
        Run(items, ScreenValidationRules.ImageResourceMissing, () => CheckImages(scan, items));
        Run(items, ScreenValidationRules.FontColorAbnormal, () => CheckFontAndColor(document, items));
        Run(items, ScreenValidationRules.ExpressionUnknownVariable, () => CheckExpressions(document, items));
        Run(items, ScreenValidationRules.DevicePanelReferenceInvalid, () => CheckDevicePanels(scan, items));

        return ScreenValidationResult.Create(items, watch.Elapsed, expanded);
    }

    public sealed record TemplateGraphRow(string Key, string? DocumentJson);
    public sealed record NavigationGraphRow(int Id, string Name, string DocumentJson);

    // 组件兼容性（错误）：图元专用字段只能出现在声明了对应能力位的组件类型上。
    // 既有 ScreenValidator 负责取值合法性；本检查补齐“字段放错组件”的兼容性定位。
    protected virtual void CheckComponentCompatibility(ScreenDocument document, List<ScreenValidationItem> items)
    {
        var rule = ScreenValidationRules.Get(ScreenValidationRules.ComponentIncompatible);
        foreach (var node in document.Nodes ?? [])
        {
            if (node is null || string.IsNullOrWhiteSpace(node.Type) || !ScreenNodeRegistry.Specs.ContainsKey(node.Type)) continue;
            void Incompatible(string field, string capability)
            {
                if (items.Any(item => item.RuleId == rule.Id && item.NodeId == node.Id && item.Message.Contains(field, StringComparison.Ordinal)))
                    return;
                items.Add(new(rule.Id, rule.Title, rule.Severity, node.Id,
                    $"组件类型 {node.Type} 不兼容字段 {field}（需要 {capability} 能力），请移除该配置或更换组件类型"));
            }
            if (node.Tags is { Count: > 0 } && !ScreenNodeRegistry.Has(node.Type, ScreenNodeFeature.MultiTag))
                Incompatible("tags", "多测点");
            if (node.WindowSec is not null && !ScreenNodeRegistry.Has(node.Type, ScreenNodeFeature.Window))
                Incompatible("windowSec", "统计窗口");
            if (node.States is { Count: > 0 } && !ScreenNodeRegistry.Has(node.Type, ScreenNodeFeature.States))
                Incompatible("states", "状态映射");
            if (node.Animation is not null && !ScreenNodeRegistry.Has(node.Type, ScreenNodeFeature.Animation))
                Incompatible("animation", "矢量动画");
            if (node.Commands is { Count: > 0 } && !ScreenNodeRegistry.Has(node.Type, ScreenNodeFeature.PanelCommands))
                Incompatible("commands", "设备面板命令");
            if ((node.ReleaseValue is not null || node.PulseMs is not null || node.MaxHoldMs is not null)
                && !ScreenNodeRegistry.Has(node.Type, ScreenNodeFeature.Momentary))
                Incompatible("releaseValue/pulseMs/maxHoldMs", "点动或瞬时");
            if (node.RecipeTemplateId is not null && !ScreenNodeRegistry.Has(node.Type, ScreenNodeFeature.Recipe))
                Incompatible("recipeTemplateId", "配方控件");
            if (node.LineId is not null && !ScreenNodeRegistry.Has(node.Type, ScreenNodeFeature.OeeLine))
                Incompatible("lineId", "OEE 产线");
            if (node.ResetMode is not null && !ScreenNodeRegistry.Has(node.Type, ScreenNodeFeature.Reset))
                Incompatible("resetMode", "复位");
            if (node.SilenceMinutes is not null && !ScreenNodeRegistry.Has(node.Type, ScreenNodeFeature.Silence))
                Incompatible("silenceMinutes", "消音");
            if (node.GaugeBands is { Count: > 0 } && !ScreenNodeRegistry.Has(node.Type, ScreenNodeFeature.GaugeBand))
                Incompatible("gaugeBands", "仪表色带");
            if (node.Setpoint is not null && !ScreenNodeRegistry.Has(node.Type, ScreenNodeFeature.Setpoint))
                Incompatible("setpoint", "设定值标记");
            if (node.TableColumns is { Count: > 0 } && !ScreenNodeRegistry.Has(node.Type, ScreenNodeFeature.TableColumns))
                Incompatible("tableColumns", "表格列");
            if (node.ChartOptions is not null && !ScreenNodeRegistry.Has(node.Type, ScreenNodeFeature.ChartOptions))
                Incompatible("chartOptions", "图表选项");
            if (node.Bindings is { Count: > 0 } && !ScreenNodeRegistry.Has(node.Type, ScreenNodeFeature.TemplateInstance))
                Incompatible("bindings", "模板实例");
            if (node.TemplateKey is not null && !ScreenNodeRegistry.Has(node.Type, ScreenNodeFeature.TemplateInstance))
                Incompatible("templateKey", "模板实例");
            if (node.Params is { Count: > 0 } && !ScreenNodeRegistry.Has(node.Type, ScreenNodeFeature.TemplateInstance))
                Incompatible("params", "模板实例");
            if (node.Symbol is not null && !ScreenNodeRegistry.Has(node.Type, ScreenNodeFeature.Symbol))
                Incompatible("symbol", "图库符号");
        }
    }

    // 组件循环引用（错误）：模板定义中再次引用自身或形成 A→B→A 的模板依赖链时，
    // 发布/展开无法得到有限结果；定位到引用环的模板实例。
    protected virtual void CheckComponentCycles(
        ScreenDocument document,
        IReadOnlyList<TemplateGraphRow> templates,
        List<ScreenValidationItem> items)
    {
        var graph = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var row in templates)
        {
            var refs = new List<string>();
            if (ScreenDocumentCodec.TryParse(row.DocumentJson, false, out var templateDoc, out _, out _))
                foreach (var node in templateDoc.Nodes ?? [])
                    if (node?.Type == "template" && !string.IsNullOrWhiteSpace(node.TemplateKey) && !refs.Contains(node.TemplateKey))
                        refs.Add(node.TemplateKey);
            graph[row.Key] = refs;
        }
        var cycles = new List<string[]>();
        var state = new Dictionary<string, int>(StringComparer.Ordinal);
        var stack = new List<string>();
        void Visit(string key)
        {
            if (state.TryGetValue(key, out var current))
            {
                if (current == 1)
                {
                    var start = stack.IndexOf(key);
                    if (start >= 0)
                    {
                        var cycle = stack.Skip(start).Append(key).ToArray();
                        if (!cycles.Any(existing => existing.SequenceEqual(cycle, StringComparer.Ordinal)))
                            cycles.Add(cycle);
                    }
                }
                return;
            }
            state[key] = 1;
            stack.Add(key);
            foreach (var next in graph.GetValueOrDefault(key) ?? [])
                if (graph.ContainsKey(next)) Visit(next);
            stack.RemoveAt(stack.Count - 1);
            state[key] = 2;
        }
        foreach (var key in graph.Keys) Visit(key);
        if (cycles.Count == 0) return;

        var affected = cycles.SelectMany(cycle => cycle).ToHashSet(StringComparer.Ordinal);
        var rule = ScreenValidationRules.Get(ScreenValidationRules.ComponentCycle);
        var reported = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in document.Nodes ?? [])
        {
            if (node?.Type != "template" || string.IsNullOrWhiteSpace(node.TemplateKey) || !affected.Contains(node.TemplateKey)) continue;
            var cycle = cycles.First(item => item.Contains(node.TemplateKey, StringComparer.Ordinal));
            var message = $"组件循环引用：{string.Join(" → ", cycle)}（模板实例“{node.TemplateKey}”无法完成展开）";
            if (!reported.Add(node.Id + "\u001f" + message)) continue;
            items.Add(new(rule.Id, rule.Title, rule.Severity, node.Id, message));
        }
    }

    // 画面跳转循环（警告）：A→B→A 或 A→B→C→B；运行端可进入但缺少自然返回路径，
    // 不直接阻断（菜单型画面经常双向跳转），由发布确认提示组态人员核对。
    protected virtual void CheckNavigationCycles(
        ScreenDocument document,
        int? selfId,
        IReadOnlyList<NavigationGraphRow> publishedScreens,
        List<ScreenValidationItem> items)
    {
        var startId = selfId ?? -1;
        var names = new Dictionary<int, string>();
        var edges = new Dictionary<int, List<(int Target, string NodeId)>>();
        foreach (var row in publishedScreens)
        {
            names[row.Id] = row.Name;
            if (!ScreenDocumentCodec.TryParse(row.DocumentJson, false, out var parsed, out _, out _)) continue;
            edges[row.Id] = NavigationEdges(parsed);
        }
        names[startId] = names.GetValueOrDefault(startId, "当前画面");
        edges[startId] = NavigationEdges(document);

        var rule = ScreenValidationRules.Get(ScreenValidationRules.ScreenNavigationCycle);
        var cycles = new List<int[]>();
        var state = new Dictionary<int, int>();
        var path = new List<int>();
        void Visit(int screenId)
        {
            if (state.TryGetValue(screenId, out var current))
            {
                if (current == 1)
                {
                    var existing = path.IndexOf(screenId);
                    if (existing >= 0)
                    {
                        var cycle = path.Skip(existing).Append(screenId).ToArray();
                        if (!cycles.Any(item => item.SequenceEqual(cycle)))
                            cycles.Add(cycle);
                    }
                }
                return;
            }
            if (path.Count >= 128) return;
            state[screenId] = 1;
            path.Add(screenId);
            foreach (var edge in edges.GetValueOrDefault(screenId) ?? [])
                Visit(edge.Target);
            path.RemoveAt(path.Count - 1);
            state[screenId] = 2;
        }
        Visit(startId);
        if (cycles.Count == 0) return;

        var currentNodes = (document.Nodes ?? []).Where(node =>
            node is not null && node.Action?.Type is ("navigate" or "popup") && node.Action.ScreenId is > 0).ToList();
        foreach (var cycle in cycles)
        {
            var text = string.Join(" → ", cycle.Select(id => $"{names.GetValueOrDefault(id, $"#{id}")} (#{id})"));
            var nodeId = currentNodes.FirstOrDefault(node => cycle.Contains(node.Action!.ScreenId!.Value))?.Id
                ?? currentNodes.FirstOrDefault()?.Id ?? "";
            items.Add(new(rule.Id, rule.Title, rule.Severity, nodeId,
                $"画面跳转存在循环引用：{text}；运行端可能缺少自然返回路径，请确认菜单或返回入口"));
        }
    }

    private static List<(int Target, string NodeId)> NavigationEdges(ScreenDocument document)
    {
        var result = new List<(int Target, string NodeId)>();
        foreach (var node in document.Nodes ?? [])
        {
            if (node is null || node.Action?.Type is not ("navigate" or "popup")) continue;
            if (node.Action.ScreenId is int target && target > 0)
                result.Add((target, node.Id));
        }
        return result;
    }

    private static void Run(List<ScreenValidationItem> items, string ruleId, Action check)
    {
        var before = items.Count;
        try { check(); }
        catch (Exception ex)
        {
            // 规则半途失败时不保留不完整的结果，只保留一条明确的失败项。
            if (items.Count > before) items.RemoveRange(before, items.Count - before);
            var rule = ScreenValidationRules.Get(ruleId);
            // 检查项本身执行失败必须阻断发布，因此固定记为错误等级，而不是沿用该规则平时的警告等级。
            items.Add(new(rule.Id, rule.Title, ScreenValidationSeverities.Error, "", $"检查项“{rule.Title}”执行失败：{ex.Message}"));
        }
    }

    private static void AddClassified(
        List<ScreenValidationItem> items, IReadOnlyList<ScreenIssue> issues, ScreenDocument document,
        IReadOnlyDictionary<int, Tag> tags, bool warning)
    {
        foreach (var issue in issues)
        {
            var node = FindNode(document, issue.NodeId);
            var rule = Classify(issue, node, warning, tags);
            var severity = warning ? ScreenValidationSeverities.Warning : ScreenValidationSeverities.Error;
            items.Add(new(rule.Id, rule.Title, severity, issue.NodeId ?? "", issue.Message ?? "", issue.Category));
        }
    }

    private static ScreenNode? FindNode(ScreenDocument document, string? nodeId)
    {
        if (string.IsNullOrEmpty(nodeId)) return null;
        var nodes = document.Nodes ?? [];
        var exact = nodes.FirstOrDefault(node => node is not null && node.Id == nodeId);
        if (exact is not null) return exact;
        // 模板展开后的内部图元编号为“实例--内部”，归属到可编辑的模板实例。
        var separator = nodeId.IndexOf(ScreenExpander.Separator, StringComparison.Ordinal);
        if (separator <= 0) return null;
        var owner = nodeId[..separator];
        return nodes.FirstOrDefault(node => node is not null && node.Id == owner && node.TemplateKey is not null);
    }

    private static ScreenValidationRule Classify(ScreenIssue issue, ScreenNode? node, bool warning, IReadOnlyDictionary<int, Tag> tags)
    {
        var message = StripTemplatePrefix(issue.Message ?? "");
        if (warning)
        {
            if (issue.Category == ScreenIssueCategories.UnitMismatch) return ScreenValidationRules.Get(ScreenValidationRules.UnitMismatch);
            if (issue.Category == ScreenIssueCategories.HiddenAction) return ScreenValidationRules.Get(ScreenValidationRules.HiddenAction);
            if (issue.Category == ScreenIssueCategories.RestrictedNavigation) return ScreenValidationRules.Get(ScreenValidationRules.RestrictedNavigation);
            if (message.Contains("OEE 产线", StringComparison.Ordinal)) return ScreenValidationRules.Get(ScreenValidationRules.OeeLineUnavailable);
            return ScreenValidationRules.Get(ScreenValidationRules.Advisory);
        }
        if (message.Contains("设备面板命令", StringComparison.Ordinal)) return ScreenValidationRules.Get(ScreenValidationRules.DevicePanelReferenceInvalid);
        if (node?.Type == "equipment-panel" && issue.Category == ScreenIssueCategories.MissingBinding) return ScreenValidationRules.Get(ScreenValidationRules.DevicePanelReferenceInvalid);
        if (issue.Category == ScreenIssueCategories.MissingBinding)
        {
            if (message.StartsWith("模板占位符未绑定", StringComparison.Ordinal) || message == "动作必须绑定可写测点")
                return ScreenValidationRules.Get(ScreenValidationRules.StructureInvalid);
            return ScreenValidationRules.Get(ScreenValidationRules.TagDeleted);
        }
        if (issue.Category == ScreenIssueCategories.NonWritable) return ScreenValidationRules.Get(ScreenValidationRules.ControlReadOnlyTag);
        if (message.Contains("释放值", StringComparison.Ordinal) || message.Contains("最长保持时间", StringComparison.Ordinal) || message.Contains("脉冲宽度", StringComparison.Ordinal)
            || (node is { Type: "jog" or "pulse" } && IsReleaseRangeError(node, message, tags)))
            return ScreenValidationRules.Get(ScreenValidationRules.MomentaryReleaseMissing);
        if (ValueRangeErrors.Contains(message)) return ScreenValidationRules.Get(ScreenValidationRules.ControlValueOutOfRange);
        if (message.Contains("目标画面不存在或尚未发布", StringComparison.Ordinal)) return ScreenValidationRules.Get(ScreenValidationRules.NavigationTargetMissing);
        if (message.Contains("外部地址", StringComparison.Ordinal) || message.StartsWith("图片地址必须为", StringComparison.Ordinal))
            return ScreenValidationRules.Get(ScreenValidationRules.ImageResourceMissing);
        return ScreenValidationRules.Get(ScreenValidationRules.StructureInvalid);
    }

    private static string StripTemplatePrefix(string message)
    {
        if (!message.StartsWith("模板内 ", StringComparison.Ordinal)) return message;
        var separator = message.IndexOf('：');
        return separator > 0 ? message[(separator + 1)..] : message;
    }

    // 点动/瞬时按钮的释放值超出测点允许范围时，ScreenValidator 复用 CommandValuePolicy 的通用报错文案；
    // 结合节点配置重新判断该条报错是否来自释放值，避免把释放配置问题误归到普通写入值越界。
    private static bool IsReleaseRangeError(ScreenNode node, string message, IReadOnlyDictionary<int, Tag> tags)
    {
        if (node.ReleaseValue is not double releaseValue || node.Action?.TagId is not int tagId) return false;
        if (!tags.TryGetValue(tagId, out var tag)) return false;
        return !CommandValuePolicy.TryGetRawValue(tag, releaseValue, out _, out var error) && error == message;
    }

    // 图元超出画布（警告）：结构校验已拒绝轴对齐越界；旋转后的图元外接框可能越界但尺寸仍在画布内，这里补出警告。
    protected virtual void CheckRotatedOverflow(ScreenDocument document, List<ScreenValidationItem> items)
    {
        var alreadyReported = items
            .Where(item => item.IsError && item.Message.Contains("超出画布", StringComparison.Ordinal))
            .Select(item => item.NodeId)
            .ToHashSet(StringComparer.Ordinal);
        var rule = ScreenValidationRules.Get(ScreenValidationRules.NodeOutsideCanvas);
        foreach (var node in document.Nodes ?? [])
        {
            if (node is null || node.Hidden == true) continue;
            if (!double.IsFinite(node.Rotation) || Math.Abs(node.Rotation % 360) < 0.001) continue;
            if (alreadyReported.Contains(node.Id)) continue;
            var (minX, minY, maxX, maxY) = RotatedBounds(node);
            if (minX >= -0.01 && minY >= -0.01 && maxX <= document.Width + 0.01 && maxY <= document.Height + 0.01) continue;
            items.Add(new(rule.Id, rule.Title, rule.Severity, node.Id, "图元旋转后超出画布边界"));
        }
    }

    private static (double MinX, double MinY, double MaxX, double MaxY) RotatedBounds(ScreenNode node)
    {
        var centerX = node.X + node.Width / 2;
        var centerY = node.Y + node.Height / 2;
        var radians = node.Rotation * Math.PI / 180;
        var cos = Math.Cos(radians);
        var sin = Math.Sin(radians);
        var halfWidth = node.Width / 2;
        var halfHeight = node.Height / 2;
        (double Dx, double Dy)[] corners = [(-halfWidth, -halfHeight), (halfWidth, -halfHeight), (halfWidth, halfHeight), (-halfWidth, halfHeight)];
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (var (dx, dy) in corners)
        {
            var x = centerX + dx * cos - dy * sin;
            var y = centerY + dx * sin + dy * cos;
            minX = Math.Min(minX, x);
            minY = Math.Min(minY, y);
            maxX = Math.Max(maxX, x);
            maxY = Math.Max(maxY, y);
        }
        return (minX, minY, maxX, maxY);
    }

    // 同一位置存在大量重叠图元（警告）：按 X 排序扫描 + 并查集分组，避免 O(n²) 全量两两比较。
    protected virtual void CheckOverlap(ScreenDocument document, List<ScreenValidationItem> items)
    {
        var nodes = new List<(ScreenNode Node, int Order)>();
        var order = 0;
        foreach (var node in document.Nodes ?? [])
        {
            order++;
            if (node is null || node.Hidden == true || node.Type is "polyline" or "pipe") continue;
            if (!double.IsFinite(node.X) || !double.IsFinite(node.Y) || !double.IsFinite(node.Width) || !double.IsFinite(node.Height)
                || node.Width <= 0 || node.Height <= 0) continue;
            nodes.Add((node, order));
        }
        if (nodes.Count < OverlapCrowdedThreshold) return;
        var sorted = nodes.OrderBy(item => item.Node.X).ThenBy(item => item.Order).ToList();
        var parent = Enumerable.Range(0, sorted.Count).ToArray();
        int Find(int index)
        {
            while (parent[index] != index) { parent[index] = parent[parent[index]]; index = parent[index]; }
            return index;
        }
        void Union(int left, int right)
        {
            left = Find(left); right = Find(right);
            if (left != right) parent[right] = left;
        }
        for (var i = 0; i < sorted.Count; i++)
        {
            var a = sorted[i].Node;
            for (var j = i + 1; j < sorted.Count; j++)
            {
                var b = sorted[j].Node;
                if (b.X >= a.X + a.Width - 0.01) break;
                if (StrongOverlap(a, b)) Union(i, j);
            }
        }
        var rule = ScreenValidationRules.Get(ScreenValidationRules.OverlapCrowded);
        foreach (var group in Enumerable.Range(0, sorted.Count).GroupBy(Find).Select(g => g.Select(index => sorted[index]).OrderBy(item => item.Order).ToList()))
        {
            if (group.Count < OverlapCrowdedThreshold) continue;
            var sample = string.Join("、", group.Take(5).Select(item => item.Node.Id));
            if (group.Count > 5) sample += " 等";
            items.Add(new(rule.Id, rule.Title, rule.Severity, group[0].Node.Id,
                $"同一位置有 {group.Count} 个图元严重重叠（{sample}），请检查是否重复或移开"));
        }
    }

    private static bool StrongOverlap(ScreenNode a, ScreenNode b)
    {
        var width = Math.Min(a.X + a.Width, b.X + b.Width) - Math.Max(a.X, b.X);
        if (width <= 0) return false;
        var height = Math.Min(a.Y + a.Height, b.Y + b.Height) - Math.Max(a.Y, b.Y);
        if (height <= 0) return false;
        return width * height >= OverlapStrongRatio * Math.Min(a.Width * a.Height, b.Width * b.Height);
    }

    // 单个页面订阅测点过多（警告）：统计展开后文档实际订阅的去重测点数（与运行端 boundIds 同一组来源）。
    protected virtual void CheckSubscriptionVolume(ScreenDocument document, List<ScreenValidationItem> items)
    {
        var all = new HashSet<int>();
        string? heaviestNode = null;
        var heaviestCount = 0;
        foreach (var node in document.Nodes ?? [])
        {
            if (node is null) continue;
            var own = new HashSet<int>();
            foreach (var id in NodeTagIds(node)) own.Add(id);
            if (own.Count == 0) continue;
            all.UnionWith(own);
            if (own.Count > heaviestCount) { heaviestCount = own.Count; heaviestNode = node.Id; }
        }
        if (all.Count <= MaxSubscribedTags) return;
        var rule = ScreenValidationRules.Get(ScreenValidationRules.TooManyTagSubscriptions);
        items.Add(new(rule.Id, rule.Title, rule.Severity, heaviestNode ?? "",
            $"单个画面订阅了 {all.Count} 个测点，超过建议上限 {MaxSubscribedTags} 个，可能影响运行端实时刷新性能"));
    }

    private static IEnumerable<int> NodeTagIds(ScreenNode node)
    {
        if (node.TagId is int tagId && tagId > 0) yield return tagId;
        if (node.AlarmTagId is int alarmTagId && alarmTagId > 0) yield return alarmTagId;
        if (node.Animation?.TagId is int animationTagId && animationTagId > 0) yield return animationTagId;
        if (node.Action?.TagId is int actionTagId && actionTagId > 0) yield return actionTagId;
        if (node.Tags is not null) foreach (var id in node.Tags) if (id > 0) yield return id;
        if (node.Bindings is not null) foreach (var binding in node.Bindings) if (binding?.TagId is int bindingTagId && bindingTagId > 0) yield return bindingTagId;
        if (node.ComponentBindings is not null) foreach (var binding in node.ComponentBindings) if (binding?.TagId is int componentTagId && componentTagId > 0) yield return componentTagId;
        if (node.Commands is not null) foreach (var command in node.Commands) if (command?.TagId is int commandTagId && commandTagId > 0) yield return commandTagId;
    }

    // 图片资源不存在（错误）：既有的图片地址错误已归类，这里补出“未设置图片”与 data URI 数据损坏。
    protected virtual void CheckImages(ScreenDocument document, List<ScreenValidationItem> items)
    {
        var rule = ScreenValidationRules.Get(ScreenValidationRules.ImageResourceMissing);
        foreach (var node in document.Nodes ?? [])
        {
            if (node is null || node.Type != "image") continue;
            if (items.Any(item => item.RuleId == rule.Id && item.NodeId == node.Id)) continue;
            var text = node.Text?.Trim() ?? "";
            if (text.Length == 0)
            {
                items.Add(new(rule.Id, rule.Title, rule.Severity, node.Id, "图片资源不存在：图元未设置图片"));
                continue;
            }
            if (!text.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)) continue;
            var comma = text.IndexOf(',');
            if (comma <= 0 || !text[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase) || !ValidBase64(text.AsSpan(comma + 1)))
                items.Add(new(rule.Id, rule.Title, rule.Severity, node.Id, "图片资源不存在：本地图片数据无效或已损坏"));
        }
    }

    private static bool ValidBase64(ReadOnlySpan<char> payload)
    {
        if (payload.Length == 0 || payload.Length % 4 != 0) return false;
        var padding = 0;
        for (var index = 0; index < payload.Length; index++)
        {
            var value = payload[index];
            if (value == '=')
            {
                padding++;
                if (padding > 2 || index < payload.Length - padding) return false;
                continue;
            }
            if (padding > 0) return false;
            if (value is not (>= 'A' and <= 'Z') && value is not (>= 'a' and <= 'z') && value is not (>= '0' and <= '9') && value != '+' && value != '/')
                return false;
        }
        return true;
    }

    // 字体或颜色配置异常（警告）：未定义样式类、样式类颜色/字号非法、文字与画布背景对比度过低。
    protected virtual void CheckFontAndColor(ScreenDocument document, List<ScreenValidationItem> items)
    {
        var rule = ScreenValidationRules.Get(ScreenValidationRules.FontColorAbnormal);
        void Warn(string nodeId, string message) => items.Add(new(rule.Id, rule.Title, rule.Severity, nodeId, message));

        var classes = document.StyleClasses;
        if (classes is not null)
        {
            foreach (var (name, style) in classes)
            {
                if (style is null) { Warn("", "样式类配置为空，运行时将被忽略"); continue; }
                if (style.Color is string color && !HexColorPattern.IsMatch(color))
                    Warn("", $"样式类“{name}”的颜色配置无效，运行时将忽略该颜色");
                if (style.ActiveColor is string activeColor && !HexColorPattern.IsMatch(activeColor))
                    Warn("", $"样式类“{name}”的激活颜色配置无效，运行时将忽略该颜色");
                if (style.FontSize is double fontSize && (!double.IsFinite(fontSize) || fontSize < 8 || fontSize > 96))
                    Warn("", $"样式类“{name}”的字号配置异常，须在 8 至 96 之间");
            }
        }
        var background = document.Background;
        var hasBackground = background is not null && HexColorPattern.IsMatch(background);
        foreach (var node in document.Nodes ?? [])
        {
            if (node is null || node.Hidden == true) continue;
            ScreenStyleClass? style = null;
            if (!string.IsNullOrEmpty(node.StyleClass))
            {
                if (classes is null || !classes.TryGetValue(node.StyleClass, out style) || style is null)
                {
                    Warn(node.Id, $"样式类“{node.StyleClass}”不存在，运行时将回退到图元自身样式");
                    style = null;
                }
            }
            if (node.Type != "text" || string.IsNullOrWhiteSpace(node.Text) || !hasBackground) continue;
            var ink = style?.Color is string styleColor && HexColorPattern.IsMatch(styleColor) ? styleColor : node.Color;
            if (ink is null || !HexColorPattern.IsMatch(ink)) continue;
            var contrast = ContrastRatio(ink, background!);
            if (contrast >= 2.0) continue;
            Warn(node.Id, $"文字图元颜色与画布背景对比度过低（{contrast.ToString("0.0", CultureInfo.InvariantCulture)}:1），运行时可能难以辨认");
        }
    }

    private static double ContrastRatio(string first, string second)
    {
        var a = Luminance(first);
        var b = Luminance(second);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private static double Luminance(string hex)
    {
        double Channel(int offset)
        {
            var value = int.Parse(hex.AsSpan(offset, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255d;
            return value <= 0.03928 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(1) + 0.7152 * Channel(3) + 0.0722 * Channel(5);
    }

    // 表达式引用不存在的变量（错误）：文本中的 ${变量名} 只允许引用画面变量或内置变量 date / time。
    protected virtual void CheckExpressions(ScreenDocument document, List<ScreenValidationItem> items)
    {
        var rule = ScreenValidationRules.Get(ScreenValidationRules.ExpressionUnknownVariable);
        void Fail(string nodeId, string message) => items.Add(new(rule.Id, rule.Title, rule.Severity, nodeId, message));

        var defined = new HashSet<string>(BuiltInVariables, StringComparer.Ordinal);
        if (document.Variables is { } variables)
        {
            if (variables.Count > MaxScreenVariables)
                Fail("", $"画面变量过多：最多 {MaxScreenVariables} 个");
            foreach (var (rawName, value) in variables)
            {
                var name = rawName ?? "";
                if (!VariableNamePattern.IsMatch(name)) { Fail("", $"画面变量名无效：{name}"); continue; }
                defined.Add(name);
                if (value is null) Fail("", $"画面变量“{name}”缺少取值");
                else if (value.Length > MaxVariableValueLength) Fail("", $"画面变量“{name}”的取值超过 {MaxVariableValueLength} 个字符");
            }
        }
        foreach (var node in document.Nodes ?? [])
        {
            if (node is null || node.Type == "image") continue;
            var texts = new List<string>();
            if (!string.IsNullOrEmpty(node.Text)) texts.Add(node.Text);
            if (node.Texts is not null)
                foreach (var value in node.Texts.Values)
                    if (!string.IsNullOrEmpty(value)) texts.Add(value);
            var reported = new HashSet<string>(StringComparer.Ordinal);
            foreach (var text in texts)
            {
                foreach (Match match in ExpressionPattern.Matches(text))
                {
                    var name = match.Groups[1].Value.Trim();
                    if (!VariableNamePattern.IsMatch(name))
                    {
                        if (reported.Add("__format__")) Fail(node.Id, "表达式格式无效，请用美元符号加花括号引用变量名");
                        continue;
                    }
                    if (!defined.Contains(name) && reported.Add(name)) Fail(node.Id, $"表达式引用了不存在的变量：{name}");
                }
            }
        }
    }

    // 设备面板引用失效（错误）：既有校验已覆盖命令/测点引用；这里补出完全未绑定测点且没有任何命令的空面板。
    protected virtual void CheckDevicePanels(ScreenDocument document, List<ScreenValidationItem> items)
    {
        var rule = ScreenValidationRules.Get(ScreenValidationRules.DevicePanelReferenceInvalid);
        foreach (var node in document.Nodes ?? [])
        {
            if (node is null || node.Type != "equipment-panel") continue;
            if (node.TagId is > 0 || node.Commands is { Count: > 0 }) continue;
            if (items.Any(item => item.RuleId == rule.Id && item.NodeId == node.Id)) continue;
            items.Add(new(rule.Id, rule.Title, rule.Severity, node.Id, "设备面板未绑定测点或命令，引用失效"));
        }
    }
}
