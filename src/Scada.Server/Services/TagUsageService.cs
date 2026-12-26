using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Calculations;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Control;
using Scada.Server.Endpoints;
using Scada.Server.Screens;

namespace Scada.Server.Services;

public sealed record TagUsageComponent(string NodeId, string NodeType, string? NodeText, string Field);
public sealed record TagUsageRef(string Category, int Id, string Name, string? Detail, bool Editable, bool RequiresRepublish = false, IReadOnlyList<TagUsageComponent>? Components = null);
public sealed record TagUsageLayoutRef(int Id, string Name, string? PublishedName, bool InDraft, bool InPublished, IReadOnlyList<int> ScreenIds);
public sealed record TagUsageView(int TagId, string TagName, IReadOnlyList<TagUsageRef> References, bool Unreadable, IReadOnlyList<TagUsageLayoutRef>? Layouts = null);
public sealed record TagRebindResult(int Screens, int Templates, int AlarmRules, int Sequences, int Recipes, IReadOnlyList<TagUsageRef> PublishedScreens)
{
    public int Replaced => Screens + Templates + AlarmRules + Sequences + Recipes;
}

public sealed class TagRebindException(string message, bool forbidden = false) : Exception(message)
{
    public bool Forbidden { get; } = forbidden;
}

/// <summary>
/// 测点反向引用扫描与批量替换。画面发布版本保持不可变：替换只改草稿，
/// 已发布画面通过 RequiresRepublish 返回，由组态人员重新发布后才解除引用。
/// </summary>
public sealed class TagUsageService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly HashSet<string> WriteControlTypes = ["switch", "slider", "spinner", "input", "jog", "pulse", "selector", "knob"];
    // 这些模块的引用只做检测与提示，不参与批量替换（替换需要按各自业务校验后手动修改）。
    private static readonly HashSet<string> ManualRebindCategories = ["controlPoint", "calcJob", "reportTemplate", "productionLine", "annunciator", "spcChart", "traceabilityJob", "qualityStandard"];

    public static string CategoryLabel(string category) => category switch
    {
        "screenDraft" => "画面草稿",
        "screenPublished" => "已发布画面",
        "template" => "图库模板",
        "alarmRule" => "报警规则",
        "sequence" => "顺控",
        "recipe" => "配方模板",
        "controlPoint" => "控制策略",
        "calcJob" => "计算任务",
        "reportTemplate" => "报表模板",
        "productionLine" => "产线",
        "annunciator" => "声光面板",
        "spcChart" => "SPC 控制图",
        "traceabilityJob" => "追溯任务",
        "qualityStandard" => "检验标准",
        "calculatedTag" => "计算测点",
        _ => category
    };

    // 单个引用位置的可读描述：类别「名称」（明细）。
    public static string Describe(TagUsageRef reference) =>
        string.IsNullOrWhiteSpace(reference.Detail)
            ? $"{CategoryLabel(reference.Category)}「{reference.Name}」"
            : $"{CategoryLabel(reference.Category)}「{reference.Name}」（{reference.Detail}）";

    // 列出全部引用位置，不截断；删除测点被拒绝时直接展示给用户。
    public static string DescribeAll(IEnumerable<TagUsageRef> references) => string.Join("；", references.Select(Describe));

    public async Task<TagUsageView> ScanAsync(ConfigDbContext db, Tag tag, AccessContext? access, CancellationToken ct)
    {
        var references = new List<TagUsageRef>();
        var unreadable = false;

        foreach (var screen in await db.ProcessScreens.AsNoTracking().ToListAsync(ct))
        {
            var draft = TryParse(screen.DraftJson);
            if (draft is null) unreadable = true;
            else
            {
                var draftRefs = ScreenReferences(draft, tag.Id);
                if (draftRefs.Count > 0)
                    references.Add(new("screenDraft", screen.Id, screen.Name, draftRefs.Count.ToString(),
                        access is null || ScreenAreaRules.CanEdit(access, screen.AreaId), Components: draftRefs));
            }

            if (screen.PublishedJson is null) continue;
            var published = TryParse(screen.PublishedJson);
            if (published is null) { unreadable = true; continue; }
            var publishedRefs = ScreenReferences(published, tag.Id);
            if (publishedRefs.Count > 0)
                references.Add(new("screenPublished", screen.Id, screen.PublishedName ?? screen.Name, publishedRefs.Count.ToString(),
                    access is null || ScreenAreaRules.CanEdit(access, screen.AreaId), true, publishedRefs));
        }

        foreach (var item in await db.HmiLibrary.AsNoTracking().Where(x => x.Kind == "template").ToListAsync(ct))
        {
            var document = TryParse(item.DocumentJson);
            if (document is null) { unreadable = true; continue; }
            var templateRefs = ScreenReferences(document, tag.Id);
            if (templateRefs.Count > 0)
                references.Add(new("template", item.Id, item.Name, item.Key, access is null || access.HasGlobal(Permission.Configure), Components: templateRefs));
        }

        foreach (var rule in await db.AlarmRules.AsNoTracking().ToListAsync(ct))
        {
            if (!RuleReferencesTag(rule, tag.Id)) continue;
            references.Add(new("alarmRule", rule.Id, rule.Message ?? $"规则 #{rule.Id}", $"{rule.Type} · {rule.Level}",
                access is null || access.CanTag(Permission.Configure, rule.TagId)));
        }

        foreach (var sequence in await db.ControlSequences.AsNoTracking().ToListAsync(ct))
        {
            var steps = ParseSteps(sequence.StepsJson);
            if (steps is null) { unreadable = true; continue; }
            var count = steps.Count(step => step.TagId == tag.Id || ExpressionReferences(step.ConfirmExpression, tag.Id) || ExpressionReferences(step.Expression, tag.Id));
            if (count > 0)
                references.Add(new("sequence", sequence.Id, sequence.Name, count.ToString(), access is null || access.Has(Permission.Configure, sequence.AreaId)));
        }

        foreach (var template in await db.RecipeTemplates.AsNoTracking().ToListAsync(ct))
        {
            var parameters = ParseParameters(template.ParametersJson);
            if (parameters is null) { unreadable = true; continue; }
            var count = parameters.Count(parameter => parameter.TagId == tag.Id || parameter.StagingTagId == tag.Id)
                + (template.StagingApplyTagId == tag.Id ? 1 : 0);
            if (count > 0)
                references.Add(new("recipe", template.Id, template.Name, count.ToString(), access is null || access.Has(Permission.Configure, template.AreaId)));
        }

        foreach (var point in await db.ControlPoints.AsNoTracking().ToListAsync(ct))
        {
            if (point.TagId != tag.Id && !ExpressionReferences(point.PermitExpression, tag.Id) && !ExpressionReferences(point.FeedbackExpression, tag.Id)) continue;
            var detail = point.TagId == tag.Id ? $"反馈超时 {point.FeedbackTimeoutMs}ms" : "许可/反馈表达式";
            references.Add(new("controlPoint", point.Id, $"控制策略 #{point.Id}", detail, access is null || access.CanTag(Permission.Configure, point.TagId)));
        }

        foreach (var job in await db.CalcJobs.AsNoTracking().ToListAsync(ct))
        {
            var parts = CalcJobReferenceParts(job, tag.Id);
            if (parts.Count > 0)
                references.Add(new("calcJob", job.Id, job.Name, string.Join("、", parts), access is null || access.Has(Permission.Configure, job.AreaId)));
        }

        foreach (var template in await db.ReportTemplates.AsNoTracking().ToListAsync(ct))
        {
            var columns = ReportColumns(template.ColumnsJson);
            if (columns is null) { unreadable = true; continue; }
            var titles = columns.Where(column => column.TagId == tag.Id).Select(column => $"列「{column.Title}」").ToList();
            if (titles.Count > 0)
                references.Add(new("reportTemplate", template.Id, template.Name, string.Join("、", titles), access is null || access.Has(Permission.Configure, template.AreaId)));
        }

        foreach (var line in await db.ProductionLines.AsNoTracking().ToListAsync(ct))
        {
            var parts = ProductionLineReferenceParts(line, tag.Id);
            if (parts.Count > 0)
                references.Add(new("productionLine", line.Id, line.Name, string.Join("、", parts), access is null || access.Has(Permission.Configure, line.AreaId)));
        }

        var panelNames = await db.AnnunciatorPanels.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        foreach (var output in await db.AnnunciatorOutputs.AsNoTracking().Where(x => x.TagId == tag.Id).ToListAsync(ct))
            references.Add(new("annunciator", output.Id, panelNames.GetValueOrDefault(output.PanelId, $"面板 #{output.PanelId}"), $"输出通道 {output.Kind}", access is null || access.HasGlobal(Permission.Configure)));

        foreach (var chart in await db.SpcCharts.AsNoTracking().Where(x => x.TagId == tag.Id).ToListAsync(ct))
            references.Add(new("spcChart", chart.Id, chart.Name, "SPC 控制图数据源", access is null || access.Has(Permission.Configure, chart.AreaId)));

        foreach (var job in await db.TraceabilityJobs.AsNoTracking().ToListAsync(ct))
        {
            var parts = TraceabilityReferenceParts(job, tag.Id, out var parseFailed);
            if (parseFailed) unreadable = true;
            if (parts.Count > 0)
                references.Add(new("traceabilityJob", job.Id, job.Name, string.Join("、", parts), access is null || access.HasGlobal(Permission.Configure)));
        }

        var standards = await db.QualityStandards.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        foreach (var item in await db.QualityStandardItems.AsNoTracking().Where(x => x.TagId == tag.Id).ToListAsync(ct))
            references.Add(new("qualityStandard", item.Id, $"{standards.GetValueOrDefault(item.StandardId, $"标准 #{item.StandardId}")} / {item.Name}", $"检验项 #{item.Seq}", access is null || access.HasGlobal(Permission.Configure)));

        var calculatedIds = await db.TagDependencies.AsNoTracking().Where(x => x.InputTagId == tag.Id).Select(x => x.TagId).Distinct().ToListAsync(ct);
        if (calculatedIds.Count > 0)
        {
            var calculated = await db.Tags.AsNoTracking().Where(x => calculatedIds.Contains(x.Id)).Select(x => new { x.Id, x.Name }).ToListAsync(ct);
            foreach (var item in calculated)
                references.Add(new("calculatedTag", item.Id, item.Name, null, access is null || access.CanTag(Permission.Configure, item.Id)));
        }

        var affectedScreens = references
            .Where(reference => reference.Category is "screenDraft" or "screenPublished")
            .Select(reference => reference.Id)
            .ToHashSet();
        var layouts = new List<TagUsageLayoutRef>();
        if (affectedScreens.Count > 0)
        {
            foreach (var layout in await db.HmiLayouts.AsNoTracking().ToListAsync(ct))
            {
                var draftIds = HmiLayoutDocument.ReferencedScreenIds(TryParseLayout(layout.DocumentJson)).Where(affectedScreens.Contains).Distinct().ToList();
                var publishedIds = HmiLayoutDocument.ReferencedScreenIds(TryParseLayout(layout.PublishedJson)).Where(affectedScreens.Contains).Distinct().ToList();
                if (draftIds.Count == 0 && publishedIds.Count == 0) continue;
                layouts.Add(new(layout.Id, layout.Name, layout.PublishedName, draftIds.Count > 0, publishedIds.Count > 0,
                    draftIds.Concat(publishedIds).Distinct().ToArray()));
            }
        }

        return new(tag.Id, tag.Name, references
            .OrderBy(reference => CategoryOrder(reference.Category))
            .ThenBy(reference => reference.Name)
            .ToList(), unreadable, layouts);
    }

    /// <summary>对一台设备下的全部测点做与单点删除相同的引用扫描，只遍历一次画面与规则。</summary>
    public async Task<(IReadOnlyList<TagUsageRef> References, bool Unreadable)> ScanManyAsync(ConfigDbContext db, IReadOnlyCollection<int> tagIds, CancellationToken ct)
    {
        var (references, unreadable) = await ScanManyDetailedAsync(db, tagIds, ct);
        return (references.Select(item => item.Reference).ToList(), unreadable);
    }

    /// <summary>批量扫描并保留每个引用归属的测点 ID；批量删除预检需要按测点分组。</summary>
    public async Task<(IReadOnlyList<(int TagId, TagUsageRef Reference)> References, bool Unreadable)> ScanManyDetailedAsync(ConfigDbContext db, IReadOnlyCollection<int> tagIds, CancellationToken ct)
    {
        if (tagIds.Count == 0) return ([], false);
        var wanted = tagIds as ISet<int> ?? tagIds.ToHashSet();
        var references = new List<(int TagId, TagUsageRef Reference)>();
        var unreadable = false;

        foreach (var screen in await db.ProcessScreens.AsNoTracking().ToListAsync(ct))
        {
            var draft = TryParse(screen.DraftJson);
            if (draft is null) unreadable = true;
            else
            {
                foreach (var tagId in wanted)
                    if (ScreenReferenceCount(draft, tagId) is int draftCount && draftCount > 0)
                        references.Add((tagId, new("screenDraft", screen.Id, screen.Name, $"#{tagId} x{draftCount}", true)));
            }
            if (screen.PublishedJson is null) continue;
            var published = TryParse(screen.PublishedJson);
            if (published is null) { unreadable = true; continue; }
            foreach (var tagId in wanted)
                if (ScreenReferenceCount(published, tagId) is int publishedCount && publishedCount > 0)
                    references.Add((tagId, new("screenPublished", screen.Id, screen.PublishedName ?? screen.Name, $"#{tagId} x{publishedCount}", true, true)));
        }

        foreach (var item in await db.HmiLibrary.AsNoTracking().Where(x => x.Kind == "template").ToListAsync(ct))
        {
            var document = TryParse(item.DocumentJson);
            if (document is null) { unreadable = true; continue; }
            foreach (var tagId in wanted)
                if (ScreenReferenceCount(document, tagId) > 0)
                    references.Add((tagId, new("template", item.Id, item.Name, $"#{tagId} {item.Key}", true)));
        }

        foreach (var rule in await db.AlarmRules.AsNoTracking().ToListAsync(ct))
        {
            foreach (var tagId in wanted)
            {
                if (!RuleReferencesTag(rule, tagId)) continue;
                references.Add((tagId, new("alarmRule", rule.Id, rule.Message ?? $"规则 #{rule.Id}", $"#{tagId} · {rule.Type} · {rule.Level}", true)));
            }
        }

        foreach (var sequence in await db.ControlSequences.AsNoTracking().ToListAsync(ct))
        {
            var steps = ParseSteps(sequence.StepsJson);
            if (steps is null) { unreadable = true; continue; }
            foreach (var tagId in wanted)
            {
                var count = steps.Count(step => step.TagId == tagId || ExpressionReferences(step.ConfirmExpression, tagId) || ExpressionReferences(step.Expression, tagId));
                if (count > 0)
                    references.Add((tagId, new("sequence", sequence.Id, sequence.Name, $"#{tagId} x{count}", true)));
            }
        }

        foreach (var template in await db.RecipeTemplates.AsNoTracking().ToListAsync(ct))
        {
            var parameters = ParseParameters(template.ParametersJson);
            if (parameters is null) { unreadable = true; continue; }
            foreach (var tagId in wanted)
            {
                var refs = parameters.Count(parameter => parameter.TagId == tagId || parameter.StagingTagId == tagId)
                    + (template.StagingApplyTagId == tagId ? 1 : 0);
                if (refs > 0)
                    references.Add((tagId, new("recipe", template.Id, template.Name, $"#{tagId} x{refs}", true)));
            }
        }

        foreach (var point in await db.ControlPoints.AsNoTracking().ToListAsync(ct))
        {
            foreach (var tagId in wanted)
            {
                if (point.TagId != tagId && !ExpressionReferences(point.PermitExpression, tagId) && !ExpressionReferences(point.FeedbackExpression, tagId)) continue;
                var detail = point.TagId == tagId ? $"#{tagId} · 反馈超时 {point.FeedbackTimeoutMs}ms" : $"#{tagId} · 许可/反馈表达式";
                references.Add((tagId, new("controlPoint", point.Id, $"控制策略 #{point.Id}", detail, true)));
            }
        }

        foreach (var job in await db.CalcJobs.AsNoTracking().ToListAsync(ct))
        {
            foreach (var tagId in wanted)
            {
                var parts = CalcJobReferenceParts(job, tagId);
                if (parts.Count > 0)
                    references.Add((tagId, new("calcJob", job.Id, job.Name, $"#{tagId} · {string.Join("、", parts)}", true)));
            }
        }

        foreach (var template in await db.ReportTemplates.AsNoTracking().ToListAsync(ct))
        {
            var columns = ReportColumns(template.ColumnsJson);
            if (columns is null) { unreadable = true; continue; }
            foreach (var tagId in wanted)
            {
                var titles = columns.Where(column => column.TagId == tagId).Select(column => $"列「{column.Title}」").ToList();
                if (titles.Count > 0)
                    references.Add((tagId, new("reportTemplate", template.Id, template.Name, $"#{tagId} · {string.Join("、", titles)}", true)));
            }
        }

        foreach (var line in await db.ProductionLines.AsNoTracking().ToListAsync(ct))
        {
            foreach (var tagId in wanted)
            {
                var parts = ProductionLineReferenceParts(line, tagId);
                if (parts.Count > 0)
                    references.Add((tagId, new("productionLine", line.Id, line.Name, $"#{tagId} · {string.Join("、", parts)}", true)));
            }
        }

        var panelNames = await db.AnnunciatorPanels.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        foreach (var output in await db.AnnunciatorOutputs.AsNoTracking().ToListAsync(ct))
        {
            if (!wanted.Contains(output.TagId)) continue;
            references.Add((output.TagId, new("annunciator", output.Id, panelNames.GetValueOrDefault(output.PanelId, $"面板 #{output.PanelId}"), $"#{output.TagId} · 输出通道 {output.Kind}", true)));
        }

        foreach (var chart in await db.SpcCharts.AsNoTracking().ToListAsync(ct))
        {
            if (!wanted.Contains(chart.TagId)) continue;
            references.Add((chart.TagId, new("spcChart", chart.Id, chart.Name, $"#{chart.TagId} · SPC 控制图数据源", true)));
        }

        foreach (var job in await db.TraceabilityJobs.AsNoTracking().ToListAsync(ct))
        {
            foreach (var tagId in wanted)
            {
                var parts = TraceabilityReferenceParts(job, tagId, out var parseFailed);
                if (parseFailed) unreadable = true;
                if (parts.Count > 0)
                    references.Add((tagId, new("traceabilityJob", job.Id, job.Name, $"#{tagId} · {string.Join("、", parts)}", true)));
            }
        }

        var standards = await db.QualityStandards.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        foreach (var item in await db.QualityStandardItems.AsNoTracking().Where(x => x.TagId != null && wanted.Contains(x.TagId.Value)).ToListAsync(ct))
        {
            var tagId = item.TagId!.Value;
            references.Add((tagId, new("qualityStandard", item.Id, $"{standards.GetValueOrDefault(item.StandardId, $"标准 #{item.StandardId}")} / {item.Name}", $"#{tagId} · 检验项 #{item.Seq}", true)));
        }

        var calculated = await db.TagDependencies.AsNoTracking()
            .Where(x => wanted.Contains(x.InputTagId))
            .Select(x => new { x.InputTagId, x.TagId })
            .ToListAsync(ct);
        if (calculated.Count > 0)
        {
            var names = await db.Tags.AsNoTracking().Where(x => calculated.Select(c => c.TagId).Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
            foreach (var item in calculated)
                references.Add((item.InputTagId, new("calculatedTag", item.TagId, names.GetValueOrDefault(item.TagId, $"#{item.TagId}"), $"#{item.InputTagId}", true)));
        }

        return (references
            .OrderBy(item => CategoryOrder(item.Reference.Category))
            .ThenBy(item => item.Reference.Name)
            .ToList(), unreadable);
    }


    public async Task<TagRebindResult> RebindAsync(ConfigDbContext db, Tag source, Tag target, AccessContext access, string user, CancellationToken ct)
    {
        if (source.Id == target.Id) throw new TagRebindException("目标测点不能与当前测点相同");
        if ((source.DataType == Scada.Core.Enums.TagDataType.String) != (target.DataType == Scada.Core.Enums.TagDataType.String))
            throw new TagRebindException("字符串测点与数值测点不能互相替换，请选择数据类型兼容的目标测点");
        var usage = await ScanAsync(db, source, access, ct);
        if (usage.Unreadable) throw new TagRebindException("存在无法解析的画面或模板，无法安全替换引用；请先修复配置");
        var calculated = usage.References.Where(reference => reference.Category == "calculatedTag").ToList();
        if (calculated.Count > 0)
            throw new TagRebindException($"测点仍被计算测点引用，表达式需手动修改：{NameList(calculated)}");
        var manual = usage.References.Where(reference => ManualRebindCategories.Contains(reference.Category)).ToList();
        if (manual.Count > 0)
            throw new TagRebindException($"测点仍被以下配置引用，请先手动修改后再替换：{DescribeAll(manual)}");
        var forbidden = usage.References.Where(reference => !reference.Editable).ToList();
        if (forbidden.Count > 0)
            throw new TagRebindException($"以下引用不在你的配置权限内，无法批量替换：{NameList(forbidden)}", forbidden: true);

        var tags = await db.Tags.AsNoTracking().ToDictionaryAsync(x => x.Id, ct);
        var now = ScadaTime.NowMs();
        int screens = 0, templates = 0, alarmRules = 0, sequences = 0, recipes = 0;

        var screenIds = usage.References.Where(reference => reference.Category == "screenDraft").Select(reference => reference.Id).ToHashSet();
        if (screenIds.Count > 0)
        {
            var rows = await db.ProcessScreens.Where(x => screenIds.Contains(x.Id)).ToListAsync(ct);
            if (rows.Count != screenIds.Count) throw new TagRebindException("画面已被其他用户修改或删除，请刷新后重试");
            foreach (var screen in rows)
            {
                var document = TryParse(screen.DraftJson) ?? throw new TagRebindException($"画面「{screen.Name}」内容无法解析");
                var (count, write) = ReplaceScreenReferences(document, source.Id, target.Id);
                if (count == 0) continue;
                if (write && !target.Writable) throw new TagRebindException($"目标测点 #{target.Id} 不可写，不能替换画面「{screen.Name}」中的控制引用");
                if (await ScreenAreaRules.MismatchAsync(db, screen.AreaId, document, ct) is string mismatch) throw new TagRebindException($"画面「{screen.Name}」：{mismatch}");
                screen.DraftJson = JsonSerializer.Serialize(document, Json);
                screen.Revision++;
                screen.DraftDirty = true;
                screen.UpdatedTs = now;
                screen.UpdatedBy = user;
                screens++;
            }
        }

        var templateIds = usage.References.Where(reference => reference.Category == "template").Select(reference => reference.Id).ToHashSet();
        if (templateIds.Count > 0)
        {
            var rows = await db.HmiLibrary.Where(x => templateIds.Contains(x.Id)).ToListAsync(ct);
            if (rows.Count != templateIds.Count) throw new TagRebindException("图库模板已被其他用户修改或删除，请刷新后重试");
            foreach (var template in rows)
            {
                var document = TryParse(template.DocumentJson) ?? throw new TagRebindException($"图库模板「{template.Name}」内容无法解析");
                var (count, write) = ReplaceScreenReferences(document, source.Id, target.Id);
                if (count == 0) continue;
                if (write && !target.Writable) throw new TagRebindException($"目标测点 #{target.Id} 不可写，不能替换模板「{template.Name}」中的控制引用");
                template.DocumentJson = JsonSerializer.Serialize(document, Json);
                template.Revision++;
                template.UpdatedTs = now;
                template.UpdatedBy = user;
                templates++;
            }
        }

        var ruleIds = usage.References.Where(reference => reference.Category == "alarmRule").Select(reference => reference.Id).ToHashSet();
        if (ruleIds.Count > 0)
        {
            var rows = await db.AlarmRules.Where(x => ruleIds.Contains(x.Id)).ToListAsync(ct);
            if (rows.Count != ruleIds.Count) throw new TagRebindException("报警规则已被其他用户修改或删除，请刷新后重试");
            foreach (var rule in rows)
            {
                if (rule.TagId == source.Id) rule.TagId = target.Id;
                if (rule.SuppressTagId == source.Id) rule.SuppressTagId = target.Id;
                rule.Expression = ReplaceExpression(rule.Expression, source.Id, target.Id);
                if (AlarmRuleCommandService.Validate(rule) is string error) throw new TagRebindException($"报警规则 #{rule.Id}：{error}");
                if (await AlarmRuleCommandService.ValidateTargetAsync(db, rule, rule.Id, ct) is string targetError) throw new TagRebindException($"报警规则 #{rule.Id}：{targetError}");
                alarmRules++;
            }
        }

        var sequenceIds = usage.References.Where(reference => reference.Category == "sequence").Select(reference => reference.Id).ToHashSet();
        if (sequenceIds.Count > 0)
        {
            var rows = await db.ControlSequences.Where(x => sequenceIds.Contains(x.Id)).ToListAsync(ct);
            if (rows.Count != sequenceIds.Count) throw new TagRebindException("顺控流程已被其他用户修改或删除，请刷新后重试");
            foreach (var sequence in rows)
            {
                var steps = ParseSteps(sequence.StepsJson) ?? throw new TagRebindException($"顺控「{sequence.Name}」步骤无法解析");
                var changed = false;
                foreach (var step in steps)
                {
                    if (step.TagId == source.Id) { step.TagId = target.Id; changed = true; }
                    step.ConfirmExpression = ReplaceExpression(step.ConfirmExpression, source.Id, target.Id);
                    step.Expression = ReplaceExpression(step.Expression, source.Id, target.Id);
                }
                if (!changed) continue;
                if (!target.Writable) throw new TagRebindException($"目标测点 #{target.Id} 不可写，不能替换顺控「{sequence.Name}」中的写入步骤");
                if (Scada.Server.Control.Validators.ControlRules.ValidateSteps(steps, tags) is string error) throw new TagRebindException($"顺控「{sequence.Name}」：{error}");
                sequence.StepsJson = JsonSerializer.Serialize(steps, ControlWorkflowService.Json);
                sequence.Revision++;
                sequence.UpdatedTs = now;
                sequence.UpdatedBy = user;
                sequences++;
            }
        }

        var recipeIds = usage.References.Where(reference => reference.Category == "recipe").Select(reference => reference.Id).ToHashSet();
        if (recipeIds.Count > 0)
        {
            var rows = await db.RecipeTemplates.Where(x => recipeIds.Contains(x.Id)).ToListAsync(ct);
            if (rows.Count != recipeIds.Count) throw new TagRebindException("配方模板已被其他用户修改或删除，请刷新后重试");
            foreach (var template in rows)
            {
                var parameters = ParseParameters(template.ParametersJson) ?? throw new TagRebindException($"配方模板「{template.Name}」参数无法解析");
                var changed = false;
                foreach (var parameter in parameters) if (parameter.TagId == source.Id) { parameter.TagId = target.Id; changed = true; }
                if (!changed) continue;
                if (!target.Writable) throw new TagRebindException($"目标测点 #{target.Id} 不可写，不能替换配方模板「{template.Name}」中的参数");
                if (Scada.Server.Recipes.Validators.RecipeRules.ValidateParameters(parameters, tags) is string error) throw new TagRebindException($"配方模板「{template.Name}」：{error}");
                template.ParametersJson = JsonSerializer.Serialize(parameters, RecipeService.Json);
                template.Revision++;
                template.UpdatedTs = now;
                template.UpdatedBy = user;
                recipes++;
            }
        }

        var published = usage.References.Where(reference => reference.Category == "screenPublished").ToList();
        return new(screens, templates, alarmRules, sequences, recipes, published);
    }

    private static List<string> CalcJobReferenceParts(CalcJob job, int tagId)
    {
        var parts = new List<string>();
        if (job.InputTagId == tagId) parts.Add("输入测点");
        if (TagIdList(job.ReadTags).Contains(tagId)) parts.Add("草稿读白名单");
        if (TagIdList(job.WriteTags).Contains(tagId)) parts.Add("草稿写白名单");
        if (TagIdList(job.PublishedReadTags).Contains(tagId)) parts.Add("已发布读白名单");
        if (TagIdList(job.PublishedWriteTags).Contains(tagId)) parts.Add("已发布写白名单");
        return parts;
    }

    private static HashSet<int> TagIdList(string? value)
    {
        var result = new HashSet<int>();
        if (string.IsNullOrWhiteSpace(value)) return result;
        foreach (var part in value.Split([',', ';', ' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries))
            if (int.TryParse(part.Trim(), out var id)) result.Add(id);
        return result;
    }

    private static List<string> ProductionLineReferenceParts(ProductionLine line, int tagId)
    {
        var parts = new List<string>();
        if (line.StateTagId == tagId) parts.Add("状态测点");
        if (line.GoodCountTagId == tagId) parts.Add("良品计数");
        if (line.RejectCountTagId == tagId) parts.Add("不良计数");
        if (line.TotalCountTagId == tagId) parts.Add("总产量计数");
        return parts;
    }

    private static List<(int? TagId, string Title)>? ReportColumns(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array) return [];
            var result = new List<(int?, string)>();
            foreach (var column in document.RootElement.EnumerateArray())
            {
                if (column.ValueKind != JsonValueKind.Object) continue;
                int? tagId = null;
                if (column.TryGetProperty("tagId", out var tagElement) && tagElement.ValueKind == JsonValueKind.Number && tagElement.TryGetInt32(out var id)) tagId = id;
                var title = column.TryGetProperty("title", out var titleElement) && titleElement.ValueKind == JsonValueKind.String ? titleElement.GetString() ?? "" : "";
                if (string.IsNullOrEmpty(title) && column.TryGetProperty("key", out var keyElement) && keyElement.ValueKind == JsonValueKind.String) title = keyElement.GetString() ?? "";
                result.Add((tagId, title));
            }
            return result;
        }
        catch (JsonException) { return null; }
    }

    private static List<string> TraceabilityReferenceParts(TraceabilityJob job, int tagId, out bool parseFailed)
    {
        parseFailed = false;
        var parts = new List<string>();
        if (job.TriggerTagId == tagId) parts.Add("触发测点");
        if (job.CycleTagId == tagId) parts.Add("循环号测点");
        try
        {
            if (!string.IsNullOrWhiteSpace(job.SnTagIdsJson))
            {
                using var document = JsonDocument.Parse(job.SnTagIdsJson);
                if (document.RootElement.ValueKind == JsonValueKind.Array)
                {
                    var index = 0;
                    foreach (var item in document.RootElement.EnumerateArray())
                    {
                        index++;
                        if (item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out var id) && id == tagId) parts.Add($"SN 寄存器 #{index}");
                        else if (item.ValueKind == JsonValueKind.String && int.TryParse(item.GetString(), out var textId) && textId == tagId) parts.Add($"SN 寄存器 #{index}");
                    }
                }
            }
            if (!string.IsNullOrWhiteSpace(job.FieldsJson))
            {
                using var document = JsonDocument.Parse(job.FieldsJson);
                if (document.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var field in document.RootElement.EnumerateArray())
                    {
                        if (field.ValueKind != JsonValueKind.Object) continue;
                        if (!field.TryGetProperty("tagId", out var tagElement) || !tagElement.TryGetInt32(out var id) || id != tagId) continue;
                        var name = field.TryGetProperty("name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String ? nameElement.GetString() : null;
                        parts.Add($"采集字段「{name ?? "未命名"}」");
                    }
                }
            }
        }
        catch (JsonException) { parseFailed = true; }
        return parts;
    }

    private static HmiLayoutDocument? TryParseLayout(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<HmiLayoutDocument>(json, Json); }
        catch (JsonException) { return null; }
    }

    private static int ScreenReferenceCount(ScreenDocument document, int tagId) => ScreenReferences(document, tagId).Count;

    private static List<TagUsageComponent> ScreenReferences(ScreenDocument document, int tagId)
    {
        var components = new List<TagUsageComponent>();
        foreach (var node in document.Nodes ?? [])
        {
            if (node is null) continue;
            void Add(string field) => components.Add(new(node.Id ?? "", node.Type ?? "", node.Text, field));
            if (node.TagId == tagId) Add("tagId");
            if (node.AlarmTagId == tagId) Add("alarmTagId");
            if (node.Tags?.Contains(tagId) == true) Add("tags");
            if (node.Action?.TagId == tagId) Add("action.tagId");
            if (node.Animation?.TagId == tagId) Add("animation.tagId");
            if (node.Commands is not null)
                foreach (var command in node.Commands.Where(command => command?.TagId == tagId))
                    components.Add(new(node.Id ?? "", node.Type ?? "", node.Text, "commands.tagId"));
            if (node.Bindings is not null)
                foreach (var binding in node.Bindings.Where(binding => binding?.TagId == tagId))
                    components.Add(new(node.Id ?? "", node.Type ?? "", node.Text, "bindings.tagId"));
            if (node.ComponentBindings is not null)
                foreach (var binding in node.ComponentBindings.Where(binding => binding?.TagId == tagId))
                    components.Add(new(node.Id ?? "", node.Type ?? "", node.Text, "componentBindings.tagId"));
        }
        return components;
    }

    // 返回替换数量，并标记是否涉及控制/写入引用：目标测点不可写时不能替换这些引用。
    private static (int Count, bool Write) ReplaceScreenReferences(ScreenDocument document, int oldTagId, int newTagId)
    {
        var count = 0;
        var write = false;
        foreach (var node in document.Nodes ?? [])
        {
            if (node is null) continue;
            if (node.TagId == oldTagId) { node.TagId = newTagId; count++; }
            if (node.AlarmTagId == oldTagId) { node.AlarmTagId = newTagId; count++; }
            if (node.Tags is not null)
                for (var index = 0; index < node.Tags.Count; index++)
                    if (node.Tags[index] == oldTagId) { node.Tags[index] = newTagId; count++; }
            if (node.Action?.TagId == oldTagId)
            {
                node.Action.TagId = newTagId;
                count++;
                if (node.Action.Type == "command" || WriteControlTypes.Contains(node.Type) || node.Type == "reset" && node.ResetMode == "tag") write = true;
            }
            if (node.Animation?.TagId == oldTagId) { node.Animation.TagId = newTagId; count++; }
            if (node.Commands is not null)
                for (var index = 0; index < node.Commands.Count; index++)
                {
                    var command = node.Commands[index];
                    if (command is null || command.TagId != oldTagId) continue;
                    node.Commands[index] = command with { TagId = newTagId };
                    count++;
                    write = true;
                }
            if (node.Bindings is not null)
                foreach (var binding in node.Bindings)
                    if (binding?.TagId == oldTagId) { binding.TagId = newTagId; count++; }
            if (node.ComponentBindings is not null)
                foreach (var binding in node.ComponentBindings)
                    if (binding?.TagId == oldTagId) { binding.TagId = newTagId; count++; }
        }
        return (count, write);
    }

    private static bool RuleReferencesTag(AlarmRule rule, int tagId) =>
        rule.TagId == tagId || rule.SuppressTagId == tagId || ExpressionReferences(rule.Expression, tagId);

    private static bool ExpressionReferences(string? expression, int tagId)
    {
        if (string.IsNullOrWhiteSpace(expression)) return false;
        try { return TagExpression.Compile(expression).Dependencies.Contains(tagId); }
        catch { return false; }
    }

    private static string? ReplaceExpression(string? expression, int oldTagId, int newTagId)
    {
        if (!ExpressionReferences(expression, oldTagId)) return expression;
        return Regex.Replace(expression!, $@"#{oldTagId}(?![0-9])", $"#{newTagId}");
    }

    private static List<ControlSequenceStep>? ParseSteps(string json)
    {
        try { return JsonSerializer.Deserialize<List<ControlSequenceStep>>(json, ControlWorkflowService.Json); }
        catch (JsonException) { return null; }
    }

    private static List<RecipeParameter>? ParseParameters(string json)
    {
        try { return JsonSerializer.Deserialize<List<RecipeParameter>>(json, RecipeService.Json); }
        catch (JsonException) { return null; }
    }

    private static ScreenDocument? TryParse(string? json)
    {
        if (json is null) return null;
        return ScreenDocumentCodec.TryParse(json, false, out var document, out _, out _) ? document : null;
    }

    private static string NameList(IEnumerable<TagUsageRef> references) =>
        string.Join("、", references.Select(reference => reference.Name).Distinct().Take(5));

    private static int CategoryOrder(string category) => category switch
    {
        "screenDraft" => 0,
        "screenPublished" => 1,
        "template" => 2,
        "alarmRule" => 3,
        "sequence" => 4,
        "recipe" => 5,
        "controlPoint" => 6,
        "calcJob" => 7,
        "reportTemplate" => 8,
        "productionLine" => 9,
        "annunciator" => 10,
        "spcChart" => 11,
        "traceabilityJob" => 12,
        "qualityStandard" => 13,
        "calculatedTag" => 14,
        _ => 15
    };
}
