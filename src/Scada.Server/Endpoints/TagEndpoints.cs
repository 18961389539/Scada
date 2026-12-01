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
            string? sort,
            string? order,
            int? skip,
            int? take,
            HttpContext http,
            IDbContextFactory<ConfigDbContext> contextFactory,
            IDbContextFactory<RuntimeDbContext> runtime,
            IRealtimeCache cache,
            CancellationToken cancellationToken) =>
        {
            await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
            var query = db.Tags.AsNoTracking();
            if (deviceId is int id) query = query.Where(x => x.DeviceId == id);
            var only = ParseIds(ids);
            if (only is { Length: > 0 }) query = query.Where(x => only.Contains(x.Id));
            var devices = ParseIds(deviceIds);
            if (devices is { Length: > 0 }) query = query.Where(x => x.DeviceId != null && devices.Contains(x.DeviceId.Value));

            if (!string.IsNullOrWhiteSpace(search))
            {
                var keyword = search.Trim();
                var namedDevices = await db.Devices.AsNoTracking().Where(x => x.Name.Contains(keyword)).Select(x => x.Id).ToListAsync(cancellationToken);
                query = query.Where(x => x.Name.Contains(keyword) || (x.Description != null && x.Description.Contains(keyword))
                    || (x.DeviceId != null && namedDevices.Contains(x.DeviceId.Value)));
            }

            var access = await http.GetAccessAsync();
            var tags = (await query.OrderBy(x => x.DeviceId).ThenBy(x => x.Address).ToListAsync(cancellationToken))
                .Where(x => access.CanTag(Permission.View, x.Id)).ToList();
            if (take is not int pageSize || pageSize <= 0) return Results.Ok(tags);

            pageSize = Math.Clamp(pageSize, 1, 500);
            // 未采集到值的测点同样算异常：否则停用设备或新配置测点在顶部统计里会显示为 0。
            var abnormal = tags.Count(tag => cache.Get(tag.Id) is not { Quality: TagQuality.Good });
            // 与 X-Abnormal-Count 保持同一口径：没有缓存的测点算异常，只有明确 Good 才算正常。
            var scoped = quality switch
            {
                "good" => tags.Where(tag => cache.Get(tag.Id) is { Quality: TagQuality.Good }).ToList(),
                "abnormal" => tags.Where(tag => cache.Get(tag.Id) is not { Quality: TagQuality.Good }).ToList(),
                _ => tags
            };
            if (sort == "abnormal")
            {
                var scopedIds = scoped.Select(tag => tag.Id).ToArray();
                await using var operational = await runtime.CreateDbContextAsync(cancellationToken);
                var alarms = await operational.AlarmEvents.AsNoTracking()
                    .Where(alarm => alarm.EndTs == null && alarm.TagId != null && scopedIds.Contains(alarm.TagId.Value))
                    .Select(alarm => new { TagId = alarm.TagId!.Value, alarm.Level })
                    .ToListAsync(cancellationToken);
                var rank = alarms.GroupBy(alarm => alarm.TagId).ToDictionary(group => group.Key, group => group.Any(alarm => alarm.Level == AlarmLevel.Critical) ? 4 : 3);
                int Rank(Tag tag) => rank.TryGetValue(tag.Id, out var alarmRank) ? alarmRank : cache.Get(tag.Id) is { Quality: not TagQuality.Good } ? 2 : 0;
                scoped = scoped.OrderByDescending(Rank).ThenBy(tag => tag.Id).ToList();
            }
            else if (sort is "id" or "name")
            {
                // 排序必须在 skip/take 之前做：分页后只排当前页，会让"按名称排序"看起来只对 100 条生效。
                // 名称用 OrdinalIgnoreCase 而非 CurrentCulture：服务器与容器语言环境不同时顺序才不会漂移。
                var descending = order is "desc" or "descending";
                scoped = sort == "id"
                    ? (descending ? scoped.OrderByDescending(tag => tag.Id) : scoped.OrderBy(tag => tag.Id)).ToList()
                    : (descending
                        ? scoped.OrderByDescending(tag => tag.Name, StringComparer.OrdinalIgnoreCase)
                        : scoped.OrderBy(tag => tag.Name, StringComparer.OrdinalIgnoreCase)).ToList();
            }

            http.Response.Headers["X-Total-Count"] = scoped.Count.ToString();
            http.Response.Headers["X-Abnormal-Count"] = abnormal.ToString();
            return Results.Ok(scoped.Skip(Math.Max(0, skip ?? 0)).Take(pageSize).ToList());
        }).Produces<List<Tag>>(StatusCodes.Status200OK);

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
            await using var runtime = await runtimeFactory.CreateDbContextAsync(cancellationToken);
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
                await db.SaveChangesAsync(cancellationToken);
                runtime.OperationLogs.Add(Audit.Change(http,
                    $"替换测点引用 #{source.Id} {source.Name} → #{target.Id} {target.Name}（画面 {result.Screens}、模板 {result.Templates}、报警规则 {result.AlarmRules}、顺控 {result.Sequences}、配方 {result.Recipes}）",
                    "Tag", source.Id, null, new { sourceTagId = source.Id, targetTagId = target.Id, result.Screens, result.Templates, result.AlarmRules, result.Sequences, result.Recipes }));
                await runtime.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                await reloader.ReloadAsync(cancellationToken);
                return Results.Ok(result);
            }
            catch (TagRebindException ex)
            {
                await transaction.RollbackAsync(cancellationToken);
                return ex.Forbidden
                    ? Results.Json(new { message = ex.Message }, statusCode: StatusCodes.Status403Forbidden)
                    : EndpointHelpers.ValidationProblem(
                        [EndpointHelpers.Issue("tag.rebind.invalid", null, ex.Message)]);
            }
            catch (DbUpdateConcurrencyException)
            {
                await transaction.RollbackAsync(cancellationToken);
                return Results.Conflict(new { message = "配置已被其他用户修改，请刷新后重试" });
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
            await using var runtimeDb = await runtimeFactory.CreateDbContextAsync(cancellationToken);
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
            await using var runtimeDb = await runtimeFactory.CreateDbContextAsync(cancellationToken);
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
            runtimeDb.OperationLogs.Add(Audit.Change(http, $"批量创建测点：{device.Name}（{tags.Count} 个）", "Tag", null, null,
                new { deviceId = device.Id, count = tags.Count, names = tags.Select(x => x.Name).Take(50) }));
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                await runtimeDb.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                return EndpointHelpers.ValidationProblem(
                    [EndpointHelpers.Issue("tag.name.conflict", nameof(Tag.Name), "测点名称与现有配置冲突，请调整名称后重试")]);
            }

            await reloader.ReloadAsync(cancellationToken);
            return Results.Ok(new TagBatchCreated(tags.Count));
        }).Produces<TagBatchCreated>(StatusCodes.Status200OK).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();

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
                return Results.Conflict(new { message = result.Message ?? Scada.Core.Configuration.ConfigRevision.ConflictMessage, issues = result.Issues.Select(issue => issue.ToApiIssue()).ToArray() });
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
                ? Results.Conflict(new { message = result.Message, issues = result.Issues.Select(issue => issue.ToApiIssue()).ToArray() })
                : EndpointHelpers.ValidationProblem(result.Issues.Select(issue => issue.ToApiIssue()).ToArray(), result.Message);
        }).Produces(StatusCodes.Status204NoContent).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();

        group.MapGet("/export", async (
            int? deviceId,
            string? search,
            string? ids,
            string? deviceIds,
            string? quality,
            HttpContext http,
            IDbContextFactory<ConfigDbContext> contextFactory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
            IRealtimeCache cache,
            TagExcelService excel,
            CancellationToken cancellationToken) =>
        {
            var access = await http.GetAccessAsync();
            await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
            // 与列表相同的筛选（不含分页），再限制为当前用户有配置权限的区域。
            var tagQuery = db.Tags.AsNoTracking();
            if (deviceId is int exportDevice) tagQuery = tagQuery.Where(x => x.DeviceId == exportDevice);
            var only = ParseIds(ids);
            if (only is { Length: > 0 }) tagQuery = tagQuery.Where(x => only.Contains(x.Id));
            var deviceFilter = ParseIds(deviceIds);
            if (deviceFilter is { Length: > 0 }) tagQuery = tagQuery.Where(x => x.DeviceId != null && deviceFilter.Contains(x.DeviceId.Value));
            if (!string.IsNullOrWhiteSpace(search))
            {
                var keyword = search.Trim();
                var namedDevices = await db.Devices.AsNoTracking().Where(x => x.Name.Contains(keyword)).Select(x => x.Id).ToListAsync(cancellationToken);
                tagQuery = tagQuery.Where(x => x.Name.Contains(keyword) || (x.Description != null && x.Description.Contains(keyword))
                    || (x.DeviceId != null && namedDevices.Contains(x.DeviceId.Value)));
            }
            var devices = (await db.Devices.AsNoTracking().ToListAsync(cancellationToken)).Where(x => access.Has(Permission.Configure, x.AreaId)).ToList();
            var visible = devices.Select(x => x.Id).ToHashSet();
            var tags = (await tagQuery.ToListAsync(cancellationToken)).Where(x => x.DeviceId is int d && visible.Contains(d)).ToList();
            tags = quality switch
            {
                "good" => tags.Where(tag => cache.Get(tag.Id) is { Quality: TagQuality.Good }).ToList(),
                "abnormal" => tags.Where(tag => cache.Get(tag.Id) is not { Quality: TagQuality.Good }).ToList(),
                _ => tags
            };
            var usedDevices = devices.Where(d => tags.Any(tag => tag.DeviceId == d.Id)).ToList();
            var bytes = excel.Export(usedDevices, tags);
            return Results.File(
                bytes,
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                $"tags_{DateTime.Now:yyyyMMddHHmmss}.xlsx");
        }).RequireAuthorization(AccessPolicies.Configure);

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
                return Results.Conflict(new { message = ex.Message, issues = new[] { new Scada.Core.Models.ValidationIssue(Scada.Core.Configuration.ConfigRevision.ConflictCode, Scada.Core.Configuration.ConfigRevision.Field, ex.Message).ToApiIssue() } });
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
