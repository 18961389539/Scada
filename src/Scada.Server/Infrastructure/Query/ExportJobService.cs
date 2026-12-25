using System.Threading.Channels;
using Microsoft.Extensions.Options;
using Scada.Core.Options;
using Scada.Core.Security;
using Scada.Server.Auth;
using Scada.Server.Endpoints;
using Scada.Server.Infrastructure.Paging;
using Scada.Server.Services;

namespace Scada.Server.Infrastructure.Query;

public sealed record ExportJobStatus(
    string JobId,
    string Kind,
    string FileName,
    string ContentType,
    string State,
    int ProcessedRows,
    int? TotalRows,
    string? Error,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt,
    long? Bytes);

public sealed class ExportJobContext
{
    public int ProcessedRows { get; private set; }
    public int? TotalRows { get; private set; }

    public void Report(int processedRows, int? totalRows = null)
    {
        ProcessedRows = processedRows;
        if (totalRows is not null) TotalRows = totalRows;
    }
}

internal sealed record ExportJob(
    string Id,
    string Kind,
    string FileName,
    string ContentType,
    int OwnerUserId,
    string OwnerUserName,
    AccessContext Access,
    Func<ExportJobContext, CancellationToken, Task<byte[]>> BuildAsync,
    DateTimeOffset CreatedAt)
{
    public string State { get; set; } = "Queued";
    public int ProcessedRows { get; set; }
    public int? TotalRows { get; set; }
    public string? Error { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public long? Bytes { get; set; }

    public ExportJobStatus ToStatus() => new(Id, Kind, FileName, ContentType, State,
        ProcessedRows, TotalRows, Error, CreatedAt, CompletedAt, Bytes);
}

/// <summary>
/// 后台导出任务：大导出入队后在独立后台循环执行，使用导出专用并发预算与分批读取，
/// 不占用 HTTP 请求线程，也不与实时/控制/普通查询争抢并发槽位。
/// </summary>
public sealed class ExportJobService : BackgroundService
{
    private readonly Channel<ExportJob> _queue = Channel.CreateBounded<ExportJob>(
        new BoundedChannelOptions(64) { FullMode = BoundedChannelFullMode.DropWrite });
    private readonly Dictionary<string, ExportJob> _jobs = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private readonly string _root;
    private readonly QueryGovernanceOptions _options;
    private readonly QueryConcurrencyBudget _budget;
    private readonly QueryGovernanceMonitor _monitor;
    private readonly ILogger<ExportJobService> _logger;

    public ExportJobService(
        IOptions<ScadaSettings> settings,
        IOptions<QueryGovernanceOptions> options,
        QueryConcurrencyBudget budget,
        QueryGovernanceMonitor monitor,
        ILogger<ExportJobService> logger)
    {
        _options = options.Value;
        _budget = budget;
        _monitor = monitor;
        _logger = logger;
        _root = Path.Combine(
            string.IsNullOrWhiteSpace(settings.Value.DiagnosticsRoot)
                ? Path.Combine(AppContext.BaseDirectory, "diagnostics")
                : Path.GetFullPath(settings.Value.DiagnosticsRoot),
            "exports");
        Directory.CreateDirectory(_root);
    }

    public int MaxExportRows => Math.Clamp(_options.MaxExportRows, 1000, 500_000);

    public int ChunkSize => Math.Clamp(_options.ExportChunkSize, 100, 5000);

    /// <summary>
    /// 统一出口：小导出保持原有同步文件响应；显式 background=true 或预估超过同步阈值时转后台任务（202）。
    /// </summary>
    public async Task<IResult> DispatchAsync(
        HttpContext http,
        string kind,
        string fileName,
        string contentType,
        int? estimatedRows,
        Func<ExportJobContext, CancellationToken, Task<byte[]>> buildAsync,
        bool? background = null,
        CancellationToken ct = default)
    {
        if (estimatedRows is int count && count > MaxExportRows)
            return ApiProblem.BadRequest($"导出数据量 {count} 条超过上限 {MaxExportRows} 条，请缩小筛选范围后重试");

        var access = await http.GetAccessAsync();
        if (background == true || (estimatedRows is int rows && rows > Math.Clamp(_options.SyncExportMaxRows, 100, MaxExportRows)))
        {
            var job = new ExportJob(
                Guid.NewGuid().ToString("N"),
                kind,
                fileName,
                contentType,
                http.User.GetUserId() ?? 0,
                http.User.GetUserName(),
                access,
                buildAsync,
                DateTimeOffset.UtcNow);
            lock (_gate) _jobs[job.Id] = job;
            if (!_queue.Writer.TryWrite(job))
            {
                lock (_gate) _jobs.Remove(job.Id);
                return ApiProblem.ServiceUnavailable("后台导出队列已满，请稍后重试");
            }

            _monitor.ExportQueued();
            CleanupExpired();
            var statusUrl = $"/api/exports/{job.Id}";
            http.Response.Headers["X-Scada-Export-Mode"] = "background";
            return Results.Accepted(statusUrl, new { jobId = job.Id, statusUrl, state = job.State });
        }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var context = new ExportJobContext();
        var bytes = await buildAsync(context, ct);
        sw.Stop();
        http.Response.Headers["X-Scada-Export-Mode"] = "inline";
        http.Response.Headers["X-Scada-Query-Time-Ms"] = PageLimits.FormatMs(sw.Elapsed.TotalMilliseconds);
        http.Response.Headers["X-Scada-Export-Rows"] = context.ProcessedRows.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Results.File(bytes, contentType, fileName);
    }

    public ExportJobStatus? GetStatus(string jobId)
    {
        lock (_gate) return _jobs.TryGetValue(jobId, out var job) ? job.ToStatus() : null;
    }

    internal bool TryGetResult(string jobId, HttpContext http, AccessContext access, out ExportJob? job)
    {
        job = null;
        ExportJob? found;
        lock (_gate) _jobs.TryGetValue(jobId, out found);
        if (found is null) return false;
        if (found.OwnerUserId == 0 || found.OwnerUserId != http.User.GetUserId())
            return access.HasGlobal(Permission.System);
        job = found;
        return true;
    }

    internal async Task<byte[]?> ReadResultAsync(ExportJob job, CancellationToken ct)
    {
        var path = Path.Combine(_root, job.Id);
        return File.Exists(path) ? await File.ReadAllBytesAsync(path, ct) : null;
    }

    public bool Remove(string jobId, HttpContext http, AccessContext access)
    {
        if (!TryGetResult(jobId, http, access, out var job) || job is null) return false;
        lock (_gate) _jobs.Remove(jobId);
        var path = Path.Combine(_root, jobId);
        if (File.Exists(path)) File.Delete(path);
        return true;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            ExportJob job;
            try { job = await _queue.Reader.ReadAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }

            try { await RunJobAsync(job, stoppingToken); }
            catch (Exception ex)
            {
                _logger.LogError(ex, "后台导出任务失败 {JobId} ({Kind})", job.Id, job.Kind);
                job.State = "Failed";
                job.Error = ex.Message;
                job.CompletedAt = DateTimeOffset.UtcNow;
                _monitor.ExportFailed();
            }
        }
    }

    private async Task RunJobAsync(ExportJob job, CancellationToken stoppingToken)
    {
        job.State = "Running";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(Math.Clamp(_options.ExportTimeoutMinutes, 1, 120)));

        // 导出预算槽位由普通同步导出或另一个后台任务占用时短暂等待，不抢占普通 MES/实时查询。
        QueryBudgetLease? lease = null;
        for (var attempt = 0; attempt < 60 && lease is null; attempt++)
        {
            try { lease = _budget.Acquire(QueryBudgetLane.Export); }
            catch (QueryBudgetExceededException) when (!timeout.IsCancellationRequested)
            {
                await Task.Delay(500, timeout.Token);
            }
        }
        if (lease is null)
        {
            job.State = "Failed";
            job.Error = "导出并发预算持续已满，任务已取消";
            job.CompletedAt = DateTimeOffset.UtcNow;
            _monitor.ExportFailed();
            return;
        }

        using (lease)
        {
            var context = new ExportJobContext();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var bytes = await job.BuildAsync(context, timeout.Token);
            await File.WriteAllBytesAsync(Path.Combine(_root, job.Id), bytes, CancellationToken.None);
            job.ProcessedRows = context.ProcessedRows;
            job.TotalRows = context.TotalRows;
            job.Bytes = bytes.LongLength;
            job.State = "Completed";
            job.CompletedAt = DateTimeOffset.UtcNow;
            sw.Stop();
            _monitor.ExportCompleted();
            _logger.LogInformation("后台导出任务完成 {JobId} ({Kind})：{Rows} 行，{Bytes} 字节，{ElapsedMs} ms",
                job.Id, job.Kind, job.ProcessedRows, job.Bytes, PageLimits.FormatMs(sw.Elapsed.TotalMilliseconds));
        }
        CleanupExpired();
    }

    private void CleanupExpired()
    {
        var cutoff = DateTimeOffset.UtcNow.AddMinutes(-Math.Clamp(_options.ExportRetentionMinutes, 1, 24 * 60));
        string[] ids;
        lock (_gate)
        {
            ids = _jobs.Where(pair => pair.Value.CreatedAt < cutoff).Select(pair => pair.Key).ToArray();
            foreach (var id in ids) _jobs.Remove(id);
        }
        foreach (var id in ids)
        {
            try { File.Delete(Path.Combine(_root, id)); }
            catch (IOException) { }
        }
    }
}
