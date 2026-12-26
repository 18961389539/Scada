using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Endpoints;
using Scada.Server.Hmi;

namespace Scada.Server.Screens;

internal sealed record ScreenPublicationResult(ScreenDocument? Document, IReadOnlyList<ScreenIssue> Issues, IReadOnlyList<ScreenIssue> Warnings);

// 图元升级预览：用指定版本（草稿或历史版本）的符号/模板替换当前图库内容，不写库。
internal sealed record ScreenLibraryOverride(
    string Kind, string Key, int? Version, string? Svg, string? DocumentJson, string? PlaceholdersJson, double Width, double Height);

internal static class ScreenPublication
{
    internal const string RepublishMessage = "此画面的旧发布版本未固化图库，请由组态人员重新发布后再运行或控制";

    internal static bool RequiresRepublish(ScreenDocument document) => (document.Nodes ?? []).Any(node =>
        node?.Type == "template" || node?.Symbol is { } symbol && symbol.StartsWith("user:", StringComparison.Ordinal)
        && (document.SymbolAssets is null || !document.SymbolAssets.ContainsKey(symbol)));

    internal static async Task<ScreenPublicationResult> PrepareAsync(ConfigDbContext db, ScreenDocument document, int? selfId, CancellationToken ct, ScreenLibraryOverride? libraryOverride = null, AccessContext? access = null)
    {
        var tags = await db.Tags.AsNoTracking().ToDictionaryAsync(x => x.Id, ct);
        var ids = (await db.ProcessScreens.Where(x => x.PublishedJson != null).Select(x => x.Id).ToListAsync(ct)).ToHashSet();
        if (selfId is int id) ids.Add(id);
        // 发布前集中检查：阻断项之外，单位不一致、隐藏控件动作与受权限限制的跳转一并列出；
        // 即使存在阻断项也返回这些提示，避免用户逐项保存才看到全部问题。
        var warnings = AdvisoryWarnings(document, tags).ToList();
        if (access is not null) await AddRestrictedNavigationWarningsAsync(db, document, access.AreasWith(Permission.View), warnings, ct);
        var issues = ScreenValidator.Validate(document, tags, ids).ToList();
        if (issues.Count > 0) return new(null, issues, warnings.Distinct().ToList());
        var lookup = await HmiLibraryEndpoints.LookupAsync(db, ct);
        if (libraryOverride is { Kind: "template" })
        {
            var baseLookup = lookup;
            var templateDoc = ScreenDocumentCodec.Parse(libraryOverride.DocumentJson ?? "{}");
            var definition = new HmiTemplateDefinition(
                libraryOverride.Key,
                libraryOverride.Version ?? 0,
                libraryOverride.Width,
                libraryOverride.Height,
                templateDoc.Nodes ?? [],
                JsonSerializer.Deserialize<List<string>>(libraryOverride.PlaceholdersJson ?? "[]", HmiLibraryEndpoints.Json) ?? []);
            lookup = (key, version) => string.Equals(key, libraryOverride.Key, StringComparison.Ordinal)
                ? definition
                : baseLookup(key, version);
        }
        issues.AddRange(ScreenExpander.InstanceIssues(document, lookup));
        if (issues.Count > 0) return new(null, issues, warnings.Distinct().ToList());
        var expanded = ScreenExpander.Expand(document, lookup);
        expanded.SourceVersions = (document.Nodes ?? []).Where(node => node?.Type == "template" && node.TemplateKey is not null)
            .GroupBy(node => node.TemplateKey!)
            .ToDictionary(group => group.Key, group => lookup(group.Key, group.First().TemplateVersion)?.Version ?? 0);
        FreezeTemplateConnections(document, expanded);
        foreach (var issue in ScreenValidator.Validate(expanded, tags, ids, expandedDocument: true))
        {
            var separator = issue.NodeId.IndexOf(ScreenExpander.Separator, StringComparison.Ordinal);
            issues.Add(separator < 0 ? issue : new ScreenIssue(issue.NodeId[..separator], $"模板内 {issue.NodeId[(separator + 2)..]}：{issue.Message}") { Category = issue.Category });
        }
        issues.AddRange(await ScriptJobIssuesAsync(db, expanded, ct));
        if (document.AllowExternalImages != true)
            foreach (var node in expanded.Nodes.Where(node => node.Type == "image" && IsExternalImage(node.Text)))
                issues.Add(new(node.Id, "图片使用外部地址；请上传本地图片，或在画布设置中允许外部图片"));
        foreach (var warning in AdvisoryWarnings(expanded, tags))
        {
            var separator = warning.NodeId.IndexOf(ScreenExpander.Separator, StringComparison.Ordinal);
            warnings.Add(separator < 0 ? warning : warning with { NodeId = warning.NodeId[..separator], Message = $"模板内 {warning.NodeId[(separator + 2)..]}：{warning.Message}" });
        }
        var references = await ReferenceIssuesAsync(db, expanded, ct);
        issues.AddRange(references.Issues);
        warnings.AddRange(references.Warnings);
        var symbolKeys = expanded.Nodes.Select(node => node.Symbol).OfType<string>()
            .Where(symbol => symbol.StartsWith("user:", StringComparison.Ordinal)).Distinct().ToList();
        if (symbolKeys.Count > 0)
        {
            var keys = symbolKeys.Select(symbol => symbol[5..]).ToList();
            var symbols = await db.HmiLibrary.AsNoTracking().Where(x => x.Kind == "symbol" && keys.Contains(x.Key)).ToDictionaryAsync(x => $"user:{x.Key}", ct);
            expanded.SymbolAssets = [];
            foreach (var key in symbolKeys)
            {
                if (libraryOverride is { Kind: "symbol" } && key == $"user:{libraryOverride.Key}" && libraryOverride.Svg is not null)
                    expanded.SymbolAssets.Add(key, libraryOverride.Svg);
                else if (!symbols.TryGetValue(key, out var item) || item.Svg is null)
                    issues.Add(new("", $"图库符号 {key} 不存在"));
                else expanded.SymbolAssets.Add(key, item.Svg);
            }
            issues.AddRange(ValidateAssets(expanded));
        }
        return new(issues.Count == 0 ? expanded : null, issues.Distinct().ToList(), warnings.Distinct().ToList());
    }

    internal static async Task<IReadOnlyList<ScreenIssue>> ValidatePublishedAsync(ConfigDbContext db, ScreenDocument document, int? selfId, CancellationToken ct,
        HmiComponentCatalog? components = null)
    {
        if (RequiresRepublish(document)) return [new("", RepublishMessage)];
        var tags = await db.Tags.AsNoTracking().ToDictionaryAsync(x => x.Id, ct);
        var ids = (await db.ProcessScreens.Where(x => x.PublishedJson != null).Select(x => x.Id).ToListAsync(ct)).ToHashSet();
        if (selfId is int id) ids.Add(id);
        var issues = ScreenValidator.Validate(document, tags, ids, publishedDocument: true, expandedDocument: true).Concat(ValidateAssets(document)).ToList();
        if (components is not null)
            foreach (var node in document.Nodes ?? [])
                if (node?.Type == "component")
                    issues.AddRange(components.ValidateNode(node, tags).Select(issue => new ScreenIssue(node.Id, issue.Message)));
        issues.AddRange((await ReferenceIssuesAsync(db, document, ct)).Issues);
        return issues;
    }

    // 发布前的集中检查提示（不阻断发布，但需要组态人员确认）：单位不一致与隐藏控件仍关联动作。
    internal static IReadOnlyList<ScreenIssue> AdvisoryWarnings(ScreenDocument document, IReadOnlyDictionary<int, Tag> tags)
    {
        var warnings = new List<ScreenIssue>();
        foreach (var node in document.Nodes ?? [])
        {
            if (node is null) continue;
            if (node.TagId is int tagId && tags.TryGetValue(tagId, out var tag))
            {
                var nodeUnit = node.Unit?.Trim();
                var tagUnit = tag.Unit?.Trim();
                if (!string.IsNullOrEmpty(nodeUnit) && !string.IsNullOrEmpty(tagUnit)
                    && !string.Equals(nodeUnit, tagUnit, StringComparison.OrdinalIgnoreCase))
                    warnings.Add(new(node.Id, $"单位不一致：图元单位为“{nodeUnit}”，测点“{tag.Name}”单位为“{tagUnit}”") { Category = ScreenIssueCategories.UnitMismatch });
            }
            if (node.Hidden == true && HasControlAction(node))
                warnings.Add(new(node.Id, "隐藏控件仍关联动作，运行端不会显示该图元，动作无法触达") { Category = ScreenIssueCategories.HiddenAction });
        }
        return warnings;
    }

    private static bool HasControlAction(ScreenNode node) => node.Action?.Type is not (null or "none") || node.Commands is { Count: > 0 };

    // 跳转目标位于当前账号没有查看权限的区域时提示：动作本身可用，但部分运行账号会被区域权限挡住。
    private static async Task AddRestrictedNavigationWarningsAsync(ConfigDbContext db, ScreenDocument document, IReadOnlySet<int>? viewAreas, List<ScreenIssue> warnings, CancellationToken ct)
    {
        if (viewAreas is null) return;
        var jumps = (document.Nodes ?? []).Where(node => node is not null && node.Action?.Type is "navigate" or "popup" && node.Action.ScreenId is > 0).ToList();
        if (jumps.Count == 0) return;
        var ids = jumps.Select(node => node.Action!.ScreenId!.Value).Distinct().ToArray();
        var targets = await db.ProcessScreens.AsNoTracking().Where(x => ids.Contains(x.Id))
            .Select(x => new { x.Id, x.Name, x.PublishedName, x.AreaId, Published = x.PublishedJson != null }).ToListAsync(ct);
        var areas = await db.Areas.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        foreach (var node in jumps)
        {
            var target = targets.FirstOrDefault(x => x.Id == node.Action!.ScreenId!.Value);
            // 目标画面不存在或未发布属于阻断项，由 ScreenValidator 报告，避免重复。
            if (target is null || !target.Published) continue;
            if (target.AreaId is not int area || viewAreas.Contains(area)) continue;
            var targetName = string.IsNullOrWhiteSpace(target.PublishedName) ? target.Name : target.PublishedName;
            var areaName = areas.GetValueOrDefault(area, $"#{area}");
            warnings.Add(new(node.Id, $"跳转目标“{targetName}”位于区域“{areaName}”，受区域权限限制，当前账号没有该区域的查看权限") { Category = ScreenIssueCategories.RestrictedNavigation });
        }
    }

    // 发布时把“对象是否仍然存在”分成两级：控制类引用缺失会阻断发布，只读展示缺失只提示。
    private static async Task<(List<ScreenIssue> Issues, List<ScreenIssue> Warnings)> ReferenceIssuesAsync(ConfigDbContext db, ScreenDocument document, CancellationToken ct)
    {
        var issues = new List<ScreenIssue>();
        var warnings = new List<ScreenIssue>();
        var nodes = (document.Nodes ?? []).Where(node => node is not null).ToList();

        var sequenceNodes = nodes.Where(node => node.Action?.Type == "sequence" && node.Action.SequenceId is > 0).ToList();
        if (sequenceNodes.Count > 0)
        {
            var ids = sequenceNodes.Select(node => node.Action!.SequenceId!.Value).Distinct().ToArray();
            var existing = await db.ControlSequences.AsNoTracking().Where(x => ids.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct);
            var missing = ids.Except(existing).ToHashSet();
            foreach (var node in sequenceNodes.Where(node => missing.Contains(node.Action!.SequenceId!.Value)))
                issues.Add(new(node.Id, $"顺控流程 #{node.Action!.SequenceId} 不存在或已被删除"));
        }

        var recipeActionNodes = nodes.Where(node => node.Action?.Type == "recipe" && node.Action.RecipeId is > 0).ToList();
        if (recipeActionNodes.Count > 0)
        {
            var ids = recipeActionNodes.Select(node => node.Action!.RecipeId!.Value).Distinct().ToArray();
            var existing = await db.Recipes.AsNoTracking().Where(x => ids.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct);
            var missing = ids.Except(existing).ToHashSet();
            foreach (var node in recipeActionNodes.Where(node => missing.Contains(node.Action!.RecipeId!.Value)))
                issues.Add(new(node.Id, $"配方 #{node.Action!.RecipeId} 不存在或已被删除"));
        }

        var recipeWidgetNodes = nodes.Where(node => node.Type == "recipe" && node.RecipeTemplateId is > 0).ToList();
        if (recipeWidgetNodes.Count > 0)
        {
            var ids = recipeWidgetNodes.Select(node => node.RecipeTemplateId!.Value).Distinct().ToArray();
            var existing = await db.RecipeTemplates.AsNoTracking().Where(x => ids.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct);
            var missing = ids.Except(existing).ToHashSet();
            foreach (var node in recipeWidgetNodes.Where(node => missing.Contains(node.RecipeTemplateId!.Value)))
                issues.Add(new(node.Id, $"配方模板 #{node.RecipeTemplateId} 不存在或已被删除"));
        }

        var lineNodes = nodes.Where(node => node.Type == "oee-kpi" && node.LineId is > 0).ToList();
        if (lineNodes.Count > 0)
        {
            var ids = lineNodes.Select(node => node.LineId!.Value).Distinct().ToArray();
            var lines = await db.ProductionLines.AsNoTracking().Where(x => ids.Contains(x.Id)).Select(x => new { x.Id, x.Enabled }).ToDictionaryAsync(x => x.Id, ct);
            foreach (var node in lineNodes)
            {
                var id = node.LineId!.Value;
                if (!lines.TryGetValue(id, out var line)) warnings.Add(new(node.Id, $"OEE 产线 #{id} 不存在，运行时将显示为不可用"));
                else if (!line.Enabled) warnings.Add(new(node.Id, $"OEE 产线 #{id} 已停用，运行时可能没有数据"));
            }
        }

        return (issues, warnings);
    }

    private static bool IsExternalImage(string? value) =>
        value is not null && (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || value.StartsWith("https://", StringComparison.OrdinalIgnoreCase));

    private static async Task<IReadOnlyList<ScreenIssue>> ScriptJobIssuesAsync(ConfigDbContext db, ScreenDocument document, CancellationToken ct)
    {
        var jobIds = (document.Nodes ?? []).Select(node => node?.Action).Where(action => action?.Type == "script" && action.JobId is > 0).Select(action => action!.JobId!.Value).Distinct().ToArray();
        if (jobIds.Length == 0) return [];
        var jobs = await db.CalcJobs.AsNoTracking().Where(job => jobIds.Contains(job.Id)).Select(job => new { job.Id, job.Name, job.PublishedRevision }).ToListAsync(ct);
        var issues = new List<ScreenIssue>();
        foreach (var id in jobIds)
        {
            var job = jobs.FirstOrDefault(item => item.Id == id);
            if (job is null) issues.Add(new("", $"脚本动作引用的计算任务 #{id} 不存在"));
            else if (job.PublishedRevision == 0) issues.Add(new("", $"脚本动作引用的计算任务 {job.Name} 尚未发布"));
        }
        return issues;
    }

    private static void FreezeTemplateConnections(ScreenDocument draft, ScreenDocument expanded)
    {
        var frames = draft.Nodes.Where(node => node.Type == "template").Select(node => node.Id).ToHashSet();
        ScreenPoint? Port(ScreenPort? port)
        {
            if (port is null) return null;
            var target = draft.Nodes.Concat(expanded.Nodes).FirstOrDefault(node => node.Id == port.NodeId);
            if (target is null) return null;
            var dx = port.Port == "left" ? -target.Width / 2 : port.Port == "right" ? target.Width / 2 : 0;
            var dy = port.Port == "top" ? -target.Height / 2 : port.Port == "bottom" ? target.Height / 2 : 0;
            var angle = target.Rotation * Math.PI / 180;
            return new(target.X + target.Width / 2 + dx * Math.Cos(angle) - dy * Math.Sin(angle),
                target.Y + target.Height / 2 + dx * Math.Sin(angle) + dy * Math.Cos(angle));
        }
        for (var index = 0; index < expanded.Nodes.Count; index++)
        {
            var node = expanded.Nodes[index];
            if (node.Type != "polyline" || !frames.Contains(node.Source?.NodeId ?? "") && !frames.Contains(node.Target?.NodeId ?? "")) continue;
            var points = (node.Points ?? [new(0, 0), new(100, 100)])
                .Select(point => new ScreenPoint(node.X + point.X * node.Width / 100, node.Y + point.Y * node.Height / 100)).ToList();
            var source = Port(node.Source); var target = Port(node.Target);
            if (source is not null && target is not null)
            {
                var middle = (source.X + target.X) / 2;
                points = [source, new(middle, source.Y), new(middle, target.Y), target];
            }
            else { if (source is not null) points[0] = source; if (target is not null) points[^1] = target; }
            // Match the canvas routing before removing its transparent template selection frames.
            var frozen = JsonSerializer.Deserialize<ScreenNode>(JsonSerializer.Serialize(node))!;
            frozen.X = points.Min(point => point.X); frozen.Y = points.Min(point => point.Y);
            frozen.Width = Math.Max(16, points.Max(point => point.X) - frozen.X);
            frozen.Height = Math.Max(16, points.Max(point => point.Y) - frozen.Y);
            frozen.Points = points.Select(point => new ScreenPoint((point.X - frozen.X) / frozen.Width * 100, (point.Y - frozen.Y) / frozen.Height * 100)).ToList();
            frozen.Source = null; frozen.Target = null;
            expanded.Nodes[index] = frozen;
        }
    }

    internal static IReadOnlyList<ScreenIssue> ValidateAssets(ScreenDocument document)
    {
        var issues = new List<ScreenIssue>();
        if (document.SymbolAssets is not { } assets) return issues;
        if (assets.Count > 1000) return [new("", "符号快照最多 1000 项")];
        foreach (var (key, svg) in assets)
        {
            if (!key.StartsWith("user:", StringComparison.Ordinal) || !ScreenValidator.KeyPattern().IsMatch(key[5..]))
                issues.Add(new("", $"符号快照键无效：{key}"));
            if (string.IsNullOrWhiteSpace(svg) || svg.Length > HmiLibraryEndpoints.MaxSvgLength)
                issues.Add(new("", $"符号快照 {key} 为空或超过长度限制"));
            else if (HmiLibraryEndpoints.SvgError(svg) is { } error)
                issues.Add(new("", $"符号快照 {key}：{error}"));
        }
        return issues;
    }
}
