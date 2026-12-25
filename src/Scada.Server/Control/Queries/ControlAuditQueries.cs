using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Scada.Core;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Control;
using Scada.Server.Auth;
using Scada.Server.Control.Dtos;
using Scada.Server.Control.Validators;
using Scada.Server.Endpoints;
using Scada.Server.Services;
using Scada.Server.Infrastructure.Paging;

namespace Scada.Server.Control.Queries;

public static class ControlAuditQueries
{
    public static async Task<IResult> AuditAsync(
        string? from, string? to, int? areaId, string? category, string? keyword, int? page, int? pageSize,
        HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        var toMs = EndpointHelpers.ParseTime(to, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        var fromMs = EndpointHelpers.ParseTime(from, toMs - (long)TimeSpan.FromDays(7).TotalMilliseconds);
        var currentPage = Math.Max(page ?? 1, 1);
        var size = PageLimits.Resolve(access, pageSize);
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);

        IQueryable<OperationLog> query = runtime.OperationLogs.AsNoTracking().Where(x => x.Ts >= fromMs && x.Ts <= toMs);
        query = category?.Trim().ToLowerInvariant() switch
        {
            "lockout" => query.Where(x => x.TargetType == "ControlLockout"),
            "mode" => query.Where(x => x.TargetType == "Device" && x.Action.StartsWith("切换控制权")),
            "request" => query.Where(x => x.TargetType == "ControlRequest"
                || (x.TargetType == "Control" && (x.Action.Contains("控制申请") || x.Action.Contains("控制复核") || x.Action.Contains("待双人复核")))),
            "sequence" => query.Where(x => x.TargetType == "ControlSequenceRun"),
            "control" => query.Where(x => x.TargetType == "Control" && !(x.Action.Contains("控制申请") || x.Action.Contains("控制复核") || x.Action.Contains("待双人复核"))),
            _ => query.Where(x => x.TargetType == "ControlLockout" || x.TargetType == "ControlRequest"
                || (x.TargetType == "Device" && x.Action.StartsWith("切换控制权"))
                || x.TargetType == "ControlSequenceRun" || x.TargetType == "Control")
        };
        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var value = keyword.Trim();
            query = query.Where(x => x.UserName.Contains(value) || x.Action.Contains(value)
                || x.Result.Contains(value) || (x.TargetId != null && x.TargetId.Contains(value)));
        }

        // 先取时间窗内最近一段候选，再按区域归属过滤；区域来自设备/测点/顺控/配方记录，不在日志行上重复存。
            var rows = await query.OrderByDescending(x => x.Ts).ThenByDescending(x => x.Id)
                .Take(Math.Clamp(size * 20, 1000, 5000)).ToListAsync(ct);
        var lockoutIds = rows.Where(x => x.TargetType == "ControlLockout")
            .Select(x => int.TryParse(x.TargetId, out var id) ? id : 0).Where(id => id > 0).Distinct().ToList();
        var lockouts = await runtime.ControlLockouts.AsNoTracking().Where(x => lockoutIds.Contains(x.Id))
            .Select(x => new { x.Id, x.DeviceId, x.TagId }).ToDictionaryAsync(x => x.Id, ct);
        static Guid? GuidInText(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            foreach (var token in text.Split([' ', '（', '）', '：', ',', ';'], StringSplitOptions.RemoveEmptyEntries))
                if (Guid.TryParse(token, out var id)) return id;
            return null;
        }
        var requestIds = rows.Where(x => x.TargetType == "ControlRequest" || x.TargetType == "Control")
            .Select(x => Guid.TryParse(x.TargetId, out var id) ? id : GuidInText(x.Result))
            .Where(id => id is not null && id != Guid.Empty).Select(id => id!.Value).Distinct().ToList();
        var requests = await runtime.ControlRequests.AsNoTracking().Where(x => requestIds.Contains(x.Id))
            .Select(x => new { x.Id, x.TagId, x.SequenceId, x.RecipeDownloadId }).ToDictionaryAsync(x => x.Id, ct);
        var downloadIds = requests.Values.Where(x => x.RecipeDownloadId != null).Select(x => x.RecipeDownloadId!.Value).Distinct().ToList();
        var downloads = await runtime.RecipeDownloads.AsNoTracking().Where(x => downloadIds.Contains(x.Id))
            .Select(x => new { x.Id, x.AreaId }).ToDictionaryAsync(x => x.Id, ct);
        var sequenceIds = requests.Values.Where(x => x.SequenceId != null).Select(x => x.SequenceId!.Value).Distinct().ToList();
        var sequences = await db.ControlSequences.AsNoTracking().Where(x => sequenceIds.Contains(x.Id))
            .Select(x => new { x.Id, x.AreaId }).ToDictionaryAsync(x => x.Id, ct);
        var runIds = rows.Where(x => x.TargetType == "ControlSequenceRun")
            .Select(x => int.TryParse(x.TargetId, out var id) ? id : 0).Where(id => id > 0).Distinct().ToList();
        var runs = await runtime.ControlSequenceRuns.AsNoTracking().Where(x => runIds.Contains(x.Id))
            .Select(x => new { x.Id, x.AreaId }).ToDictionaryAsync(x => x.Id, ct);
        var areaNames = await db.Areas.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct);

        int? AreaOf(OperationLog row)
        {
            switch (row.TargetType)
            {
                case "Device":
                    return int.TryParse(row.TargetId, out var deviceId) && access.Model.DeviceAreas.TryGetValue(deviceId, out var deviceArea) ? deviceArea : null;
                case "ControlLockout":
                    if (int.TryParse(row.TargetId, out var lockoutId) && lockouts.TryGetValue(lockoutId, out var lockout))
                    {
                        if (lockout.DeviceId is int lockoutDevice && access.Model.DeviceAreas.TryGetValue(lockoutDevice, out var lockoutArea)) return lockoutArea;
                        if (lockout.TagId is int lockoutTag) return access.Model.AreasOfTag(lockoutTag).FirstOrDefault();
                    }
                    return null;
                case "ControlRequest":
                    if (Guid.TryParse(row.TargetId, out var requestId) && requests.TryGetValue(requestId, out var request))
                    {
                        if (request.TagId is int requestTag) return access.Model.AreasOfTag(requestTag).FirstOrDefault();
                        if (request.SequenceId is int requestSequence && sequences.TryGetValue(requestSequence, out var sequence)) return sequence.AreaId;
                        if (request.RecipeDownloadId is int requestDownload && downloads.TryGetValue(requestDownload, out var download)) return download.AreaId;
                    }
                    return null;
                case "ControlSequenceRun":
                    return int.TryParse(row.TargetId, out var runId) && runs.TryGetValue(runId, out var run) ? run.AreaId : null;
                case "Control":
                    if (row.TagId is int tagId) return access.Model.AreasOfTag(tagId).FirstOrDefault();
                    if (GuidInText(row.Result) is Guid requestRef && requests.TryGetValue(requestRef, out var controlRequest))
                    {
                        if (controlRequest.TagId is int requestTag) return access.Model.AreasOfTag(requestTag).FirstOrDefault();
                        if (controlRequest.SequenceId is int requestSequence && sequences.TryGetValue(requestSequence, out var requestSeq)) return requestSeq.AreaId;
                        if (controlRequest.RecipeDownloadId is int requestDownload && downloads.TryGetValue(requestDownload, out var requestDownloadRow)) return requestDownloadRow.AreaId;
                    }
                    return int.TryParse(row.TargetId, out var controlTag) ? access.Model.AreasOfTag(controlTag).FirstOrDefault() : null;
                default:
                    return null;
            }
        }

        string CategoryOf(OperationLog row) => row.TargetType switch
        {
            "ControlLockout" => "lockout",
            "Device" => "mode",
            "ControlRequest" => "request",
            "ControlSequenceRun" => "sequence",
            "Control" when row.Action.Contains("控制申请") || row.Action.Contains("控制复核") || row.Action.Contains("待双人复核") => "request",
            "Control" => "control",
            _ => "other"
        };

        var allowedAreas = access.AreasWith(Permission.View);
        var visible = new List<OperationLog>();
        foreach (var row in rows)
        {
            var rowArea = AreaOf(row);
            if (areaId is int filterArea && rowArea != filterArea) continue;
            if (allowedAreas is not null && (rowArea is null || !allowedAreas.Contains(rowArea.Value))) continue;
            visible.Add(row);
        }
        var total = visible.Count;
        var items = visible.Skip((currentPage - 1) * size).Take(size).Select(row =>
        {
            var rowArea = AreaOf(row);
            return new ControlAuditItem(row.Id, row.Ts, row.UserName, row.Action, CategoryOf(row), row.Result,
                rowArea, rowArea is int id && areaNames.TryGetValue(id, out var name) ? name : null,
                row.TargetType, row.TargetId, row.OldValue, row.NewValue, row.Details);
        }).ToList();
        PageGovernance.Apply(http, size, items, hasMore: (currentPage * size) < total);
        return Results.Ok(new ControlAuditPage(total, currentPage, size, items));
    }

    public static async Task<IResult> ExternalWritesAsync(int? take, HttpContext http,
        IDbContextFactory<RuntimeDbContext> runtimeFactory, IConfigSnapshot config, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        var limit = Math.Clamp(take ?? 20, 1, 50);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var rows = await runtime.OperationLogs.AsNoTracking()
            .Where(x => x.TargetType == "Control" && x.Result.StartsWith("成功"))
            .OrderByDescending(x => x.Ts)
            .Take(400)
            .ToListAsync(ct);
        var items = new List<object>();
        foreach (var row in rows)
        {
            if (!ControlRules.TryReadExternalWrite(row.Details, out var origin, out var source)) continue;
            var tagId = row.TagId ?? (int.TryParse(row.TargetId, out var parsed) ? parsed : 0);
            if (tagId <= 0 || !access.CanTag(Permission.View, tagId)) continue;
            var tagName = config.TryGetTag(tagId, out var tag) ? tag.Name : $"#{tagId}";
            items.Add(new
            {
                row.Id, row.Ts, tagId, tagName, row.UserName, row.Action, row.Result,
                row.OldValue, row.NewValue, origin, source
            });
            if (items.Count >= limit) break;
        }
        PageGovernance.Apply(http, limit, items, hasMore: rows.Count > items.Count);
        return Results.Ok(items);
    }

    public static async Task<IResult> MomentaryLeasesAsync(int? take, HttpContext http, MomentaryControlService momentary,
        IConfigSnapshot config, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        var size = PageLimits.Resolve(access, take);
        var rows = await momentary.ListPersistedAsync(ct);
        var items = new List<object>();
        foreach (var row in rows)
        {
            if (items.Count > size) break;
            if (!access.CanTag(Permission.View, row.TagId)) continue;
            var tagName = config.TryGetTag(row.TagId, out var tag) ? tag.Name : $"#{row.TagId}";
            items.Add(new
            {
                id = row.Id,
                tagId = row.TagId,
                tagName,
                deviceId = row.DeviceId,
                releaseValue = row.ReleaseValue,
                source = row.Source,
                userName = row.UserName,
                kind = row.Kind.ToString(),
                state = row.State.ToString(),
                createdTs = row.CreatedTs,
                expiresTs = row.ExpiresTs,
                releaseRetrying = row.ReleaseRetrying,
                persistenceOk = row.PersistenceState == MomentaryLeasePersistenceState.Persisted,
                persistenceState = row.PersistenceState.ToString(),
                persistenceError = row.PersistenceError
            });
        }
        PageGovernance.Apply(http, size, items, hasMore: items.Count > size);
        if (items.Count > size) items.RemoveRange(size, items.Count - size);
        return Results.Ok(items);
    }
}
