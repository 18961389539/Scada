using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Endpoints;
using Scada.Server.Infrastructure.Authorization;
using Scada.Server.Infrastructure.Paging;
using Scada.Server.Traceability.Dtos;
using Scada.Server.Traceability.Mappers;

namespace Scada.Server.Traceability.Queries;

public static class TraceabilityRecordQueries
{
    public static async Task<IResult> ListRecordsAsync(
        string? sn, string? cycleNo, int? jobId, long? from, long? to, int? page, int? pageSize, int? limit, string? cursor,
        TraceabilityOutcome? outcome, bool? includeSimulated, bool? duplicateOnly, bool? repeatedOnly,
        HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        CancellationToken ct)
    {
        if (sn?.Length > 200 || from > to) return ApiProblem.BadRequest("序列号或时间范围无效。");
        if (cycleNo?.Length > 100) return ApiProblem.BadRequest("循环号无效。");
        if (outcome.HasValue && !Enum.IsDefined(outcome.Value)) return ApiProblem.BadRequest("检验结果无效。");
        long? cursorTs = null; long? cursorId = null;
        if (!string.IsNullOrEmpty(cursor))
        {
            if (!EndpointHelpers.TryDecodeLongCursor(cursor, out var decodedTs, out var decodedId)) return EndpointHelpers.InvalidCursor();
            cursorTs = decodedTs; cursorId = decodedId;
        }
        var access = await http.GetAccessAsync();
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var areas = AreaVisibility.AllowedAreas(access, Permission.View)?.ToArray();
        var query = areas is null
            ? runtime.TraceabilityRecords.AsNoTracking()
            : runtime.TraceabilityRecords.AsNoTracking().Where(record => areas.Contains(record.AreaId));
        if (!string.IsNullOrWhiteSpace(sn)) query = query.Where(record => record.Sn == sn.Trim());
        if (!string.IsNullOrWhiteSpace(cycleNo)) query = query.Where(record => record.CycleNo == cycleNo.Trim());
        if (jobId is int id) query = query.Where(record => record.JobId == id);
        if (from is long start) query = query.Where(record => record.Ts >= start);
        if (to is long end) query = query.Where(record => record.Ts <= end);
        if (outcome is { } inspectionOutcome) query = query.Where(record => record.Outcome == inspectionOutcome);
        if (includeSimulated != true) query = query.Where(record => !record.Simulated);
        if (duplicateOnly == true || repeatedOnly == true)
        {
            var repeated = query.GroupBy(record => new { record.Sn, record.JobId }).Where(group => group.Count() > 1)
                .Select(group => new { group.Key.Sn, group.Key.JobId });
            query = query.Where(record => repeated.Any(key => key.Sn == record.Sn && key.JobId == record.JobId));
        }
        var currentPage = Math.Clamp(page ?? 1, 1, 100000);
        var size = PageLimits.Resolve(access, pageSize ?? limit);
        var total = await query.CountAsync(ct);
        var pageQuery = query;
        if (cursorId is long afterId && cursorTs is long afterTs)
            pageQuery = pageQuery.Where(record => record.Ts < afterTs || (record.Ts == afterTs && record.Id < afterId));
        var rows = cursorId.HasValue
            ? await pageQuery.OrderByDescending(record => record.Ts).ThenByDescending(record => record.Id).Take(size + 1).ToListAsync(ct)
            : await pageQuery.OrderByDescending(record => record.Ts).ThenByDescending(record => record.Id)
                .Skip((currentPage - 1) * size).Take(size + 1).ToListAsync(ct);
        var hasMore = rows.Count > size;
        var records = rows.Take(size).ToList();
        var nextCursor = hasMore && records.Count > 0
            ? EndpointHelpers.EncodeCursor(records[^1].Ts, records[^1].Id.ToString(CultureInfo.InvariantCulture))
            : null;
        EndpointHelpers.MarkCursorPage(http, hasMore, nextCursor);
        PageGovernance.Apply(http, size, records, hasMore, nextCursor, setLegacyHeaders: false);
        var pageSns = records.Select(record => record.Sn).Distinct().ToList();
        var pageJobs = records.Select(record => record.JobId).Distinct().ToList();
        var counts = await runtime.TraceabilityRecords.AsNoTracking()
            .Where(record => (areas == null || areas.Contains(record.AreaId)) && pageSns.Contains(record.Sn) && pageJobs.Contains(record.JobId))
            .GroupBy(record => new { record.Sn, record.JobId })
            .Select(group => new { group.Key.Sn, group.Key.JobId, Count = group.Count() })
            .ToListAsync(ct);
        var countMap = counts.ToDictionary(item => (item.Sn, item.JobId), item => item.Count);
        return TypedResults.Ok(new TraceabilityRecordPageResponse(total, currentPage, size,
            records.Select(record => TraceabilityMapper.RecordView(record, countMap.GetValueOrDefault((record.Sn, record.JobId), 1))).ToList(),
            nextCursor, hasMore));
    }

    public static async Task<IResult> ListAttemptsAsync(
        string? sn, string? cycleNo, int? jobId, int? deviceId, long? from, long? to, TraceabilityFailureKind? kind,
        Guid? attemptId, bool? pendingOnly, int? page, int? pageSize, int? limit, string? cursor,
        HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        CancellationToken ct)
    {
        if (sn?.Length > 200 || from > to) return ApiProblem.BadRequest("序列号或时间范围无效。");
        if (cycleNo?.Length > 100) return ApiProblem.BadRequest("循环号无效。");
        if (kind.HasValue && !Enum.IsDefined(kind.Value)) return ApiProblem.BadRequest("采集异常原因无效。");
        long? cursorTs = null; Guid? cursorId = null;
        if (!string.IsNullOrEmpty(cursor))
        {
            if (!EndpointHelpers.TryDecodeGuidCursor(cursor, out var decodedTs, out var decodedId)) return EndpointHelpers.InvalidCursor();
            cursorTs = decodedTs; cursorId = decodedId;
        }
        var access = await http.GetAccessAsync();
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var areas = AreaVisibility.AllowedAreas(access, Permission.View)?.ToArray();
        var query = areas is null
            ? runtime.TraceabilityAttempts.AsNoTracking()
            : runtime.TraceabilityAttempts.AsNoTracking().Where(attempt => areas.Contains(attempt.AreaId));
        if (attemptId is Guid attemptGuid) query = query.Where(attempt => attempt.Id == attemptGuid);
        if (!string.IsNullOrWhiteSpace(sn)) query = query.Where(attempt => attempt.Sn == sn.Trim());
        if (!string.IsNullOrWhiteSpace(cycleNo)) query = query.Where(attempt => attempt.CycleNo == cycleNo.Trim());
        if (jobId is int id) query = query.Where(attempt => attempt.JobId == id);
        if (deviceId is int device) query = query.Where(attempt => attempt.DeviceId == device);
        if (from is long start) query = query.Where(attempt => attempt.StartedTs >= start);
        if (to is long end) query = query.Where(attempt => attempt.StartedTs <= end);
        if (kind == TraceabilityFailureKind.AwaitingPlc)
            query = query.Where(attempt => attempt.Reply == 0 && attempt.ClosedTs == null);
        else if (kind is { } failureKind)
            query = query.Where(attempt => attempt.FailureKind == failureKind);
        query = pendingOnly == true
            ? query.Where(attempt => attempt.Reply == 0 && attempt.ClosedTs == null)
            : query.Where(attempt => attempt.Reply != 2 || attempt.Error != null ||
                attempt.Kind != TraceabilityAttemptKind.Capture || attempt.RetryOfRecordId != null ||
                attempt.RetryOfAttemptId != null || attempt.RetryCount > 0);
        var currentPage = Math.Clamp(page ?? 1, 1, 100000);
        var size = PageLimits.Resolve(access, pageSize ?? limit);
        var total = await query.CountAsync(ct);
        List<TraceabilityAttempt> attempts;
        if (cursorId is Guid afterId && cursorTs is long afterTs)
        {
            // 同一 StartedTs 内按 Guid 升序：SQLite 以大写文本存 Guid，与 Guid.CompareTo 顺序一致，
            // 但先取同时间戳小组再内存排序，避免把 Guid 比较翻译成不可移植的 SQL。
            var sameTs = (await query.Where(attempt => attempt.StartedTs == afterTs)
                    .OrderBy(attempt => attempt.Id).Take(size + 1).ToListAsync(ct))
                .Where(attempt => attempt.Id.CompareTo(afterId) > 0).OrderBy(attempt => attempt.Id).ToList();
            var remaining = Math.Max(0, size + 1 - sameTs.Count);
            var older = remaining > 0
                ? await query.Where(attempt => attempt.StartedTs < afterTs)
                    .OrderByDescending(attempt => attempt.StartedTs).ThenBy(attempt => attempt.Id)
                    .Take(remaining).ToListAsync(ct)
                : [];
            attempts = sameTs.Take(size + 1).Concat(older).Take(size + 1).ToList();
        }
        else
        {
            attempts = await query.OrderByDescending(attempt => attempt.StartedTs).ThenBy(attempt => attempt.Id)
                .Skip((currentPage - 1) * size).Take(size + 1).ToListAsync(ct);
        }
        var hasMore = attempts.Count > size;
        var pageAttempts = attempts.Take(size).ToList();
        var nextCursor = hasMore && pageAttempts.Count > 0
            ? EndpointHelpers.EncodeCursor(pageAttempts[^1].StartedTs, pageAttempts[^1].Id.ToString())
            : null;
        EndpointHelpers.MarkCursorPage(http, hasMore, nextCursor);
        PageGovernance.Apply(http, size, pageAttempts, hasMore, nextCursor, setLegacyHeaders: false);
        return TypedResults.Ok(new TraceabilityAttemptPageResponse(total, currentPage, size,
            pageAttempts.Select(TraceabilityMapper.AttemptView).ToList(), nextCursor, hasMore));
    }

    public static async Task<IResult> ListManualRecordsAsync(
        string? sn, string? cycleNo, int? jobId, long? from, long? to, string? status, int? page, int? pageSize, int? limit, string? cursor,
        HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        CancellationToken ct)
    {
        if (sn?.Length > 200 || from > to) return ApiProblem.BadRequest("序列号或时间范围无效。");
        if (cycleNo?.Length > 100) return ApiProblem.BadRequest("循环号无效。");
        var normalizedStatus = status?.Trim();
        if (!string.IsNullOrEmpty(normalizedStatus) && normalizedStatus is not ("Pending" or "Approved" or "Rejected"))
            return ApiProblem.BadRequest("补录审批状态无效。");
        long? cursorTs = null; long? cursorId = null;
        if (!string.IsNullOrEmpty(cursor))
        {
            if (!EndpointHelpers.TryDecodeLongCursor(cursor, out var decodedTs, out var decodedId)) return EndpointHelpers.InvalidCursor();
            cursorTs = decodedTs; cursorId = decodedId;
        }
        var access = await http.GetAccessAsync();
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var areas = AreaVisibility.AllowedAreas(access, Permission.View)?.ToArray();
        var query = areas is null
            ? runtime.TraceabilityManualRecords.AsNoTracking()
            : runtime.TraceabilityManualRecords.AsNoTracking().Where(row => areas.Contains(row.AreaId));
        if (!string.IsNullOrWhiteSpace(sn)) query = query.Where(row => row.Sn == sn.Trim());
        if (!string.IsNullOrWhiteSpace(cycleNo)) query = query.Where(row => row.CycleNo == cycleNo.Trim());
        if (jobId is int id) query = query.Where(row => row.JobId == id);
        if (from is long start) query = query.Where(row => row.Ts >= start);
        if (to is long end) query = query.Where(row => row.Ts <= end);
        if (!string.IsNullOrEmpty(normalizedStatus)) query = query.Where(row => row.Status == normalizedStatus);
        var currentPage = Math.Clamp(page ?? 1, 1, 100000);
        var size = PageLimits.Resolve(access, pageSize ?? limit);
        var total = await query.CountAsync(ct);
        var pageQuery = query;
        if (cursorId is long afterId && cursorTs is long afterTs)
            pageQuery = pageQuery.Where(row => row.Ts < afterTs || (row.Ts == afterTs && row.Id < afterId));
        var rows = cursorId.HasValue
            ? await pageQuery.OrderByDescending(row => row.Ts).ThenByDescending(row => row.Id).Take(size + 1).ToListAsync(ct)
            : await pageQuery.OrderByDescending(row => row.Ts).ThenByDescending(row => row.Id)
                .Skip((currentPage - 1) * size).Take(size + 1).ToListAsync(ct);
        var hasMore = rows.Count > size;
        var pageRows = rows.Take(size).ToList();
        var nextCursor = hasMore && pageRows.Count > 0
            ? EndpointHelpers.EncodeCursor(pageRows[^1].Ts, pageRows[^1].Id.ToString(CultureInfo.InvariantCulture))
            : null;
        EndpointHelpers.MarkCursorPage(http, hasMore, nextCursor);
        PageGovernance.Apply(http, size, pageRows, hasMore, nextCursor, setLegacyHeaders: false);
        return TypedResults.Ok(new TraceabilityManualRecordPageResponse(total, currentPage, size,
            pageRows.Select(TraceabilityMapper.ManualView).ToList(), nextCursor, hasMore));
    }
}
