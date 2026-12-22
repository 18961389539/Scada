using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Calculations;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Scripting;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Calculations;
using Scada.Engine.Reports;
using Scada.Server.Endpoints;
using Scada.Server.Services;

using ExpressionMap = System.Collections.Generic.Dictionary<Scada.Core.Entities.Tag, (Scada.Server.Projects.PlanEntry Entry, string Expression)>;

namespace Scada.Server.Projects;

/// <summary>删除段：按依赖逆序清理，受引用约束的子表先删。</summary>
internal sealed class ProjectDeleteApplier(ProjectApplyContext context) : ProjectSection(context)
{
    internal async Task DeleteUpsertDependentsAsync(IReadOnlyList<PlanEntry> work, CancellationToken ct)
    {
        foreach (var entry in Deletes(work, "recipeTemplates"))
        {
            var template = await Db.RecipeTemplates.SingleAsync(x => x.Name == entry.FinalKey, ct);
            Need(Permission.Configure, entry, [template.AreaId]);
            if (await Runtime.RecipeDownloads.AnyAsync(x => x.TemplateId == template.Id && (x.Status == RecipeDownloadStatus.Running || x.Status == RecipeDownloadStatus.Pending), ct))
            { Error(entry, "该模板的配方正在下发或待复核，不能删除"); continue; }
            Db.RecipeTemplates.Remove(template); // 下发记录保留
        }

        foreach (var entry in Deletes(work, "controlSequences"))
        {
            var sequence = await Db.ControlSequences.SingleAsync(x => x.Name == entry.FinalKey, ct);
            Need(Permission.Configure, entry, [sequence.AreaId]);
            if (await Runtime.ControlSequenceRuns.AnyAsync(x => x.SequenceId == sequence.Id && x.Status == ControlRunStatus.Running, ct)) { Error(entry, "顺控正在运行，不能删除"); continue; }
            Db.ControlSequences.Remove(sequence); // 运行记录保留
        }
        foreach (var entry in Deletes(work, "controlPoints"))
        {
            var tag = await FindTagAsync(entry.FinalKey, ct); if (tag is null) continue;
            var point = await Db.ControlPoints.SingleOrDefaultAsync(x => x.TagId == tag.Id, ct); if (point is null) continue;
            Need(Permission.Configure, entry, await AreasOfAsync(tag, ct)); Db.ControlPoints.Remove(point);
        }
        foreach (var entry in Deletes(work, "processUnits"))
        {
            if (!Ctx.UnitIdsByKey.TryGetValue(entry.FinalKey, out var unitId) && !Ctx.UnitIdsByKey.TryGetValue(entry.Key, out unitId))
                continue;
            var unit = await Db.ProcessUnits.SingleOrDefaultAsync(x => x.Id == unitId, ct);
            if (unit is null) continue;
            Need(Permission.Configure, entry, [unit.AreaId]);
            if (await Db.RecipeTemplates.AnyAsync(x => x.UnitId == unit.Id, ct) || await Db.ControlSequences.AnyAsync(x => x.UnitId == unit.Id, ct))
            { Error(entry, "过程单元仍被配方模板或顺控绑定，不能删除"); continue; }
            if (await Runtime.ProductionBatches.AnyAsync(x => x.UnitId == unit.Id && (x.Status == ProductionBatchStatus.Starting || x.Status == ProductionBatchStatus.Running || x.Status == ProductionBatchStatus.NeedsConfirmation), ct))
            { Error(entry, "过程单元仍有在途或待确认批次，不能删除"); continue; }
            Db.ProcessUnits.Remove(unit);
        }
        await SaveAsync(ct);
    }

    internal async Task DeleteProductionAsync(IReadOnlyList<PlanEntry> work, CancellationToken ct)
    {
        foreach (var entry in Deletes(work, "productionLines"))
        {
            var line = await Db.ProductionLines.SingleAsync(x => x.Name == entry.FinalKey, ct);
            Need(Permission.Configure, entry, [line.AreaId]);
            Db.ProductionLines.Remove(line);
        }
        foreach (var entry in Deletes(work, "productionShifts"))
        {
            var parts = entry.FinalKey.Split('/', 2);
            ProductionShift? shift = null;
            if (parts.Length == 2)
            {
                var area = await Db.Areas.AsNoTracking().SingleOrDefaultAsync(x => x.Name == parts[0], ct);
                if (area is not null) shift = await Db.ProductionShifts.SingleOrDefaultAsync(x => x.AreaId == area.Id && x.Name == parts[1], ct);
            }
            shift ??= await Db.ProductionShifts.SingleOrDefaultAsync(x => x.Name == entry.FinalKey, ct);
            if (shift is null) continue;
            Need(Permission.Configure, entry, [shift.AreaId]);
            Db.ProductionShifts.Remove(shift);
        }
        foreach (var entry in Deletes(work, "downtimeReasons"))
        {
            var reason = await Db.DowntimeReasons.SingleAsync(x => x.Code == entry.FinalKey, ct);
            if (reason.AreaId is int a) Need(Permission.Configure, entry, [a]); else NeedGlobal(Permission.Configure, entry);
            Db.DowntimeReasons.Remove(reason);
        }

        foreach (var entry in Deletes(work, "annunciatorPanels"))
        {
            var panel = await Db.AnnunciatorPanels.SingleAsync(x => x.Name == entry.FinalKey, ct);
            if (panel.AreaId is int a) Need(Permission.Configure, entry, [a]); else NeedGlobal(Permission.Configure, entry);
            Db.AnnunciatorPanels.Remove(panel);
        }
        foreach (var entry in Deletes(work, "productionProducts"))
        {
            var product = await Db.ProductionProducts.SingleAsync(x => x.Name == entry.FinalKey, ct);
            if (await Db.ProductionLines.AnyAsync(x => x.ProductId == product.Id, ct)) { Error(entry, "仍有产线引用该产品"); continue; }
            if (product.AreaId is int a) Need(Permission.Configure, entry, [a]); else NeedGlobal(Permission.Configure, entry);
            Db.ProductionProducts.Remove(product);
        }
    }

    internal async Task DeleteHmiAsync(IReadOnlyList<PlanEntry> work, Dictionary<string, int> rules, CancellationToken ct)
    {
        // 删除（仅回滚/镜像）：按依赖逆序。
        foreach (var entry in Deletes(work, "kioskPlaylists"))
        {
            NeedGlobal(Permission.Configure, entry);
            var playlist = await Db.KioskPlaylists.SingleOrDefaultAsync(x => x.Name == entry.FinalKey, ct); if (playlist is not null) Db.KioskPlaylists.Remove(playlist);
        }
        foreach (var entry in Deletes(work, "hmiLayouts"))
        {
            NeedGlobal(Permission.Configure, entry);
            var layout = await Db.HmiLayouts.SingleOrDefaultAsync(x => x.Name == entry.FinalKey, ct); if (layout is not null) Db.HmiLayouts.Remove(layout);
        }
        foreach (var entry in Deletes(work, "screens"))
        {
            var screen = await Db.ProcessScreens.SingleAsync(x => x.Name == entry.FinalKey, ct);
            if (screen.AreaId is int areaId) Need(Permission.Configure, entry, [areaId]); else NeedGlobal(Permission.Configure, entry);
            if (await Db.ObjectInstances.AnyAsync(x => x.ScreenId == screen.Id, ct)) { Error(entry, "画面仍属于模板对象，不能删除"); continue; }
            Db.ProcessScreens.Remove(screen);
        }
        await SaveAsync(ct);
        foreach (var entry in Deletes(work, "screenFolders").OrderByDescending(x => x.FinalKey.Count(ch => ch == '/')))
        {
            if (!Ctx.FolderIdsByKey.TryGetValue(entry.FinalKey, out var folderId) && !Ctx.FolderIdsByKey.TryGetValue(entry.Key, out folderId))
                continue;
            var folder = await Db.ProcessScreenFolders.SingleOrDefaultAsync(x => x.Id == folderId, ct);
            if (folder is null) continue;
            if (folder.AreaId is int folderArea) Need(Permission.Configure, entry, [folderArea]); else NeedGlobal(Permission.Configure, entry);
            if (await Db.ProcessScreenFolders.AnyAsync(x => x.ParentId == folder.Id, ct))
            { Error(entry, "文件夹下仍有子文件夹，不能删除"); continue; }
            foreach (var screen in await Db.ProcessScreens.Where(x => x.FolderId == folder.Id).ToListAsync(ct))
                screen.FolderId = folder.ParentId;
            Db.ProcessScreenFolders.Remove(folder);
        }
        await SaveAsync(ct);
        await LoadAsync(ct);
        foreach (var entry in Deletes(work, "hmiLibrary"))
        {
            NeedGlobal(Permission.Configure, entry);
            var item = await Db.HmiLibrary.SingleOrDefaultAsync(x => x.Key == entry.FinalKey, ct); if (item is not null) Db.HmiLibrary.Remove(item);
        }
        foreach (var entry in Deletes(work, "reportTemplates"))
        {
            var report = await Db.ReportTemplates.SingleAsync(x => x.Name == entry.FinalKey, ct);
            Need(Permission.Configure, entry, [report.AreaId]); Db.ReportTemplates.Remove(report); // 已生成报表保留
        }
        foreach (var entry in Deletes(work, "alarmRules"))
        {
            if (!rules.TryGetValue(entry.FinalKey, out var id)) continue;
            var rule = await Db.AlarmRules.SingleAsync(x => x.Id == id, ct);
            Need(Permission.Configure, entry, await TagAreasAsync(rule.TagId, ct)); Db.AlarmRules.Remove(rule);
        }
        await SaveAsync(ct);
    }

    internal async Task DeleteCalcAsync(IReadOnlyList<PlanEntry> work, CancellationToken ct)
    {
        foreach (var entry in Deletes(work, "calcJobs"))
        {
            var job = await Db.CalcJobs.SingleAsync(x => x.Name == entry.FinalKey, ct);
            Need(Permission.Configure, entry, [job.AreaId]);
            try
            {
                foreach (var id in await CalcJobConfiguration.SyncOutputsAsync(Db, job, [], null, ct))
                    PendingAlarmCloses.Add((id, "计算任务输出移除"));
                Db.CalcJobs.Remove(job);
            }
            catch (CalculationRequestException ex) { Error(entry, ex.Message); }
        }
        await SaveAsync(ct);
        foreach (var entry in Deletes(work, "scriptLibraries"))
        {
            NeedGlobal(Permission.Configure, entry);
            var library = await Db.ScriptLibraries.SingleOrDefaultAsync(x => x.Name == entry.FinalKey, ct);
            if (library is null) continue;
            var names = await Db.CalcJobs.AsNoTracking().Select(x => new { x.Name, x.Libraries, x.PublishedLibraries }).ToListAsync(ct);
            if (names.Any(x => x.Libraries.Split(',', ' ', ';').Contains(library.Name) || x.PublishedLibraries.Split(',', ' ', ';').Contains(library.Name)))
            { Error(entry, "脚本库仍被计算任务引用"); continue; }
            Db.ScriptLibraries.Remove(library);
        }
        await SaveAsync(ct);
    }

    internal async Task DeleteTagsAsync(IReadOnlyList<PlanEntry> work, CancellationToken ct)
    {
        var pending = new List<(PlanEntry Entry, Tag Tag)>();
        foreach (var entry in Deletes(work, "tags").OrderBy(x => x.FinalKey.StartsWith('@') ? 0 : 1))
        {
            var tag = await FindTagAsync(entry.FinalKey, ct); if (tag is null) continue;
            Need(Permission.Configure, entry, await AreasOfAsync(tag, ct));
            pending.Add((entry, tag));
        }

        // 删除测点前扫描全部配置模块（画面、报警、报表、计算、控制策略、产线、声光、SPC、追溯、检验标准等）；
// 仍被引用的测点不删除并列出全部引用位置，让整次发布/回滚因错误而回滚，而不是留下悬空引用。
        if (pending.Count > 0)
        {
            var pendingTagIds = pending.Select(item => item.Tag.Id).ToHashSet();
            var scan = await new TagUsageService().ScanManyDetailedAsync(Db, pendingTagIds.ToList(), ct);
            if (scan.Unreadable)
            {
                foreach (var (entry, _) in pending)
                    Error(entry, "存在无法解析的画面或模板，无法确认测点引用，不能删除");
                pending.Clear();
            }
            else
            {
                // 同一次删除中的计算测点也会被删除，其表达式对输入测点的引用不算残留引用。
                var grouped = scan.References
                    .Where(item => !(item.Reference.Category == "calculatedTag" && pendingTagIds.Contains(item.Reference.Id) && item.Reference.Id != item.TagId))
                    .GroupBy(item => item.TagId)
                    .ToDictionary(group => group.Key, group => (IReadOnlyList<TagUsageRef>)group.Select(item => item.Reference)
                        .OrderBy(reference => TagUsageService.CategoryLabel(reference.Category)).ThenBy(reference => reference.Name).ToList());
                var blocked = new HashSet<int>();
                foreach (var (entry, tag) in pending)
                {
                    if (!grouped.TryGetValue(tag.Id, out var refs) || refs.Count == 0) continue;
                    Error(entry, $"测点仍被 {refs.Count} 处配置引用，不能删除：{TagUsageService.DescribeAll(refs)}");
                    Ctx.DeletedTagReferences.Add(new ProjectDeletedTagReference(entry.FinalKey, tag.Name, refs.Select(reference =>
                        new ProjectTagReferenceLocation(reference.Category, TagUsageService.CategoryLabel(reference.Category), reference.Id, reference.Name, reference.Detail)).ToList()));
                    blocked.Add(tag.Id);
                }
                pending = pending.Where(item => !blocked.Contains(item.Tag.Id)).ToList();
            }
        }

        if (Ctx.Momentary is { } momentary && pending.Count > 0 && !Ctx.DryRun)
        {
            var release = await momentary.ReleaseBeforeDeleteAsync(pending.Select(item => item.Tag.Id), ct);
            if (!release.Success)
            {
                var failed = release.FailedTagIds.ToHashSet();
                foreach (var (entry, tag) in pending.Where(item => failed.Contains(item.Tag.Id)))
                    Error(entry, release.Error ?? "点动输出尚未释放，请核对现场后再删除");
                pending = pending.Where(item => !failed.Contains(item.Tag.Id)).ToList();
            }
        }

        foreach (var (entry, tag) in pending)
        {
            PendingAlarmCloses.Add((tag.Id, "工程回滚删除测点"));
            await Db.TagDependencies.Where(x => x.TagId == tag.Id).ExecuteDeleteAsync(ct);
            Db.Tags.Remove(tag);
        }
        await SaveAsync(ct);
    }

    internal async Task DeleteMasterDataAsync(IReadOnlyList<PlanEntry> work, CancellationToken ct)
    {
        foreach (var entry in Deletes(work, "devices"))
        {
            var device = await Db.Devices.SingleAsync(x => x.Name == entry.FinalKey, ct);
            Need(Permission.Configure, entry, [device.AreaId]);
            if (await Db.ObjectInstances.AnyAsync(x => x.DeviceId == device.Id, ct)) { Error(entry, "设备仍属于模板对象，不能删除"); continue; }
            if (await Db.Tags.AnyAsync(x => x.DeviceId == device.Id, ct)) { Error(entry, "设备下仍有测点"); continue; }
            Db.Devices.Remove(device);
        }
        await SaveAsync(ct);
        foreach (var entry in Deletes(work, "channels"))
        {
            NeedGlobal(Permission.Configure, entry);
            var channel = await Db.Channels.SingleOrDefaultAsync(x => x.Name == entry.FinalKey, ct);
            if (channel is null) continue;
            if (await Db.Devices.AnyAsync(x => x.ChannelId == channel.Id, ct)) { Error(entry, "采集通道仍被设备使用，不能删除"); continue; }
            Db.Channels.Remove(channel);
        }
        foreach (var entry in Deletes(work, "objectTemplates"))
        {
            NeedGlobal(Permission.Configure, entry);
            var template = await Db.ObjectTemplates.SingleAsync(x => x.Name == entry.FinalKey, ct);
            if (await Db.ObjectInstances.AnyAsync(x => x.TemplateId == template.Id, ct)) { Error(entry, "模板仍有对象实例，不能删除"); continue; }
            Db.ObjectTemplates.Remove(template);
        }
        foreach (var entry in Deletes(work, "roles"))
        {
            NeedGlobal(Permission.ManageUsers, entry);
            var role = await Db.AccessRoles.SingleAsync(x => x.Name == entry.FinalKey, ct);
            if (await Db.UserRoleAssignments.AnyAsync(x => x.RoleId == role.Id, ct)) { Error(entry, "角色仍分配给用户，不能删除"); continue; }
            Db.AccessRoles.Remove(role);
        }
        await SaveAsync(ct);
        foreach (var entry in Deletes(work, "areas"))
        {
            NeedGlobal(Permission.Configure, entry);
            var area = await Db.Areas.SingleAsync(x => x.Name == entry.FinalKey, ct);
            if (area.Id == Area.DefaultId) { Error(entry, "默认区域不能删除"); continue; }
            if (await Db.Devices.AnyAsync(x => x.AreaId == area.Id, ct) || await Db.Tags.AnyAsync(x => x.AreaId == area.Id, ct) || await Db.ProcessScreens.AnyAsync(x => x.AreaId == area.Id, ct) || await Db.CalcJobs.AnyAsync(x => x.AreaId == area.Id, ct)
                || await Db.ReportTemplates.AnyAsync(x => x.AreaId == area.Id, ct) || await Db.UserRoleAssignments.AnyAsync(x => x.AreaId == area.Id, ct) || await Db.NotificationRoutes.AnyAsync(x => x.AreaId == area.Id, ct))
            { Error(entry, "区域仍被设备、测点、画面、计算任务、报表模板、用户授权或通知路由使用"); continue; }
            Db.Areas.Remove(area);
        }
        await SaveAsync(ct);
    }

}
