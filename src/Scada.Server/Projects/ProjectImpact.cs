using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data;

namespace Scada.Server.Projects;

/// <summary>预览受影响的运行时对象：不包含敏感值，只给出可展示的名称、动作与关联引用。</summary>
public sealed record ProjectImpactItem(int? Id, string Name, string Action, IReadOnlyList<string> Refs);

public sealed record ProjectImpact(
    IReadOnlyList<ProjectImpactItem> WritableTags,
    IReadOnlyList<ProjectImpactItem> InUseRecipes,
    IReadOnlyList<ProjectImpactItem> RunningScreens,
    IReadOnlyList<ProjectImpactItem> AlarmRules,
    IReadOnlyList<ProjectImpactItem> ActiveBatches);

/// <summary>
/// 根据差异计划计算受影响的可写点、在用配方、运行画面、报警规则和活动批次。
/// 覆盖直接变更（配置里改了该类对象）与被引用影响（例如改了测点量程，引用该测点的配方/画面/活动批次仍受影响）。
/// </summary>
public static class ProjectImpactAnalyzer
{
    public static async Task<ProjectImpact> AnalyzeAsync(
        ConfigDbContext db,
        IDbContextFactory<RuntimeDbContext> runtimeFactory,
        IReadOnlyList<PlanEntry> entries,
        CancellationToken ct)
    {
        var effective = entries.Where(x => x.Action is "add" or "update" or "rename" or "delete").ToList();
        if (effective.Count == 0) return new([], [], [], [], []);

        var devices = await db.Devices.AsNoTracking().ToListAsync(ct);
        var deviceNames = devices.ToDictionary(x => x.Id, x => x.Name);
        var tags = await db.Tags.AsNoTracking().ToListAsync(ct);
        string TagKey(Tag tag) => tag.DeviceId is int deviceId
            ? $"{deviceNames.GetValueOrDefault(deviceId, $"#{deviceId}")}/{tag.Name}"
            : $"@{tag.Name}";
        var tagByKey = tags.ToDictionary(TagKey, StringComparer.Ordinal);
        var tagById = tags.ToDictionary(x => x.Id);
        var tagKeyById = tags.ToDictionary(x => x.Id, TagKey);

        var affectedTags = new HashSet<int>();
        var writableTags = new List<ProjectImpactItem>();
        foreach (var entry in effective.Where(x => x.Section == "tags"))
        {
            var existing = tagByKey.GetValueOrDefault(entry.FinalKey) ?? tagByKey.GetValueOrDefault(entry.Key);
            if (existing is not null) affectedTags.Add(existing.Id);
            var incomingWritable = entry.Data?["writable"] is JsonValue value && value.TryGetValue<bool>(out var writable) && writable;
            if (existing?.Writable == true || incomingWritable)
                writableTags.Add(new ProjectImpactItem(existing?.Id, entry.FinalKey, entry.Action, []));
        }

        // 报警规则：计划里改动的规则 + 挂在受影响测点上的现有规则。
        var rules = await db.AlarmRules.AsNoTracking().ToListAsync(ct);
        var alarmRules = new List<ProjectImpactItem>();
        var directRuleKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in effective.Where(x => x.Section == "alarmRules"))
        {
            directRuleKeys.Add(entry.FinalKey);
            var parts = entry.FinalKey.Split('|', 2);
            var tag = tagByKey.GetValueOrDefault(parts[0]);
            var ruleKey = parts.Length > 1 ? parts[1] : "";
            var rule = tag is null ? null : rules.FirstOrDefault(x => x.TagId == tag.Id && x.Key == ruleKey);
            alarmRules.Add(new ProjectImpactItem(rule?.Id, entry.FinalKey, entry.Action, []));
        }
        foreach (var rule in rules.Where(x => affectedTags.Contains(x.TagId)))
        {
            var name = $"{tagKeyById.GetValueOrDefault(rule.TagId, $"#{rule.TagId}")}|{rule.Key}";
            if (!directRuleKeys.Add(name)) continue;
            alarmRules.Add(new ProjectImpactItem(rule.Id, name, "affected", []));
        }

        // 配方：模板本身被改动，或模板参数绑定到受影响的测点。
        var templates = await db.RecipeTemplates.AsNoTracking().ToListAsync(ct);
        var recipes = await db.Recipes.AsNoTracking().ToListAsync(ct);
        var affectedTemplateNames = effective.Where(x => x.Section == "recipeTemplates")
            .Select(x => x.FinalKey).ToHashSet(StringComparer.Ordinal);
        var affectedTemplateIds = templates.Where(template => affectedTemplateNames.Contains(template.Name)
            || ParameterTagIds(template).Any(affectedTags.Contains)).Select(x => x.Id).ToHashSet();

        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var activeStatuses = new[]
        {
            ProductionBatchStatus.Starting, ProductionBatchStatus.Running, ProductionBatchStatus.NeedsConfirmation
        };
        var activeBatches = await runtime.ProductionBatches.AsNoTracking()
            .Where(x => activeStatuses.Contains(x.Status)).ToListAsync(ct);
        var activeDownloads = await runtime.RecipeDownloads.AsNoTracking()
            .Where(x => x.Status == RecipeDownloadStatus.Pending || x.Status == RecipeDownloadStatus.Running).ToListAsync(ct);

        var inUseRecipes = new List<ProjectImpactItem>();
        foreach (var template in templates.Where(x => affectedTemplateIds.Contains(x.Id)))
        {
            var templateAction = effective.FirstOrDefault(x => x.Section == "recipeTemplates" && x.FinalKey == template.Name)?.Action;
            foreach (var recipe in recipes.Where(x => x.TemplateId == template.Id))
            {
                var batchRefs = activeBatches.Where(x => x.RecipeId == recipe.Id).Select(x => x.BatchNumber).ToList();
                var downloadRefs = activeDownloads.Where(x => x.RecipeId == recipe.Id || x.TemplateId == template.Id)
                    .Select(x => $"#{x.Id}").ToList();
                if (batchRefs.Count == 0 && downloadRefs.Count == 0) continue;
                inUseRecipes.Add(new ProjectImpactItem(recipe.Id, $"{template.Name}/{recipe.Name}", templateAction ?? "affected",
                    [.. batchRefs, .. downloadRefs]));
            }
        }

        // 运行画面：已发布画面或已被已发布运行布局引用的画面；布局改动作直接变更，布局引用的画面受影响也计入。
        var screens = await db.ProcessScreens.AsNoTracking().ToListAsync(ct);
        var layouts = await db.HmiLayouts.AsNoTracking().Where(x => x.PublishedJson != null).ToListAsync(ct);
        var layoutDocs = layouts.Select(layout => (Layout: layout, Document: Deserialize<HmiLayoutDocument>(layout.PublishedJson))).ToList();
        var screensInLayouts = layoutDocs.SelectMany(x => HmiLayoutDocument.ReferencedScreenIds(x.Document)).ToHashSet();
        var affectedScreenNames = effective.Where(x => x.Section == "screens").Select(x => x.FinalKey).ToHashSet(StringComparer.Ordinal);
        var affectedLayoutNames = effective.Where(x => x.Section == "hmiLayouts").Select(x => x.FinalKey).ToHashSet(StringComparer.Ordinal);
        var runningScreens = new List<ProjectImpactItem>();
        var impactedScreenIds = new HashSet<int>();
        foreach (var screen in screens)
        {
            if (screen.PublishedJson is null && !screensInLayouts.Contains(screen.Id)) continue;
            var layoutRefs = layoutDocs.Where(x => HmiLayoutDocument.ReferencedScreenIds(x.Document).Contains(screen.Id))
                .Select(x => x.Layout.PublishedName ?? x.Layout.Name).ToList();
            var directAction = effective.FirstOrDefault(x => x.Section == "screens" && x.FinalKey == screen.Name)?.Action;
            var referencesAffected = screen.PublishedJson is not null
                && ReferencesAny(screen.PublishedJson, affectedTags, affectedTemplateIds);
            if (directAction is null && !referencesAffected) continue;
            impactedScreenIds.Add(screen.Id);
            runningScreens.Add(new ProjectImpactItem(screen.Id, screen.PublishedName ?? screen.Name, directAction ?? "affected", layoutRefs));
        }
        foreach (var (layout, document) in layoutDocs)
        {
            var screenRefs = HmiLayoutDocument.ReferencedScreenIds(document).Where(impactedScreenIds.Contains)
                .Select(id => screens.FirstOrDefault(x => x.Id == id)?.Name).Where(x => x is not null).Cast<string>().ToList();
            var directAction = effective.FirstOrDefault(x => x.Section == "hmiLayouts" && x.FinalKey == layout.Name)?.Action;
            if (directAction is null && screenRefs.Count == 0) continue;
            runningScreens.Add(new ProjectImpactItem(layout.Id, layout.PublishedName ?? layout.Name, directAction ?? "affected", screenRefs));
        }

        // 活动批次：使用受影响配方、顺控或过程单元的进行中批次。
        var affectedSequenceNames = effective.Where(x => x.Section == "controlSequences").Select(x => x.FinalKey).ToHashSet(StringComparer.Ordinal);
        var affectedUnitNames = effective.Where(x => x.Section == "processUnits")
            .Select(x => x.FinalKey.Split('/').Last()).ToHashSet(StringComparer.Ordinal);
        var affectedRecipeIds = inUseRecipes.Where(x => x.Id is not null).Select(x => x.Id!.Value).ToHashSet();
        var impactedBatches = activeBatches.Where(batch => affectedRecipeIds.Contains(batch.RecipeId)
            || batch.SequenceName is not null && affectedSequenceNames.Contains(batch.SequenceName)
            || affectedUnitNames.Contains(batch.UnitName))
            .Select(batch => new ProjectImpactItem(batch.Id, batch.BatchNumber, "affected",
                [batch.RecipeName, batch.Status.ToString()])).ToList();

        return new ProjectImpact(
            writableTags.OrderBy(x => x.Name, StringComparer.Ordinal).ToList(),
            inUseRecipes.OrderBy(x => x.Name, StringComparer.Ordinal).ToList(),
            runningScreens.OrderBy(x => x.Name, StringComparer.Ordinal).ToList(),
            alarmRules.OrderBy(x => x.Name, StringComparer.Ordinal).ToList(),
            impactedBatches.OrderBy(x => x.Name, StringComparer.Ordinal).ToList());
    }

    private static IReadOnlyList<int> ParameterTagIds(RecipeTemplate template)
    {
        try
        {
            var parameters = JsonSerializer.Deserialize<List<RecipeParameter>>(template.ParametersJson, ProjectFormat.Json) ?? [];
            var ids = new List<int>();
            foreach (var parameter in parameters)
            {
                if (parameter.TagId > 0) ids.Add(parameter.TagId);
                if (parameter.StagingTagId is int stagingTagId && stagingTagId > 0) ids.Add(stagingTagId);
            }
            if (template.StagingApplyTagId is int applyTagId && applyTagId > 0) ids.Add(applyTagId);
            return ids.Distinct().ToList();
        }
        catch (JsonException) { return []; }
    }

    private static T? Deserialize<T>(string? json) where T : class
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<T>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web)); }
        catch (JsonException) { return null; }
    }

    // 画面发布快照里测点/配方模板都是数据库编号：递归找 tagId/alarmTagId/tags 与 recipeTemplateId。
    private static bool ReferencesAny(string? json, HashSet<int> tagIds, HashSet<int> templateIds)
    {
        if (string.IsNullOrWhiteSpace(json) || tagIds.Count == 0 && templateIds.Count == 0) return false;
        try
        {
            using var document = JsonDocument.Parse(json);
            return Walk(document.RootElement, tagIds, templateIds);

            static bool Walk(JsonElement node, HashSet<int> tagIds, HashSet<int> templateIds)
            {
                switch (node.ValueKind)
                {
                    case JsonValueKind.Object:
                        foreach (var property in node.EnumerateObject())
                        {
                            if (property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetInt32(out var id))
                            {
                                if (property.Name is "tagId" or "alarmTagId" && tagIds.Contains(id)) return true;
                                if (property.Name == "recipeTemplateId" && templateIds.Contains(id)) return true;
                            }
                            else if (property.Name == "tags" && property.Value.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var item in property.Value.EnumerateArray())
                                    if (item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out var tagId) && tagIds.Contains(tagId)) return true;
                            }
                            else if (Walk(property.Value, tagIds, templateIds)) return true;
                        }
                        return false;
                    case JsonValueKind.Array:
                        foreach (var item in node.EnumerateArray())
                            if (Walk(item, tagIds, templateIds)) return true;
                        return false;
                    default: return false;
                }
            }
        }
        catch (JsonException) { return false; }
    }
}