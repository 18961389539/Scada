using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data;
using Scada.Engine.Control;
using Scada.Server.Auth;
using Scada.Server.Endpoints;
using Scada.Server.Screens;
using Scada.Server.Screens.Dtos;
using Scada.Server.Screens.Mappers;
using Scada.Server.Screens.Validators;
using Scada.Server.Services;

namespace Scada.Server.Screens.Commands;

public static class ScreenCommands
{
    public static async Task<IResult> CreateAsync(ScreenCreateRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        ScreenCommandService screens, CancellationToken ct)
    {
        if (!ScreenAreaRules.CanEdit(await http.GetAccessAsync(), request.AreaId)) return ScreenMapper.Denied();
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        return ScreenMapper.MapWrite(await screens.CreateAsync(db, runtime, request.Name, request.AreaId,
            http.User.GetUserName(), http.User.GetUserId(), ct, request.FolderId), created: true);
    }

    public static async Task<IResult> SaveDraftAsync(int id, ScreenSaveRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        ScreenCommandService screens, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var current = await db.ProcessScreens.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (current is null) return Results.NotFound();
        var nextArea = request.UpdateArea ? request.AreaId : current.AreaId;
        if (!ScreenAreaRules.CanEdit(access, current.AreaId) || !ScreenAreaRules.CanEdit(access, nextArea))
            return ScreenMapper.Denied();
        return ScreenMapper.MapWrite(await screens.SaveDraftAsync(db, runtime, id, request.Name, request.Revision,
            request.Document, request.AreaId, request.UpdateArea, http.User.GetUserName(), http.User.GetUserId(),
            ct, request.FolderId, request.UpdateFolder));
    }

    public static async Task<IResult> ValidateAsync(ScreenDocument document, int? screenId, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        ScreenValidationService validator, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var migration = ScreenDocumentCodec.Migrate(document);
        // issues / warnings 保留旧结构供既有调用方读取；results 为带规则编号与等级的统一明细，durationMs 为本次检查耗时。
        var result = await validator.ValidateAsync(db, document, screenId, ct, await http.GetAccessAsync());
        return Results.Ok(new
        {
            issues = result.Issues, warnings = result.Warnings, results = result.Items,
            durationMs = result.DurationMs, schemaVersion = document.SchemaVersion, migration
        });
    }

    public static Task<IResult> PublishAsync(int id, ScreenRevisionRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        ScreenCommandService screens, CancellationToken ct) =>
        PublishCoreAsync(id, request.Revision, null, request.Note, request.ConfirmWarnings, http, factory, runtimeFactory, screens, ct);

    public static Task<IResult> RollbackAsync(int id, ScreenRollbackRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        ScreenCommandService screens, CancellationToken ct) =>
        PublishCoreAsync(id, request.Revision, request.TargetRevision, request.Note, false, http, factory, runtimeFactory, screens, ct);

    // 运行端异常上报：只写健康摘要与审计，不改变画面配置；同一画面同类异常由服务端节流。
    public static async Task<IResult> RuntimeReportAsync(int id, ScreenRuntimeReportRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        ScreenRuntimeHealth health, CancellationToken ct)
    {
        var kind = request.Kind?.Trim() ?? "";
        if (!ScreenRuntimeHealth.Kinds.Contains(kind)) return EndpointHelpers.BadRequest("运行端上报类型无效");
        var message = (request.Message ?? "").Trim();
        if (message.Length > 500) return EndpointHelpers.BadRequest("上报内容最多 500 个字符");
        await using var db = await factory.CreateDbContextAsync(ct);
        var screen = await db.ProcessScreens.AsNoTracking()
            .Where(x => x.Id == id)
            .Select(x => new { x.Name, x.PublishedName, x.AreaId, x.PublishedJson })
            .FirstOrDefaultAsync(ct);
        if (screen is null) return Results.NotFound();
        var access = await http.GetAccessAsync();
        if (screen.PublishedJson is null && !ScreenAreaRules.CanEdit(access, screen.AreaId)) return Results.NotFound();
        var name = string.IsNullOrWhiteSpace(screen.PublishedName) ? screen.Name : screen.PublishedName;
        var now = ScadaTime.NowMs();
        if (!health.Report(id, name, kind, message, now)) return Results.NoContent();
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        runtime.OperationLogs.Add(new OperationLog
        {
            UserId = http.User.GetUserId(), UserName = http.User.GetUserName(), Ts = now,
            Action = $"运行端异常：{name}（{kind}）", Result = "失败",
            TargetType = "ScreenRuntime", TargetId = id.ToString(),
            Details = JsonSerializer.Serialize(new { kind, message, request.PublishedRevision })
        });
        await runtime.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    public static async Task<IResult> DeleteAsync(int id, int revision, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var screen = await db.ProcessScreens.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (screen is null) return Results.NotFound();
        if (screen.Revision != revision) return ScreenMapper.Conflict();
        if (!ScreenAreaRules.CanEdit(await http.GetAccessAsync(), screen.AreaId)) return ScreenMapper.Denied();
        if (await db.ObjectInstances.AnyAsync(x => x.ScreenId == id, ct))
            return EndpointHelpers.BadRequest("此面板仍属于模板对象，请先解除对象关联");
        var others = await db.ProcessScreens.Where(x => x.Id != id && x.PublishedJson != null).ToListAsync(ct);
        if (others.Any(x => ScreenReferenceRules.PublishedReferences(x.PublishedJson!, id, out _)))
            return EndpointHelpers.BadRequest("其他已发布画面引用了此画面，请先修改并发布引用方");
        var layouts = await db.HmiLayouts.AsNoTracking().ToListAsync(ct);
        bool ReferencesScreen(string? json) => json is not null && JsonSerializer.Deserialize<HmiLayoutDocument>(json, ScreenMapper.Json)?
            .Monitors.Any(m => m.Regions.Any(r => r.Kind == "screen" && r.ScreenId == id)) == true;
        if (layouts.FirstOrDefault(l => ReferencesScreen(l.DocumentJson) || ReferencesScreen(l.PublishedJson)) is { } usedBy)
            return EndpointHelpers.BadRequest($"运行布局 {usedBy.Name} 的草稿或已发布版本引用了此画面，请先修改草稿并发布布局");
        db.ProcessScreens.Remove(screen);
        runtime.OperationLogs.Add(new OperationLog
        {
            UserId = http.User.GetUserId(), UserName = http.User.GetUserName(), Ts = ScadaTime.NowMs(),
            Action = $"删除画面 {screen.Name}", Result = "成功"
        });
        try { await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct); await runtime.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return ScreenMapper.Conflict(); }
        return Results.NoContent();
    }

    public static Task<IResult> ExecuteActionAsync(int id, string nodeId, ScreenCommandRequest request,
        HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        ControlCommandService commands, MomentaryControlService momentary, CancellationToken ct) =>
        ScreenActions.ExecuteAsync(id, nodeId, request, http, factory, commands, momentary, ct);

    private static async Task<IResult> PublishCoreAsync(int id, int revision, int? targetRevision, string? note,
        bool confirmWarnings, HttpContext http, IDbContextFactory<ConfigDbContext> factory,
        IDbContextFactory<RuntimeDbContext> runtimeFactory, ScreenCommandService screens, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var current = await db.ProcessScreens.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (current is null) return Results.NotFound();
        var access = await http.GetAccessAsync();
        if (!ScreenAreaRules.CanEdit(access, current.AreaId)) return ScreenMapper.Denied();
        var result = await screens.PublishAsync(db, runtime, id, revision, targetRevision, note,
            http.User.GetUserName(), http.User.GetUserId(), ct, access, confirmWarnings: confirmWarnings);
        if (result.Success)
        {
            var warning = result.SnapshotFailed
                ? "运行画面已更新，但自动创建配置快照失败，请在工程管理中手动创建快照；详情见系统告警"
                : (string?)null;
            return Results.Ok(new
            {
                result.Screen!.Id, result.Screen.Revision, result.Screen.PublishedRevision,
                versionId = result.ConfigVersionId, warning, warnings = result.Warnings, validation = result.Validation
            });
        }
        return ScreenMapper.MapWrite(result);
    }
}
