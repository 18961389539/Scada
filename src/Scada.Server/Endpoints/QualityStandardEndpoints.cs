using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Auth;

namespace Scada.Server.Endpoints;

public sealed record QualityStandardItemRequest(
    int? Id, int Seq, string? Name, string? Unit, double? Nominal, double? LowerTolerance,
    double? UpperTolerance, bool Required, string? Method, int? TagId, string? Description);

public sealed record QualityStandardRequest(
    string? Name, int ProductId, int ProcessUnitId, string? Description, long? Revision,
    IReadOnlyList<QualityStandardItemRequest>? Items);

public sealed record QualityStandardItemView(
    int Id, int Seq, string Name, string Unit, double? Nominal, double? LowerTolerance,
    double? UpperTolerance, bool Required, string? Method, int? TagId, string? Description);

public sealed record QualityStandardView(
    int Id, string Name, int ProductId, string? ProductName, int ProcessUnitId, string? ProcessUnitName,
    int Version, string Status, long? EffectiveFrom, long? EffectiveTo, string Description,
    long Revision, long UpdatedTs, string UpdatedBy, IReadOnlyList<QualityStandardItemView> Items);

public static class QualityStandardEndpoints
{
    public static void Map(RouteGroupBuilder app)
    {
        var group = app.MapGroup("/standards");

        group.MapGet("", async (int? productId, int? processUnitId, QualityStandardStatus? status,
            IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var query = db.QualityStandards.AsNoTracking();
            if (productId is int product) query = query.Where(x => x.ProductId == product);
            if (processUnitId is int unit) query = query.Where(x => x.ProcessUnitId == unit);
            if (status is QualityStandardStatus value) query = query.Where(x => x.Status == value);
            var rows = await query.OrderByDescending(x => x.UpdatedTs).ToListAsync(ct);
            return Results.Ok(await ViewManyAsync(db, rows, ct));
        }).Produces<IReadOnlyList<QualityStandardView>>();

        group.MapGet("/active", async (int productId, int processUnitId,
            IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var row = await db.QualityStandards.AsNoTracking()
                .Where(x => x.ProductId == productId && x.ProcessUnitId == processUnitId && x.Status == QualityStandardStatus.Active)
                .OrderByDescending(x => x.Version).FirstOrDefaultAsync(ct);
            if (row is null) return Results.NotFound();
            return Results.Ok((await ViewManyAsync(db, [row], ct))[0]);
        }).Produces<QualityStandardView>();

        group.MapGet("/{id:int}", async (int id, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var row = await db.QualityStandards.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (row is null) return Results.NotFound();
            return Results.Ok((await ViewManyAsync(db, [row], ct))[0]);
        }).Produces<QualityStandardView>();

        group.MapPost("", async (QualityStandardRequest request, HttpContext http,
            IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            if (await ValidateAsync(db, http, request, ct) is { } error) return error;
            var version = (await db.QualityStandards.Where(x => x.ProductId == request.ProductId && x.ProcessUnitId == request.ProcessUnitId)
                .MaxAsync(x => (int?)x.Version, ct) ?? 0) + 1;
            var now = ScadaTime.NowMs();
            var standard = new QualityStandard
            {
                Name = request.Name!.Trim(), ProductId = request.ProductId, ProcessUnitId = request.ProcessUnitId,
                Version = version, Status = QualityStandardStatus.Draft, Description = request.Description?.Trim() ?? "",
                Revision = 1, CreatedTs = now, UpdatedTs = now, CreatedBy = http.User.GetUserName(), UpdatedBy = http.User.GetUserName()
            };
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            try
            {
                db.QualityStandards.Add(standard);
                await db.SaveChangesAsync(ct);
                AddItems(db, standard.Id, request.Items!);
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            }
            catch
            {
                await transaction.RollbackAsync(ct);
                throw;
            }
            return Results.Created($"/api/quality/standards/{standard.Id}", (await ViewManyAsync(db, [standard], ct))[0]);
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite().Produces<QualityStandardView>();

        group.MapPut("/{id:int}", async (int id, QualityStandardRequest request, HttpContext http,
            IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var standard = await db.QualityStandards.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (standard is null) return Results.NotFound();
            if (standard.Status != QualityStandardStatus.Draft)
                return EndpointHelpers.BadRequest("已发布或已停用的标准不能直接修改，请新建版本");
            if (request.Revision is long revision && revision != standard.Revision)
                return ApiProblem.Conflict("检验标准已被他人修改，请刷新后重试", null, ApiErrorCodes.VersionConflict,
                    ("currentRevision", standard.Revision),
                    ("details", new Dictionary<string, object?> { ["currentRevision"] = standard.Revision, ["field"] = "revision" }));
            if (await ValidateAsync(db, http, request, ct) is { } error) return error;
            standard.Name = request.Name!.Trim();
            standard.ProductId = request.ProductId;
            standard.ProcessUnitId = request.ProcessUnitId;
            standard.Description = request.Description?.Trim() ?? "";
            standard.Revision++;
            standard.UpdatedTs = ScadaTime.NowMs();
            standard.UpdatedBy = http.User.GetUserName();
            var existing = await db.QualityStandardItems.Where(x => x.StandardId == id).ToListAsync(ct);
            db.QualityStandardItems.RemoveRange(existing);
            AddItems(db, id, request.Items!);
            await db.SaveChangesAsync(ct);
            return Results.Ok((await ViewManyAsync(db, [standard], ct))[0]);
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite().Produces<QualityStandardView>();

        group.MapPost("/{id:int}/publish", async (int id, HttpContext http,
            IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var standard = await db.QualityStandards.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (standard is null) return Results.NotFound();
            if (standard.Status == QualityStandardStatus.Retired) return EndpointHelpers.BadRequest("已停用的标准不能发布");
            var others = await db.QualityStandards
                .Where(x => x.Id != id && x.ProductId == standard.ProductId &&
                    x.ProcessUnitId == standard.ProcessUnitId && x.Status == QualityStandardStatus.Active).ToListAsync(ct);
            foreach (var other in others)
            {
                other.Status = QualityStandardStatus.Retired;
                other.EffectiveTo = ScadaTime.NowMs();
                other.UpdatedTs = ScadaTime.NowMs();
                other.UpdatedBy = http.User.GetUserName();
            }
            standard.Status = QualityStandardStatus.Active;
            standard.EffectiveFrom = ScadaTime.NowMs();
            standard.EffectiveTo = null;
            standard.Revision++;
            standard.UpdatedTs = ScadaTime.NowMs();
            standard.UpdatedBy = http.User.GetUserName();
            await db.SaveChangesAsync(ct);
            return Results.Ok((await ViewManyAsync(db, [standard], ct))[0]);
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite().Produces<QualityStandardView>();

        group.MapPost("/{id:int}/retire", async (int id, HttpContext http,
            IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var standard = await db.QualityStandards.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (standard is null) return Results.NotFound();
            standard.Status = QualityStandardStatus.Retired;
            standard.EffectiveTo = ScadaTime.NowMs();
            standard.Revision++;
            standard.UpdatedTs = ScadaTime.NowMs();
            standard.UpdatedBy = http.User.GetUserName();
            await db.SaveChangesAsync(ct);
            return Results.Ok((await ViewManyAsync(db, [standard], ct))[0]);
        }).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite().Produces<QualityStandardView>();
    }

    private static async Task<IResult?> ValidateAsync(ConfigDbContext db, HttpContext http, QualityStandardRequest request, CancellationToken ct)
    {
        var name = request.Name?.Trim() ?? "";
        if (name.Length == 0 || name.Length > 100) return EndpointHelpers.BadRequest("标准名称须为 1～100 个字符");
        if ((request.Description?.Trim().Length ?? 0) > 500) return EndpointHelpers.BadRequest("标准说明过长");
        var product = await db.ProductionProducts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == request.ProductId, ct);
        if (product is null) return EndpointHelpers.BadRequest("产品不存在");
        var unit = await db.ProcessUnits.AsNoTracking().FirstOrDefaultAsync(x => x.Id == request.ProcessUnitId, ct);
        if (unit is null) return EndpointHelpers.BadRequest("过程单元不存在");
        var access = await http.GetAccessAsync();
        if (!access.Has(Permission.Configure, unit.AreaId))
            return await Audit.ForbidAsync(http, "保存检验标准", "无该区域配置权限", "QualityStandard", null);
        var items = request.Items ?? [];
        if (items.Count == 0) return EndpointHelpers.BadRequest("检验标准至少需要一个检验项目");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            var itemName = item.Name?.Trim() ?? "";
            if (itemName.Length == 0 || itemName.Length > 100)
                return EndpointHelpers.BadRequest($"第 {index + 1} 个检验项目名称须为 1～100 个字符");
            if (!names.Add(itemName)) return EndpointHelpers.BadRequest($"检验项目「{itemName}」重复");
            if ((item.Unit?.Trim().Length ?? 0) > 20) return EndpointHelpers.BadRequest($"检验项目「{itemName}」单位过长");
            if (item.LowerTolerance is double lower && item.UpperTolerance is double upper && upper < lower)
                return EndpointHelpers.BadRequest($"检验项目「{itemName}」上公差不能小于下公差");
            if (item.Nominal is not null && (item.LowerTolerance is null || item.UpperTolerance is null))
                return EndpointHelpers.BadRequest($"检验项目「{itemName}」设置了目标值时必须同时设置上下公差");
        }
        return null;
    }

    private static void AddItems(ConfigDbContext db, int standardId, IReadOnlyList<QualityStandardItemRequest> items)
    {
        var seq = 0;
        foreach (var item in items)
        {
            seq++;
            db.QualityStandardItems.Add(new QualityStandardItem
            {
                StandardId = standardId, Seq = item.Seq > 0 ? item.Seq : seq,
                Name = item.Name!.Trim(), Unit = item.Unit?.Trim() ?? "", Nominal = item.Nominal,
                LowerTolerance = item.LowerTolerance, UpperTolerance = item.UpperTolerance,
                Required = item.Required, Method = item.Method?.Trim() ?? "", TagId = item.TagId,
                Description = item.Description?.Trim() ?? ""
            });
        }
    }

    private static async Task<List<QualityStandardView>> ViewManyAsync(ConfigDbContext db, IReadOnlyList<QualityStandard> rows, CancellationToken ct)
    {
        if (rows.Count == 0) return [];
        var ids = rows.Select(x => x.Id).ToArray();
        var productIds = rows.Select(x => x.ProductId).Distinct().ToArray();
        var unitIds = rows.Select(x => x.ProcessUnitId).Distinct().ToArray();
        var products = await db.ProductionProducts.AsNoTracking().Where(x => productIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var units = await db.ProcessUnits.AsNoTracking().Where(x => unitIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var items = await db.QualityStandardItems.AsNoTracking().Where(x => ids.Contains(x.StandardId))
            .OrderBy(x => x.Seq).ToListAsync(ct);
        var itemsByStandard = items.GroupBy(x => x.StandardId).ToDictionary(g => g.Key, g => g.ToList());
        return rows.Select(x => new QualityStandardView(x.Id, x.Name, x.ProductId, products.GetValueOrDefault(x.ProductId),
            x.ProcessUnitId, units.GetValueOrDefault(x.ProcessUnitId), x.Version, x.Status.ToString(),
            x.EffectiveFrom, x.EffectiveTo, x.Description, x.Revision, x.UpdatedTs, x.UpdatedBy,
            (itemsByStandard.GetValueOrDefault(x.Id) ?? []).Select(item => new QualityStandardItemView(
                item.Id, item.Seq, item.Name, item.Unit, item.Nominal, item.LowerTolerance, item.UpperTolerance,
                item.Required, item.Method, item.TagId, item.Description)).ToList())).ToList();
    }
}
