using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Auth;

namespace Scada.Server.Endpoints;

public sealed record QualitySnBindingRequest(
    string? Sn, string? BatchNo, string? Product, int AreaId, int? DeviceId, int? ProcessUnitId,
    bool Active = true, string? Source = null, int? ProductId = null);

public sealed record QualitySnBindingView(
    int Id, string Sn, string BatchNo, string Product, int? ProductId, int AreaId, int? DeviceId,
    int? ProcessUnitId, bool Active, string Source, string CreatedBy, long CreatedTs, long UpdatedTs);

public sealed record QualitySnCandidateView(
    string Source, int? BindingId, string Sn, string BatchNo, string Product, int? ProductId,
    int AreaId, int? DeviceId, int? ProcessUnitId, long Ts);

public sealed record QualitySnMatchView(string Status, IReadOnlyList<QualitySnCandidateView> Candidates);

public sealed record QualitySnImportRequest(string? Csv);

public sealed record QualitySnImportResult(int Imported, int Updated, int Skipped, IReadOnlyList<string> Errors);

public static class QualitySnBindingEndpoints
{
    public static void Map(RouteGroupBuilder app)
    {
        var group = app.MapGroup("/sn-bindings");

        group.MapGet("", async (string? search, int? areaId, bool? active, HttpContext http,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var query = runtime.QualitySnBindings.AsNoTracking();
            if (access.AreasWith(Permission.View) is { } visible)
            {
                var areas = visible.ToArray();
                query = query.Where(x => areas.Contains(x.AreaId));
            }
            if (areaId is int area) query = query.Where(x => x.AreaId == area);
            if (active is bool flag) query = query.Where(x => x.Active == flag);
            var keyword = search?.Trim();
            if (keyword is { Length: > 0 })
                query = query.Where(x => x.Sn.Contains(keyword) || x.BatchNo.Contains(keyword) || x.Product.Contains(keyword));
            var rows = await query.OrderByDescending(x => x.UpdatedTs).Take(2000).ToListAsync(ct);
            return Results.Ok(rows.Select(View).ToList());
        }).Produces<IReadOnlyList<QualitySnBindingView>>();

        app.MapGet("/sn-match", async (string? sn, HttpContext http,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            var value = sn?.Trim() ?? "";
            if (value.Length == 0) return EndpointHelpers.BadRequest("扫描或输入 SN");
            var access = await http.GetAccessAsync();
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var bindings = await runtime.QualitySnBindings.AsNoTracking()
                .Where(x => x.Sn == value && x.Active).ToListAsync(ct);
            if (access.AreasWith(Permission.View) is { } visible)
            {
                var areas = visible.ToArray();
                bindings = bindings.Where(x => areas.Contains(x.AreaId)).ToList();
            }
            var candidates = bindings.Select(x => new QualitySnCandidateView(
                "Binding", x.Id, x.Sn, x.BatchNo, x.Product, x.ProductId, x.AreaId, x.DeviceId, x.ProcessUnitId, x.UpdatedTs)).ToList();
            if (candidates.Count == 0)
            {
                var history = await runtime.QualityInspections.AsNoTracking()
                    .Where(x => x.Sn == value).OrderByDescending(x => x.Ts).Take(20).ToListAsync(ct);
                if (access.AreasWith(Permission.View) is { } canSee)
                {
                    var areas = canSee.ToArray();
                    history = history.Where(x => areas.Contains(x.AreaId)).ToList();
                }
                candidates = history
                    .GroupBy(x => new { x.BatchNo, x.Product, x.AreaId, x.DeviceId, x.ProcessUnitId })
                    .Select(g => new QualitySnCandidateView(
                        "History", null, value, g.Key.BatchNo, g.Key.Product, null, g.Key.AreaId,
                        g.Key.DeviceId, g.Key.ProcessUnitId, g.Max(x => x.Ts)))
                    .Take(10).ToList();
            }
            var status = candidates.Count switch { 0 => "None", 1 => "Unique", _ => "Ambiguous" };
            return Results.Ok(new QualitySnMatchView(status, candidates));
        }).Produces<QualitySnMatchView>();

        group.MapPost("", async (QualitySnBindingRequest request, HttpContext http,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            var error = await ValidateAsync(http, request, ct);
            if (error is not null) return error;
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var sn = request.Sn!.Trim();
            if (await runtime.QualitySnBindings.AnyAsync(x => x.Sn == sn, ct))
                return EndpointHelpers.BadRequest("该 SN 已存在归属记录");
            var now = ScadaTime.NowMs();
            var row = new QualitySnBinding
            {
                Sn = sn, BatchNo = request.BatchNo?.Trim() ?? "", Product = request.Product?.Trim() ?? "",
                ProductId = request.ProductId, AreaId = request.AreaId, DeviceId = request.DeviceId,
                ProcessUnitId = request.ProcessUnitId, Active = request.Active,
                Source = string.IsNullOrWhiteSpace(request.Source) ? "Manual" : request.Source.Trim(),
                CreatedBy = http.User.GetUserName(), CreatedTs = now, UpdatedTs = now
            };
            runtime.QualitySnBindings.Add(row);
            await runtime.SaveChangesAsync(ct);
            return Results.Created($"/api/quality/sn-bindings/{row.Id}", View(row));
        }).RequireAuthorization(AccessPolicies.Control).MarkConfigurationWrite().Produces<QualitySnBindingView>();

        group.MapPut("/{id:int}", async (int id, QualitySnBindingRequest request, HttpContext http,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            var error = await ValidateAsync(http, request, ct);
            if (error is not null) return error;
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var row = await runtime.QualitySnBindings.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (row is null) return Results.NotFound();
            if (!(await http.GetAccessAsync()).Has(Permission.Control, row.AreaId))
                return await Audit.ForbidAsync(http, $"修改 SN 归属 {row.Sn}", "无该区域控制权限", "QualitySnBinding", id);
            var sn = request.Sn!.Trim();
            if (await runtime.QualitySnBindings.AnyAsync(x => x.Id != id && x.Sn == sn, ct))
                return EndpointHelpers.BadRequest("该 SN 已存在归属记录");
            row.Sn = sn;
            row.BatchNo = request.BatchNo?.Trim() ?? "";
            row.Product = request.Product?.Trim() ?? "";
            row.ProductId = request.ProductId;
            row.AreaId = request.AreaId;
            row.DeviceId = request.DeviceId;
            row.ProcessUnitId = request.ProcessUnitId;
            row.Active = request.Active;
            row.Source = string.IsNullOrWhiteSpace(request.Source) ? row.Source : request.Source.Trim();
            row.UpdatedTs = ScadaTime.NowMs();
            await runtime.SaveChangesAsync(ct);
            return Results.Ok(View(row));
        }).RequireAuthorization(AccessPolicies.Control).MarkConfigurationWrite().Produces<QualitySnBindingView>();

        group.MapDelete("/{id:int}", async (int id, HttpContext http,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var row = await runtime.QualitySnBindings.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (row is null) return Results.NotFound();
            if (!(await http.GetAccessAsync()).Has(Permission.Control, row.AreaId))
                return await Audit.ForbidAsync(http, $"删除 SN 归属 {row.Sn}", "无该区域控制权限", "QualitySnBinding", id);
            runtime.QualitySnBindings.Remove(row);
            await runtime.SaveChangesAsync(ct);
            return Results.Ok(new { deleted = true });
        }).RequireAuthorization(AccessPolicies.Control).MarkConfigurationWrite().Produces<object>();

        group.MapPost("/import", async (QualitySnImportRequest request, HttpContext http,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            var lines = (request.Csv ?? "").Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
            var imported = 0; var updated = 0; var skipped = 0; var errors = new List<string>();
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            for (var index = 0; index < lines.Length; index++)
            {
                var line = lines[index].Trim();
                if (line.Length == 0) continue;
                if (index == 0 && line.Contains("SN", StringComparison.OrdinalIgnoreCase)) continue;
                var cells = line.Split(',');
                if (cells.Length < 4)
                {
                    skipped++; errors.Add($"第 {index + 1} 行：至少需要 SN,批次,产品,区域ID");
                    continue;
                }
                if (!int.TryParse(cells[3].Trim(), out var areaId) || !access.Has(Permission.Control, areaId))
                {
                    skipped++; errors.Add($"第 {index + 1} 行：区域无效或无权限");
                    continue;
                }
                var sn = cells[0].Trim();
                if (sn.Length == 0 || sn.Length > 200)
                {
                    skipped++; errors.Add($"第 {index + 1} 行：SN 为空或过长");
                    continue;
                }
                int? deviceId = cells.Length > 4 && int.TryParse(cells[4].Trim(), out var device) ? device : null;
                int? unitId = cells.Length > 5 && int.TryParse(cells[5].Trim(), out var unit) ? unit : null;
                var row = await runtime.QualitySnBindings.FirstOrDefaultAsync(x => x.Sn == sn, ct);
                var now = ScadaTime.NowMs();
                if (row is null)
                {
                    row = new QualitySnBinding { Sn = sn, CreatedBy = http.User.GetUserName(), CreatedTs = now, Source = "Import" };
                    runtime.QualitySnBindings.Add(row);
                    imported++;
                }
                else
                {
                    if (!access.Has(Permission.Control, row.AreaId))
                    {
                        skipped++; errors.Add($"第 {index + 1} 行：原记录不在可控制区域");
                        continue;
                    }
                    updated++;
                }
                row.BatchNo = cells[1].Trim();
                row.Product = cells[2].Trim();
                row.AreaId = areaId;
                row.DeviceId = deviceId;
                row.ProcessUnitId = unitId;
                row.Active = true;
                row.Source = "Import";
                row.UpdatedTs = now;
            }
            await runtime.SaveChangesAsync(ct);
            return Results.Ok(new QualitySnImportResult(imported, updated, skipped, errors.Take(50).ToList()));
        }).RequireAuthorization(AccessPolicies.Control).MarkConfigurationWrite().Produces<QualitySnImportResult>();
    }

    private static async Task<IResult?> ValidateAsync(HttpContext http, QualitySnBindingRequest request, CancellationToken ct)
    {
        var sn = request.Sn?.Trim() ?? "";
        if (sn.Length == 0) return EndpointHelpers.BadRequest("SN 不能为空");
        if (sn.Length > 200) return EndpointHelpers.BadRequest("SN 过长（最多 200 个字符）");
        if ((request.BatchNo?.Trim().Length ?? 0) > 100) return EndpointHelpers.BadRequest("批次号过长");
        if ((request.Product?.Trim().Length ?? 0) > 100) return EndpointHelpers.BadRequest("产品名称过长");
        var access = await http.GetAccessAsync();
        if (!access.Has(Permission.Control, request.AreaId))
            return await Audit.ForbidAsync(http, "维护 SN 归属", "无该区域控制权限", "QualitySnBinding", null);
        return null;
    }

    internal static QualitySnBindingView View(QualitySnBinding row) => new(
        row.Id, row.Sn, row.BatchNo, row.Product, row.ProductId, row.AreaId, row.DeviceId,
        row.ProcessUnitId, row.Active, row.Source, row.CreatedBy, row.CreatedTs, row.UpdatedTs);
}