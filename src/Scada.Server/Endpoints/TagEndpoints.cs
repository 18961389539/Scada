using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Protocols;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Services;
using Scada.Server.Auth;
using Scada.Server.Infrastructure.Authorization;
using Scada.Server.Infrastructure.Paging;
using Scada.Server.Infrastructure.Query;

namespace Scada.Server.Endpoints;

public sealed record TagRequest(
    int DeviceId,
    string Name,
    string? Description,
    TagArea Area,
    int Address,
    TagDataType DataType,
    double Scale,
    double Offset,
    string? Unit,
    bool Writable,
    ArchiveMode ArchiveMode,
    double Deadband,
    int ArchivePeriodSec,
    double? MinValue,
    double? MaxValue, int DbNumber = 1, int BitOffset = 0, string NodeId = "", int? ScanRateMs = null, int TextLength = 0, long? Revision = null);

public sealed record TagRebindRequest(int TargetTagId);

// 批量建点沿用单条测点的校验规则，由服务端一次性校验并原子写入。
public sealed record TagBatchItem(
    string Name,
    TagArea Area,
    int Address,
    TagDataType DataType,
    string? Description = null,
    int DbNumber = 1,
    int BitOffset = 0,
    string NodeId = "",
    double Scale = 1,
    double Offset = 0,
    string? Unit = null,
    bool Writable = false,
    ArchiveMode ArchiveMode = ArchiveMode.OnChange,
    double Deadband = 0,
    int ArchivePeriodSec = 600,
    double? MinValue = null,
    double? MaxValue = null,
    int? ScanRateMs = null,
    int TextLength = 0);

public sealed record TagBatchRequest(int DeviceId, List<TagBatchItem>? Tags);

public sealed record TagBatchCreated(int Created);

public sealed record TagDeleteCheckRequest(List<int>? Ids);

public sealed record TagDeleteCheckReference(string Category, int Count);

public sealed record TagDeleteCheckItem(int Id, string Name, IReadOnlyList<TagDeleteCheckReference>? References = null);

public sealed record TagDeleteCheckView(
    IReadOnlyList<TagDeleteCheckItem> Deletable,
    IReadOnlyList<TagDeleteCheckItem> Referenced,
    IReadOnlyList<TagDeleteCheckItem> Unverifiable);

public static class TagEndpoints
{
    private static int[]? ParseIds(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var ids = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(part => int.TryParse(part, out var id) ? id : 0).Where(id => id > 0).Distinct().Take(500).ToArray();
        return ids.Length == 0 ? [0] : ids;
    }

    public static void MapTagEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/tags").AddEndpointFilter<AuditFailuresFilter>();

        group.MapGet("", async (
            int? deviceId,
            string? search,
            string? ids,
            string? deviceIds,
            string? quality,
            string? state,
            string? sort,
            string? order,
            int? skip,
            int? take,
            bool? includeAbnormal,
            HttpContext http,
            TagQueryService tags,
            CancellationToken cancellationToken) =>
        {
            var access = await http.GetAccessAsync();
            var size = PageLimits.Resolve(access, take);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var result = await tags.QueryAsync(new TagQueryRequest(
                deviceId, search, ParseIds(ids), ParseIds(deviceIds), quality, sort, order, skip, take,
                includeAbnormal ?? true, state), access, cancellationToken);
            sw.Stop();
            if (result.Paged)
            {
                http.Response.Headers["X-Total-Count"] = result.Total.ToString();
                http.Response.Headers["X-Abnormal-Count"] = result.Abnormal.ToString();
                http.Response.Headers["X-Bad-Quality-Count"] = result.BadQuality.ToString();
                http.Response.Headers["X-Stale-Count"] = result.Stale.ToString();
                http.Response.Headers["X-Missing-Count"] = result.Missing.ToString();
            }
            PageGovernance.Apply(http, size, result.Items,
                hasMore: result.Paged && result.Total > Math.Max(0, skip ?? 0) + result.Items.Count,
                queryTimeMs: sw.Elapsed.TotalMilliseconds);
            return Results.Ok(result.Items);
        }).Produces<List<Tag>>(StatusCodes.Status200OK).RequireAuthorization(AccessPolicies.For(AccessResource.Tag, AccessAction.List));

        group.MapGet("/anomaly-summary", async (
            string? groupBy,
            int? deviceId,
            string? search,
            string? ids,
            string? deviceIds,
            string? quality,
            string? state,
            HttpContext http,
            TagQueryService tags,
            CancellationToken cancellationToken) =>
        {
            var access = await http.GetAccessAsync();
            var groupedBy = groupBy is "area" or "gateway" ? groupBy : "device";
            var result = await tags.AnomalySummaryAsync(new TagQueryRequest(
                deviceId, search, ParseIds(ids), ParseIds(deviceIds), quality, null, null, null, null, true, state),
                groupedBy, access, cancellationToken);
            return Results.Ok(result);
        }).Produces<List<TagAnomalySummaryItem>>(StatusCodes.Status200OK);

        group.MapGet("/{id:int}", async (
            int id,
            HttpContext http,
            IDbContextFactory<ConfigDbContext> contextFactory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
            CancellationToken cancellationToken) =>
        {
            var access = await http.GetAccessAsync();
            await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
            var tag = await db.Tags.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
            return tag is null || !access.CanTag(Permission.View, id) ? Results.NotFound() : Results.Ok(tag);
        }).Produces<Tag>(StatusCodes.Status200OK);

        group.MapGet("/{id:int}/usage", async (
            int id,
            HttpContext http,
            IDbContextFactory<ConfigDbContext> contextFactory,
            TagUsageService usage,
            CancellationToken cancellationToken) =>
        {
            var access = await http.GetAccessAsync();
            if (!access.CanTag(Permission.Configure, id)) return Results.NotFound();
            await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
            var tag = await db.Tags.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
            return tag is null ? Results.NotFound() : Results.Ok(await usage.ScanAsync(db, tag, access, cancellationToken));
        }).Produces<TagUsageView>(StatusCodes.Status200OK).RequireAuthorization(AccessPolicies.Configure);

        group.MapPost("/{id:int}/rebind", async (
            int id,
            TagRebindRequest request,
            HttpContext http,
            IDbContextFactory<ConfigDbContext> contextFactory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
            TagUsageService usage, ConfigReloader reloader,
            CancellationToken cancellationToken) =>
        {
            if (request.TargetTagId <= 0 || request.TargetTagId == id)
                return EndpointHelpers.ValidationProblem(
                    [EndpointHelpers.Issue("tag.rebind.target", nameof(request.TargetTagId), "请选择另一个测点作为替换目标")]);
            await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
            var source = await db.Tags.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
            var target = await db.Tags.AsNoTracking().FirstOrDefaultAsync(x => x.Id == request.TargetTagId, cancellationToken);
            if (source is null || target is null) return Results.NotFound();
            if (source.Kind != TagKind.Physical)
                return EndpointHelpers.ValidationProblem(
                    [EndpointHelpers.Issue("tag.rebind.kind", nameof(Tag.Kind), "只有物理测点支持替换引用")]);
            if (await EndpointHelpers.RequireTagsAsync(http, [id, request.TargetTagId], Permission.Configure, $"替换测点引用 #{id}") is { } denied) return denied;
            var access = await http.GetAccessAsync();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                var result = await usage.RebindAsync(db, source, target, access, http.User.GetUserName(), cancellationToken);
                Audit.Enqueue(db, http,
                    $"替换测点引用 #{source.Id} {source.Name} → #{target.Id} {target.Name}（画面 {result.Screens}、模板 {result.Templates}、报警规则 {result.AlarmRules}、顺控 {result.Sequences}、配方 {result.Recipes}）",
                    "Tag", source.Id, null, new { sourceTagId = source.Id, targetTagId = target.Id, result.Screens, result.Templates, result.AlarmRules, result.Sequences, result.Recipes });
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                await reloader.ReloadAsync(cancellationToken);
                return Results.Ok(result);
            }
            catch (TagRebindException ex)
            {
                await transaction.RollbackAsync(cancellationToken);
                return ex.Forbidden
                    ? ApiProblem.FromStatus(403, ex.Message)
                    : EndpointHelpers.ValidationProblem(
                        [EndpointHelpers.Issue("tag.rebind.invalid", null, ex.Message)]);
            }
            catch (DbUpdateConcurrencyException)
            {
                await transaction.RollbackAsync(cancellationToken);
                return ApiProblem.Conflict("配置已被其他用户修改，请刷新后重试");
            }
        }).Produces<TagRebindResult>(StatusCodes.Status200OK).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();

        group.MapPost("", async (
            TagRequest request,
            HttpContext http,
            IDbContextFactory<ConfigDbContext> contextFactory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
            TagCommandService tags,
            CancellationToken cancellationToken) =>
        {
            await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
            var device = await db.Devices.AsNoTracking().FirstOrDefaultAsync(x => x.Id == request.DeviceId, cancellationToken);
            if (device is null)
            {
                return EndpointHelpers.ValidationProblem(
                    [EndpointHelpers.Issue("tag.device.notFound", nameof(request.DeviceId), $"设备不存在：{request.DeviceId}")]);
            }

            if (await EndpointHelpers.RequireAreaAsync(http, device.AreaId, Permission.Configure, $"创建测点：{request.Name}") is { } denied) return denied;

            // 审计行由 AuditInterceptor 在保存后自动写入（Tag 实现了 IAuditedEntity）。
            var result = await tags.CreateAsync(db, MapTag(request), device, cancellationToken);
            return result.Success
                ? Results.Created($"/api/tags/{result.Tag!.Id}", result.Tag)
                : EndpointHelpers.ValidationProblem(result.Issues.Select(issue => issue.ToApiIssue()).ToArray(), result.Message);
        }).Produces<Tag>(StatusCodes.Status201Created).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();

        group.MapPost("/batch", async (
            TagBatchRequest request,
            HttpContext http,
            IDbContextFactory<ConfigDbContext> contextFactory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
            ConfigReloader reloader, TagCommandService tagCommands,
            CancellationToken cancellationToken) =>
        {
            if (request.Tags is null || request.Tags.Count == 0)
            {
                return EndpointHelpers.ValidationProblem(
                    [EndpointHelpers.Issue("tag.batch.empty", nameof(request.Tags), "请至少生成一个测点")]);
            }

            if (request.Tags.Count > 500)
            {
                return EndpointHelpers.ValidationProblem(
                    [EndpointHelpers.Issue("tag.batch.tooMany", nameof(request.Tags), "单次批量建点最多 500 个")]);
            }

            await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
            var device = await db.Devices.AsNoTracking().FirstOrDefaultAsync(x => x.Id == request.DeviceId, cancellationToken);
            if (device is null)
            {
                return EndpointHelpers.ValidationProblem(
                    [EndpointHelpers.Issue("tag.device.notFound", nameof(request.DeviceId), $"设备不存在：{request.DeviceId}")]);
            }

            if (await EndpointHelpers.RequireAreaAsync(http, device.AreaId, Permission.Configure, $"批量创建测点：{device.Name}") is { } denied) return denied;

            var tags = new List<Tag>(request.Tags.Count);
            var issues = new List<EndpointHelpers.ApiIssue>();
            string? firstIssueMessage = null;
            for (var i = 0; i < request.Tags.Count; i++)
            {
                var item = request.Tags[i];
                var tag = MapTag(new TagRequest(
                    request.DeviceId, item.Name, item.Description, item.Area, item.Address, item.DataType,
                    item.Scale, item.Offset, item.Unit, item.Writable, item.ArchiveMode, item.Deadband,
                    item.ArchivePeriodSec, item.MinValue, item.MaxValue, item.DbNumber, item.BitOffset, item.NodeId, item.ScanRateMs, item.TextLength));
                var tagIssues = ConfigurationValidator.TagIssues(tag, device);
                if (tagIssues.Count > 0)
                {
                    firstIssueMessage ??= $"第 {i + 1} 个测点“{tag.Name}”：{tagIssues[0].Message}";
                    if (issues.Count < 20)
                        issues.AddRange(tagIssues.Take(20 - issues.Count).Select(issue => issue.ToApiIssue(i + 1)));
                    continue;
                }

                tags.Add(tag);
            }

            if (issues.Count > 0)
            {
                return EndpointHelpers.ValidationProblem(issues, firstIssueMessage);
            }

            var duplicated = tags.GroupBy(x => x.Name).Where(g => g.Count() > 1).Select(g => g.Key).Take(5).ToArray();
            if (duplicated.Length > 0)
            {
                return EndpointHelpers.ValidationProblem(
                    duplicated.Select(name => EndpointHelpers.Issue("tag.name.duplicateInBatch", nameof(Tag.Name), $"测点名称重复：{name}")).ToArray(),
                    $"测点名称重复：{string.Join("、", duplicated)}");
            }

            if (await tagCommands.ValidateLaneBudgetAsync(db, device, tags.Select(x => x.ScanRateMs), null, cancellationToken) is string laneError)
            {
                return EndpointHelpers.ValidationProblem(
                    [EndpointHelpers.Issue("tag.scanRate.laneBudget", nameof(Tag.ScanRateMs), laneError)]);
            }

            var names = tags.Select(x => x.Name).ToArray();
            var existing = await db.Tags.AsNoTracking()
                .Where(x => x.DeviceId == device.Id && names.Contains(x.Name))
                .Select(x => x.Name)
                .Take(20)
                .ToListAsync(cancellationToken);
            if (existing.Count > 0)
            {
                return EndpointHelpers.ValidationProblem(
                    existing.Select(name => EndpointHelpers.Issue("tag.name.exists", nameof(Tag.Name), $"测点名称已存在：{name}")).ToArray(),
                    $"测点名称已存在：{string.Join("、", existing)}");
            }

            var others = await db.Tags.AsNoTracking()
                .Where(x => x.DeviceId == device.Id && x.Kind == TagKind.Physical)
                .ToListAsync(cancellationToken);
            var overlaps = AddressOverlap.ConflictsAmong(tags.Concat(others), device);
            if (overlaps.Count > 0)
            {
                return EndpointHelpers.ValidationProblem(
                    overlaps.Take(20).Select(o => EndpointHelpers.Issue(AddressOverlap.IssueCode, nameof(Tag.Address),
                        $"与测点「{o.OtherTagName}」{(o.OtherTagId > 0 ? $"#{o.OtherTagId}" : "")}冲突：{o.Reason}")).ToArray(),
                    $"地址重叠：{AddressOverlap.FormatList(overlaps)}");
            }

            // 批量建点最多 500 个：逐条审计会淹没记录，改为保留下面这一条汇总。
            using var batchAudit = Scada.Core.Security.AuditContext.Suppress();
            db.Tags.AddRange(tags);
            Audit.Enqueue(db, http, $"批量创建测点：{device.Name}（{tags.Count} 个）", "Tag", null, null,
                new { deviceId = device.Id, count = tags.Count, names = tags.Select(x => x.Name).Take(50) });
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                return EndpointHelpers.ValidationProblem(
                    [EndpointHelpers.Issue("tag.name.conflict", nameof(Tag.Name), "测点名称与现有配置冲突，请调整名称后重试")]);
            }

            await reloader.ReloadAsync(cancellationToken);
            return Results.Ok(new TagBatchCreated(tags.Count));
        }).Produces<TagBatchCreated>(StatusCodes.Status200OK).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();

        // 批量删除前先分组：可删除 / 被引用 / 无法核实。只读预检，真正删除仍由 DELETE 端点逐点复核。
        group.MapPost("/delete-check", async (
            TagDeleteCheckRequest request,
            HttpContext http,
            IDbContextFactory<ConfigDbContext> contextFactory,
            TagUsageService usage,
            CancellationToken cancellationToken) =>
        {
            var ids = (request.Ids ?? [])
                .Where(id => id > 0)
                .Distinct()
                .Take(500)
                .ToArray();
            if (ids.Length == 0)
            {
                return EndpointHelpers.ValidationProblem(
                    [EndpointHelpers.Issue("tag.deleteCheck.empty", nameof(request.Ids), "请至少选择一个测点")]);
            }

            var access = await http.GetAccessAsync();
            await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
            var tags = await db.Tags.AsNoTracking()
                .Where(x => ids.Contains(x.Id))
                .ToListAsync(cancellationToken);
            var allowed = tags
                .Where(tag => access.CanTag(Permission.Configure, tag.Id))
                .ToDictionary(tag => tag.Id);
            var scan = await usage.ScanManyDetailedAsync(db, allowed.Keys.ToArray(), cancellationToken);
            var references = scan.References
                .GroupBy(item => item.TagId)
                .ToDictionary(group => group.Key, group => group.ToList());

            var deletable = new List<TagDeleteCheckItem>();
            var referenced = new List<TagDeleteCheckItem>();
            var unverifiable = new List<TagDeleteCheckItem>();
            foreach (var id in ids)
            {
                if (!allowed.TryGetValue(id, out var tag))
                {
                    // 不存在或无权查看的测点不返回名称，避免通过预检探测其他区域的配置。
                    unverifiable.Add(new(id, $"#{id}"));
                    continue;
                }
                if (tag.Kind != TagKind.Physical)
                {
                    unverifiable.Add(new(id, tag.Name));
                    continue;
                }
                if (references.TryGetValue(id, out var found) && found.Count > 0)
                {
                    referenced.Add(new(id, tag.Name, found
                        .GroupBy(item => item.Reference.Category)
                        .OrderBy(group => group.Key)
                        .Select(group => new TagDeleteCheckReference(group.Key, group.Count()))
                        .ToList()));
                    continue;
                }
                if (scan.Unreadable)
                {
                    unverifiable.Add(new(id, tag.Name));
                    continue;
                }
                deletable.Add(new(id, tag.Name));
            }

            return Results.Ok(new TagDeleteCheckView(deletable, referenced, unverifiable));
        })
            .Produces<TagDeleteCheckView>(StatusCodes.Status200OK)
            .RequireAuthorization(AccessPolicies.Configure)
            .MarkReadOnlyQuery();

        group.MapPut("/{id:int}", async (
            int id,
            TagRequest request,
            HttpContext http,
            IDbContextFactory<ConfigDbContext> contextFactory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
            TagCommandService tags,
            CancellationToken cancellationToken) =>
        {
            await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
            await using var runtimeDb = await runtimeFactory.CreateDbContextAsync(cancellationToken);
            var tag = await db.Tags.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
            if (tag is null)
            {
                return Results.NotFound();
            }

            if (await EndpointHelpers.RequireTagsAsync(http, [id], Permission.Configure, $"修改测点 #{id}") is { } denied) return denied;

            var device = await db.Devices.AsNoTracking().FirstOrDefaultAsync(x => x.Id == request.DeviceId, cancellationToken);
            if (device is null)
            {
                return EndpointHelpers.ValidationProblem(
                    [EndpointHelpers.Issue("tag.device.notFound", nameof(request.DeviceId), $"设备不存在：{request.DeviceId}")]);
            }

            if (await EndpointHelpers.RequireAreaAsync(http, device.AreaId, Permission.Configure, $"修改测点 #{id} 归属设备") is { } deniedTarget) return deniedTarget;
            var updated = MapTag(request);
            updated.Id = id;
            var result = await tags.UpdateAsync(db, tag, updated, device, cancellationToken, request.Revision);
            if (result.Error == TagCommandError.Conflict)
                return ApiProblem.Conflict(result.Message ?? Scada.Core.Configuration.ConfigRevision.ConflictMessage, result.Issues.Select(issue => issue.ToApiIssue()).ToArray());
            return result.Success
                ? Results.Ok(result.Tag)
                : EndpointHelpers.ValidationProblem(result.Issues.Select(issue => issue.ToApiIssue()).ToArray(), result.Message);
        }).Produces<Tag>(StatusCodes.Status200OK).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();

        group.MapDelete("/{id:int}", async (
            int id,
            HttpContext http,
            IDbContextFactory<ConfigDbContext> contextFactory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
            TagCommandService tags,
            CancellationToken cancellationToken) =>
        {
            await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
            await using var runtimeDb = await runtimeFactory.CreateDbContextAsync(cancellationToken);
            var tag = await db.Tags.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
            if (tag is null)
            {
                return Results.NotFound();
            }

            if (await EndpointHelpers.RequireTagsAsync(http, [id], Permission.Configure, $"删除测点 #{id}") is { } denied) return denied;

            var result = await tags.DeleteAsync(db, tag, cancellationToken);
            if (result.Success) return Results.NoContent();
            return result.Error == TagCommandError.Conflict
                ? ApiProblem.Conflict(result.Message, result.Issues.Select(issue => issue.ToApiIssue()).ToArray())
                : EndpointHelpers.ValidationProblem(result.Issues.Select(issue => issue.ToApiIssue()).ToArray(), result.Message);
        }).Produces(StatusCodes.Status204NoContent).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();

        group.MapGet("/export", async (
            int? deviceId,
            string? search,
            string? ids,
            string? deviceIds,
            string? quality,
            bool? background,
            HttpContext http,
            IDbContextFactory<ConfigDbContext> contextFactory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
            IRealtimeCache cache,
            TagExcelService excel,
            ExportJobService jobs,
            CancellationToken cancellationToken) =>
        {
            var access = await http.GetAccessAsync();
            // 权限条件直接下推到 SQL，只取当前用户有导出（配置）权限区域的测点。
            var allowedDevices = TagVisibility.AllowedDeviceIds(access, Permission.Configure);
            var globalExport = AreaVisibility.AllowedAreas(access, Permission.Configure) is null;
            var only = ParseIds(ids);
            var deviceFilter = ParseIds(deviceIds);
            IQueryable<Tag> QueryFor(ConfigDbContext db)
            {
                IQueryable<Tag> tagQuery = db.Tags.AsNoTracking()
                .Where(tag => tag.DeviceId != null && (globalExport || allowedDevices.Contains(tag.DeviceId.Value)));
                if (deviceId is int exportDevice) tagQuery = tagQuery.Where(x => x.DeviceId == exportDevice);
                if (only is { Length: > 0 }) tagQuery = tagQuery.Where(x => only.Contains(x.Id));
                if (deviceFilter is { Length: > 0 }) tagQuery = tagQuery.Where(x => x.DeviceId != null && deviceFilter.Contains(x.DeviceId.Value));
                if (!string.IsNullOrWhiteSpace(search))
                {
                    var keyword = search.Trim();
                    var namedDevices = db.Devices.AsNoTracking().Where(x => x.Name.Contains(keyword)).Select(x => x.Id);
                    tagQuery = tagQuery.Where(x => x.Name.Contains(keyword) || (x.Description != null && x.Description.Contains(keyword))
                        || (x.DeviceId != null && namedDevices.Contains(x.DeviceId.Value)));
                }
                return tagQuery;
            }
            var maxRows = jobs.MaxExportRows;
            var fileName = $"tags_{DateTime.Now:yyyyMMddHHmmss}.xlsx";
            const string contentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
            int? estimated;
            if (background == true) estimated = null;
            else
            {
                await using var countDb = await contextFactory.CreateDbContextAsync(cancellationToken);
                estimated = await QueryFor(countDb).CountAsync(cancellationToken);
            }

            async Task<byte[]> BuildAsync(ExportJobContext ctx, CancellationToken token)
            {
                await using var exportDb = await contextFactory.CreateDbContextAsync(token);
                var tagQuery = QueryFor(exportDb);
                var tags = new List<Tag>();
                var chunk = jobs.ChunkSize;
                for (var offset = 0; offset < maxRows; offset += chunk)
                {
                    var rows = await tagQuery.OrderBy(tag => tag.Id).Skip(offset).Take(chunk).ToListAsync(token);
                    if (rows.Count == 0) break;
                    foreach (var tag in rows)
                    {
                        if (quality == "good" && cache.Get(tag.Id) is not { Quality: TagQuality.Good }) continue;
                        if (quality == "abnormal" && cache.Get(tag.Id) is { Quality: TagQuality.Good }) continue;
                        tags.Add(tag);
                        if (tags.Count >= maxRows) break;
                    }
                    ctx.Report(tags.Count, estimated);
                    if (tags.Count >= maxRows || rows.Count < chunk) break;
                    // 分片之间让出线程，避免长事务与大结果集阻塞普通查询。
                    await Task.Delay(5, token);
                }
                var usedDeviceIds = tags.Where(tag => tag.DeviceId is int).Select(tag => tag.DeviceId!.Value)
                    .Distinct().Take(2000).ToArray();
                var usedDevices = usedDeviceIds.Length == 0
                    ? []
                    : await exportDb.Devices.AsNoTracking().Where(d => usedDeviceIds.Contains(d.Id)).ToListAsync(token);
                return await Task.Run(() => excel.Export(usedDevices, tags), token);
            }

            return await jobs.DispatchAsync(http, "tags", fileName, contentType, estimated, BuildAsync, background, cancellationToken);
        }).RequireAuthorization(AccessPolicies.For(AccessResource.Tag, AccessAction.Export));

        group.MapPost("/import/preview", async (
            IFormFile file,
            IDbContextFactory<ConfigDbContext> contextFactory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
            TagExcelService excel,
            HttpContext http,
            CancellationToken cancellationToken) =>
        {
            if (!(await http.GetAccessAsync()).HasGlobal(Permission.Configure))
                return await Audit.ForbidAsync(http, "预览测点 Excel", "Excel 导入需要全部区域的配置权限");
            if (http.User.GetUserId() is not int owner) return EndpointHelpers.BadRequest("无法识别当前用户");
            var check = ValidateExcelUpload(file, xlsxOnly: true);
            if (check is not null) return check;
            try
            {
                await using var stream = file.OpenReadStream();
                return Results.Ok(await excel.PreviewAsync(stream, file.FileName, owner, contextFactory, runtimeFactory, cancellationToken));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return EndpointHelpers.BadRequest(ex.Message);
            }
        })
            .DisableAntiforgery()
            .RequireAuthorization(AccessPolicies.Configure)
            .WithMetadata(new Microsoft.AspNetCore.Http.Timeouts.RequestTimeoutAttribute(Startup.ScadaResilience.WriteTimeoutPolicy)).MarkReadOnlyQuery();

        group.MapPost("/import/{previewId}", async (
            string previewId,
            IDbContextFactory<ConfigDbContext> contextFactory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
            TagExcelService excel,
            ConfigReloader reloader,
            HttpContext http,
            CancellationToken cancellationToken) =>
        {
            if (!(await http.GetAccessAsync()).HasGlobal(Permission.Configure))
                return await Audit.ForbidAsync(http, "导入测点 Excel", "Excel 导入需要全部区域的配置权限");
            if (http.User.GetUserId() is not int owner) return EndpointHelpers.BadRequest("无法识别当前用户");
            try
            {
                var result = await excel.ApplyPreviewAsync(owner, previewId, contextFactory, runtimeFactory, owner, http.User.GetUserName(), cancellationToken);
                await reloader.ReloadAsync(cancellationToken);
                return Results.Ok(result);
            }
                        catch (Scada.Core.Configuration.ConfigRevisionConflictException ex)
            {
                return ApiProblem.Conflict(ex.Message, new[] { new Scada.Core.Models.ValidationIssue(Scada.Core.Configuration.ConfigRevision.ConflictCode, Scada.Core.Configuration.ConfigRevision.Field, ex.Message).ToApiIssue() });
            }
catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                return EndpointHelpers.BadRequest(ex.Message);
            }
        })
            .RequireAuthorization(AccessPolicies.Configure)
            .Produces<ImportResult>(StatusCodes.Status200OK)
            .WithMetadata(new Microsoft.AspNetCore.Http.Timeouts.RequestTimeoutAttribute(Startup.ScadaResilience.WriteTimeoutPolicy)).MarkConfigurationWrite();

        group.MapPost("/import", async (
            IFormFile file,
            IDbContextFactory<ConfigDbContext> contextFactory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
            TagExcelService excel,
            ConfigReloader reloader,
            HttpContext http,
            CancellationToken cancellationToken) =>
        {
            // 保留直接导入以兼容旧客户端；Web 界面改为先预览再应用。
            if (!(await http.GetAccessAsync()).HasGlobal(Permission.Configure))
                return await Audit.ForbidAsync(http, "导入测点 Excel", "Excel 导入需要全部区域的配置权限");
            var check = ValidateExcelUpload(file, xlsxOnly: true);
            if (check is not null) return check;

            await using var stream = file.OpenReadStream();
            var result = await excel.ImportAsync(stream, contextFactory, runtimeFactory, cancellationToken, http.User.GetUserId(), http.User.GetUserName(), file.FileName);
            await reloader.ReloadAsync(cancellationToken);
            return Results.Ok(result);
        })
            .DisableAntiforgery()
            .RequireAuthorization(AccessPolicies.Configure)
            .Produces<ImportResult>(StatusCodes.Status200OK)
            // 万点级导入同样超过默认读超时，放宽到写超时。
            .WithMetadata(new Microsoft.AspNetCore.Http.Timeouts.RequestTimeoutAttribute(Startup.ScadaResilience.WriteTimeoutPolicy)).MarkConfigurationWrite();
    }


    private static IResult? ValidateExcelUpload(IFormFile file, bool xlsxOnly)
    {
        if (file.Length == 0 || file.Length > 20 * 1024 * 1024)
            return EndpointHelpers.BadRequest("文件为空或超过 20 MB");
        var extension = Path.GetExtension(file.FileName);
        if (xlsxOnly)
            return extension.Equals(".xlsx", StringComparison.OrdinalIgnoreCase) ? null : EndpointHelpers.BadRequest("仅支持 .xlsx 文件");
        return extension.Equals(".xlsx", StringComparison.OrdinalIgnoreCase) || extension.Equals(".csv", StringComparison.OrdinalIgnoreCase)
            ? null : EndpointHelpers.BadRequest("仅支持 .xlsx 或 .csv 文件");
    }

    private static Tag MapTag(TagRequest request) => new()
    {
        DeviceId = request.DeviceId,
        Name = request.Name?.Trim() ?? "",
        Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
        Area = request.Area,
        Address = request.Address,
        DbNumber = request.DbNumber, BitOffset = request.BitOffset,
        NodeId = request.NodeId ?? "",
        DataType = request.DataType,
        TextLength = request.TextLength,
        Scale = request.Scale,
        Offset = request.Offset,
        Unit = string.IsNullOrWhiteSpace(request.Unit) ? null : request.Unit.Trim(),
        Writable = request.Writable,
        ArchiveMode = request.ArchiveMode,
        Deadband = request.Deadband,
        ArchivePeriodSec = request.ArchivePeriodSec,
        MinValue = request.MinValue,
        MaxValue = request.MaxValue,
        ScanRateMs = request.ScanRateMs is int rate && rate > 0 ? rate : null
    };
}
