using Microsoft.EntityFrameworkCore;
using Scada.Core;
using Scada.Core.Configuration;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Data.RuntimeCleanup;
using Scada.Server.Auth;
using Scada.Server.Endpoints;
using Scada.Server.Oee.Dtos;
using Scada.Server.Oee.Mappers;
using Scada.Server.Oee.Services;
using Scada.Server.Oee.Validators;
using Scada.Server.Semantics;
using Scada.Server.Services;

namespace Scada.Server.Oee.Commands;

public static class OeeConfigurationCommands
{
    public static Task<IResult> CreateLineAsync(ProductionLineRequest r, HttpContext http,
        IDbContextFactory<ConfigDbContext> f, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        BusinessSemanticsService semantics, CancellationToken ct) =>
        SaveLineAsync(null, r, http, f, runtimeFactory, semantics, ct);

    public static Task<IResult> UpdateLineAsync(int id, ProductionLineRequest r, HttpContext http,
        IDbContextFactory<ConfigDbContext> f, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        BusinessSemanticsService semantics, CancellationToken ct) =>
        SaveLineAsync(id, r, http, f, runtimeFactory, semantics, ct);

    public static async Task<IResult> DeleteLineAsync(int id, HttpContext http,
        IDbContextFactory<ConfigDbContext> f, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        BusinessSemanticsService semantics, CancellationToken ct)
    {
        await using var db = await f.CreateDbContextAsync(ct);
        var row = await db.ProductionLines.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return Results.NotFound();
        if (!(await http.GetAccessAsync()).Has(Permission.Configure, row.AreaId))
            return await Audit.ForbidAsync(http, $"删除产线 {row.Name}", "无该区域的配置权限", "ProductionLine", id);
        db.ProductionLines.Remove(row);
        await db.SaveChangesAsync(ct);
        var cleanup = http.RequestServices.GetService<RuntimeCleanupRunner>();
        if (cleanup is not null) await cleanup.AfterDeletedAsync("ProductionLine", [id], ct);
        else
        {
            await using var operational = await runtimeFactory.CreateDbContextAsync(ct);
            await RuntimeCleanupExecutor.AfterDeletedAsync(operational, "ProductionLine", [id], ct);
        }
        await semantics.CaptureOeeRuleVersionAsync(http.User.GetUserName(), "删除产线", ct);
        return Results.NoContent();
    }

    public static Task<IResult> CreateProductAsync(ProductionProductRequest r, HttpContext http,
        IDbContextFactory<ConfigDbContext> f, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        BusinessSemanticsService semantics, CancellationToken ct) =>
        SaveProductAsync(null, r, http, f, runtimeFactory, semantics, ct);

    public static Task<IResult> UpdateProductAsync(int id, ProductionProductRequest r, HttpContext http,
        IDbContextFactory<ConfigDbContext> f, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        BusinessSemanticsService semantics, CancellationToken ct) =>
        SaveProductAsync(id, r, http, f, runtimeFactory, semantics, ct);

    public static async Task<IResult> DeleteProductAsync(int id, HttpContext http,
        IDbContextFactory<ConfigDbContext> f, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        BusinessSemanticsService semantics, CancellationToken ct)
    {
        await using var db = await f.CreateDbContextAsync(ct);
        var row = await db.ProductionProducts.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return Results.NotFound();
        var access = await http.GetAccessAsync();
        if (row.AreaId is int a && !access.Has(Permission.Configure, a))
            return await Audit.ForbidAsync(http, $"删除产品 {row.Name}", "无该区域的配置权限", "ProductionProduct", id);
        if (row.AreaId is null && !access.HasGlobal(Permission.Configure))
            return await Audit.ForbidAsync(http, $"删除产品 {row.Name}", "全局产品需全局配置权限", "ProductionProduct", id);
        if (await db.ProductionLines.AnyAsync(x => x.ProductId == id, ct))
            return ApiProblem.Conflict("仍有产线引用该产品");
        db.ProductionProducts.Remove(row);
        await db.SaveChangesAsync(ct);
        await semantics.CaptureOeeRuleVersionAsync(http.User.GetUserName(), "删除产品", ct);
        return Results.NoContent();
    }

    public static Task<IResult> CreateShiftAsync(ProductionShiftRequest r, HttpContext http,
        IDbContextFactory<ConfigDbContext> f, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        BusinessSemanticsService semantics, CancellationToken ct) =>
        SaveShiftAsync(null, r, http, f, semantics, ct);

    public static Task<IResult> UpdateShiftAsync(int id, ProductionShiftRequest r, HttpContext http,
        IDbContextFactory<ConfigDbContext> f, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        BusinessSemanticsService semantics, CancellationToken ct) =>
        SaveShiftAsync(id, r, http, f, semantics, ct);

    public static async Task<IResult> DeleteShiftAsync(int id, HttpContext http,
        IDbContextFactory<ConfigDbContext> f, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        BusinessSemanticsService semantics, CancellationToken ct)
    {
        await using var db = await f.CreateDbContextAsync(ct);
        var row = await db.ProductionShifts.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return Results.NotFound();
        if (!(await http.GetAccessAsync()).Has(Permission.Configure, row.AreaId))
            return await Audit.ForbidAsync(http, $"删除班次 {row.Name}", "无该区域的配置权限", "ProductionShift", id);
        db.ProductionShifts.Remove(row);
        await db.SaveChangesAsync(ct);
        await semantics.CaptureCalendarVersionAsync(http.User.GetUserName(), "删除生产班次", ct);
        await semantics.CaptureOeeRuleVersionAsync(http.User.GetUserName(), "删除生产班次", ct);
        return Results.NoContent();
    }

    public static Task<IResult> CreateReasonAsync(DowntimeReasonRequest r, HttpContext http,
        IDbContextFactory<ConfigDbContext> f, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        BusinessSemanticsService semantics, CancellationToken ct) =>
        SaveReasonAsync(null, r, http, f, semantics, ct);

    public static Task<IResult> UpdateReasonAsync(int id, DowntimeReasonRequest r, HttpContext http,
        IDbContextFactory<ConfigDbContext> f, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        BusinessSemanticsService semantics, CancellationToken ct) =>
        SaveReasonAsync(id, r, http, f, semantics, ct);

    public static async Task<IResult> DeleteReasonAsync(int id, HttpContext http,
        IDbContextFactory<ConfigDbContext> f, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        BusinessSemanticsService semantics, CancellationToken ct)
    {
        await using var db = await f.CreateDbContextAsync(ct);
        var row = await db.DowntimeReasons.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return Results.NotFound();
        var access = await http.GetAccessAsync();
        if (row.AreaId is int a && !access.Has(Permission.Configure, a))
            return await Audit.ForbidAsync(http, $"删除停机原因 {row.Code}", "无该区域的配置权限", "DowntimeReason", id);
        if (row.AreaId is null && !access.HasGlobal(Permission.Configure))
            return await Audit.ForbidAsync(http, $"删除停机原因 {row.Code}", "全局原因需全局配置权限", "DowntimeReason", id);
        db.DowntimeReasons.Remove(row);
        await db.SaveChangesAsync(ct);
        await semantics.CaptureOeeRuleVersionAsync(http.User.GetUserName(), "删除停机原因", ct);
        return Results.NoContent();
    }

    private static async Task<IResult> SaveLineAsync(int? id, ProductionLineRequest r, HttpContext http,
        IDbContextFactory<ConfigDbContext> f, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        BusinessSemanticsService semantics, CancellationToken ct)
    {
        if (OeeRules.ValidateLine(r) is { } validation) return EndpointHelpers.BadRequest(validation);
        await using var db = await f.CreateDbContextAsync(ct);
        var access = await http.GetAccessAsync();
        var action = $"{(id is null ? "新建" : "修改")}产线";
        if (!access.Has(Permission.Configure, r.AreaId))
            return await Audit.ForbidAsync(http, action, "无该区域的配置权限", "ProductionLine", id);
        var row = id is int i ? await db.ProductionLines.SingleOrDefaultAsync(x => x.Id == i, ct) : null;
        if (id is not null && row is null) return Results.NotFound();
        // 换区域时原区域也必须有配置权限；引用测点必须存在且可配置，防止借产线配置读写别区测点。
        if (row is not null && row.AreaId != r.AreaId && !access.Has(Permission.Configure, row.AreaId))
            return await Audit.ForbidAsync(http, action, "无原区域的配置权限", "ProductionLine", id);
        var tagCheck = await OeeQueryService.CheckTagReferencesAsync(access, db,
            [r.StateTagId, r.GoodCountTagId, r.RejectCountTagId, r.TotalCountTagId], ct);
        if (tagCheck.BadRequest is not null) return EndpointHelpers.BadRequest(tagCheck.BadRequest);
        if (tagCheck.Forbidden)
        {
            var denied = tagCheck.DeniedTagIds!;
            return await Audit.ForbidAsync(http, action, $"无权配置引用测点：{string.Join(",", denied.Take(20))}",
                "Tag", string.Join(",", denied));
        }
        if (row is not null && r.Revision != 0 && row.Revision != r.Revision)
            return RevisionConflict(row.Revision);
        if (await db.ProductionLines.AnyAsync(x => x.Name == r.Name.Trim() && x.Id != (id ?? 0), ct))
            return EndpointHelpers.BadRequest("产线名称已存在");
        row ??= db.ProductionLines.Add(new ProductionLine()).Entity;
        row.Name = r.Name.Trim(); row.AreaId = r.AreaId; row.Description = OeeRules.TruncatedNote(r.Description, 500);
        row.StateTagId = r.StateTagId; row.StateMapJson = string.IsNullOrWhiteSpace(r.StateMapJson) ? "{}" : r.StateMapJson!;
        row.GoodCountTagId = r.GoodCountTagId; row.RejectCountTagId = r.RejectCountTagId; row.TotalCountTagId = r.TotalCountTagId;
        row.ProductId = r.ProductId; row.IdealCycleSec = r.IdealCycleSec; row.RatedUnitsPerHour = r.RatedUnitsPerHour;
        row.TargetUnitsPerHour = r.TargetUnitsPerHour; row.Enabled = r.Enabled;
        if (r.StateMapStrict is bool strictMode) row.StateMapStrict = strictMode;
        if (r.StateFreshnessSec is int stateFresh) row.StateFreshnessSec = stateFresh;
        if (r.CountFreshnessSec is int countFresh) row.CountFreshnessSec = countFresh;
        if (r.CounterModulus is long counterModulus) row.CounterModulus = counterModulus;
        row.Revision = (row.Revision <= 0 ? 1 : row.Revision) + (id is null ? 0 : 1);
        if (id is null) row.Revision = 1;
        row.UpdatedTs = ScadaTime.NowMs(); row.UpdatedBy = http.User.GetUserName();
        await db.SaveChangesAsync(ct);
        await semantics.CaptureOeeRuleVersionAsync(http.User.GetUserName(), action, ct);
        return Results.Ok(OeeMapper.LineView(row));
    }

    private static async Task<IResult> SaveProductAsync(int? id, ProductionProductRequest r, HttpContext http,
        IDbContextFactory<ConfigDbContext> f, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        BusinessSemanticsService semantics, CancellationToken ct)
    {
        if (OeeRules.ValidateProduct(r) is { } validation) return EndpointHelpers.BadRequest(validation);
        var access = await http.GetAccessAsync();
        if (r.AreaId is int a)
        {
            if (!access.Has(Permission.Configure, a))
                return await Audit.ForbidAsync(http, "保存产品", "无该区域的配置权限", "ProductionProduct", id);
        }
        else if (!access.HasGlobal(Permission.Configure))
            return await Audit.ForbidAsync(http, "保存产品", "全局产品需全局配置权限", "ProductionProduct", id);
        await using var db = await f.CreateDbContextAsync(ct);
        var row = id is int i ? await db.ProductionProducts.SingleOrDefaultAsync(x => x.Id == i, ct) : null;
        if (id is not null && row is null) return Results.NotFound();
        if (row is not null && row.AreaId != r.AreaId && row.AreaId is int original && !access.Has(Permission.Configure, original))
            return await Audit.ForbidAsync(http, "保存产品", "无原区域的配置权限", "ProductionProduct", id);
        if (row is not null && r.Revision != 0 && row.Revision != r.Revision)
            return RevisionConflict(row.Revision);
        if (await db.ProductionProducts.AnyAsync(x => x.Name == r.Name.Trim() && x.Id != (id ?? 0), ct))
            return EndpointHelpers.BadRequest("产品名称已存在");
        row ??= db.ProductionProducts.Add(new ProductionProduct()).Entity;
        row.Name = r.Name.Trim(); row.Code = OeeRules.TruncatedNote(r.Code, 60); row.AreaId = r.AreaId;
        row.IdealCycleSec = r.IdealCycleSec; row.RatedUnitsPerHour = r.RatedUnitsPerHour;
        row.Description = OeeRules.TruncatedNote(r.Description, 500);
        row.Revision = id is null ? 1 : row.Revision + 1;
        row.UpdatedTs = ScadaTime.NowMs(); row.UpdatedBy = http.User.GetUserName();
        await db.SaveChangesAsync(ct);
        await semantics.CaptureOeeRuleVersionAsync(http.User.GetUserName(), id is null ? "新建产品" : "修改产品", ct);
        return Results.Ok(OeeMapper.ProductView(row));
    }

    private static async Task<IResult> SaveShiftAsync(int? id, ProductionShiftRequest r, HttpContext http,
        IDbContextFactory<ConfigDbContext> f, BusinessSemanticsService semantics, CancellationToken ct)
    {
        if (OeeRules.ValidateShift(r) is { } validation) return EndpointHelpers.BadRequest(validation);
        var access = await http.GetAccessAsync();
        if (!access.Has(Permission.Configure, r.AreaId))
            return await Audit.ForbidAsync(http, "保存班次", "无该区域的配置权限", "ProductionShift", id);
        await using var db = await f.CreateDbContextAsync(ct);
        var row = id is int i ? await db.ProductionShifts.SingleOrDefaultAsync(x => x.Id == i, ct) : null;
        if (id is not null && row is null) return Results.NotFound();
        if (row is not null && row.AreaId != r.AreaId && !access.Has(Permission.Configure, row.AreaId))
            return await Audit.ForbidAsync(http, "保存班次", "无原区域的配置权限", "ProductionShift", id);
        if (row is not null && r.Revision != 0 && row.Revision != r.Revision) return RevisionConflict(row.Revision);
        if (await db.ProductionShifts.AnyAsync(x => x.AreaId == r.AreaId && x.Name == r.Name.Trim() && x.Id != (id ?? 0), ct))
            return EndpointHelpers.BadRequest("同区域班次名称已存在");
        row ??= db.ProductionShifts.Add(new ProductionShift()).Entity;
        row.Name = r.Name.Trim(); row.AreaId = r.AreaId; row.StartMinute = r.StartMinute; row.EndMinute = r.EndMinute;
        row.Days = r.Days; row.Enabled = r.Enabled;
        row.Revision = id is null ? 1 : row.Revision + 1;
        row.UpdatedTs = ScadaTime.NowMs(); row.UpdatedBy = http.User.GetUserName();
        await db.SaveChangesAsync(ct);
        await semantics.CaptureCalendarVersionAsync(http.User.GetUserName(), "保存生产班次", ct);
        await semantics.CaptureOeeRuleVersionAsync(http.User.GetUserName(), "保存生产班次", ct);
        return Results.Ok(OeeMapper.ShiftView(row));
    }

    private static async Task<IResult> SaveReasonAsync(int? id, DowntimeReasonRequest r, HttpContext http,
        IDbContextFactory<ConfigDbContext> f, BusinessSemanticsService semantics, CancellationToken ct)
    {
        if (OeeRules.ValidateReason(r) is { } validation) return EndpointHelpers.BadRequest(validation);
        var access = await http.GetAccessAsync();
        if (r.AreaId is int a)
        {
            if (!access.Has(Permission.Configure, a))
                return await Audit.ForbidAsync(http, "保存停机原因", "无该区域的配置权限", "DowntimeReason", id);
        }
        else if (!access.HasGlobal(Permission.Configure))
            return await Audit.ForbidAsync(http, "保存停机原因", "全局原因需全局配置权限", "DowntimeReason", id);
        await using var db = await f.CreateDbContextAsync(ct);
        var row = id is int i ? await db.DowntimeReasons.SingleOrDefaultAsync(x => x.Id == i, ct) : null;
        if (id is not null && row is null) return Results.NotFound();
        if (row is not null && row.AreaId != r.AreaId && row.AreaId is int original && !access.Has(Permission.Configure, original))
            return await Audit.ForbidAsync(http, "保存停机原因", "无原区域的配置权限", "DowntimeReason", id);
        if (row is not null && r.Revision != 0 && row.Revision != r.Revision) return RevisionConflict(row.Revision);
        if (await db.DowntimeReasons.AnyAsync(x => x.Code == r.Code.Trim() && x.Id != (id ?? 0), ct))
            return EndpointHelpers.BadRequest("原因代码已存在");
        row ??= db.DowntimeReasons.Add(new DowntimeReason()).Entity;
        row.Code = r.Code.Trim(); row.Name = r.Name.Trim(); row.AreaId = r.AreaId; row.Category = r.Category;
        row.IsPlanned = r.IsPlanned; row.Enabled = r.Enabled;
        row.Revision = id is null ? 1 : row.Revision + 1;
        row.UpdatedTs = ScadaTime.NowMs(); row.UpdatedBy = http.User.GetUserName();
        await db.SaveChangesAsync(ct);
        await semantics.CaptureOeeRuleVersionAsync(http.User.GetUserName(), "保存停机原因", ct);
        return Results.Ok(OeeMapper.ReasonView(row));
    }

    private static IResult RevisionConflict(long revision) =>
        ApiProblem.Conflict(ConfigRevision.ConflictMessage,
            new[] { new ValidationIssue(ConfigRevision.ConflictCode, ConfigRevision.Field, ConfigRevision.ConflictMessage).ToApiIssue() },
            extra: [("revision", revision)]);
}
