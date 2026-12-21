using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data;
using Scada.Engine.Reports;

namespace Scada.Server.Reports;

// 大报表作业队列：串行执行，持久化状态与进度；取消通过 CancellationToken 贯穿查询与文件写入，失败/取消可重试。
public sealed class ReportJobService(
    IDbContextFactory<ConfigDbContext> factory,
    IDbContextFactory<RuntimeDbContext> runtimeFactory,
    ReportArchiveService archive,
    ILogger<ReportJobService> logger) : BackgroundService
{
    private readonly Channel<long> _queue = Channel.CreateUnbounded<long>();
    private readonly ConcurrentDictionary<long, JobExecution> _running = new();
    private sealed class JobExecution : IDisposable
    {
        public CancellationTokenSource Cts { get; init; } = new();
        public TaskCompletionSource<bool> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Dispose() => Cts.Dispose();
    }

    public async Task<ReportJob> EnqueueAsync(ReportTemplate template, long? at, string trigger, int? userId, string userName,
        CancellationToken ct, long? revisionOfRunId = null, string? revisionReason = null)
    {
        var targetAt = at ?? ReportPeriods.Previous(template.Period, template.ShiftStarts, ScadaTime.NowMs(), archive.Zone).From;
        var (key, from, to) = ReportPeriods.Range(template.Period, template.ShiftStarts, targetAt, archive.Zone);
        var now = ScadaTime.NowMs();
        var job = new ReportJob
        {
            TemplateId = template.Id, TemplateName = template.Name, AreaId = template.AreaId,
            PeriodKey = key, FromTs = from, ToTs = to, AtTs = at, Trigger = trigger,
            RequestedById = userId, RequestedBy = userName, RequestedTs = now,
            Status = ReportJobStatus.Queued, Progress = 0, Stage = "queued",
            RevisionOfRunId = revisionOfRunId, RevisionReason = revisionReason?.Trim() ?? ""
        };
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        runtime.ReportJobs.Add(job);
        await runtime.SaveChangesAsync(ct);
        await _queue.Writer.WriteAsync(job.Id, ct);
        return job;
    }

    public async Task<(ReportJob? Job, string? Error)> CancelAsync(long id, CancellationToken ct)
    {
        await using (var runtime = await runtimeFactory.CreateDbContextAsync(ct))
        {
            var job = await runtime.ReportJobs.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (job is null) return (null, null);
            if (job.Status is ReportJobStatus.Succeeded or ReportJobStatus.Failed)
                return (job, "作业已结束，不能取消");
            if (job.Status == ReportJobStatus.Queued)
            {
                var now = ScadaTime.NowMs();
                job.Status = ReportJobStatus.Cancelled;
                job.Stage = "cancelled";
                job.Error = "已取消";
                job.CancelledTs = now;
                job.CompletedTs = now;
                await runtime.SaveChangesAsync(ct);
                return (job, null);
            }
            var waitUntil = Environment.TickCount64 + 2000;
            while (job.Status == ReportJobStatus.Running && !_running.ContainsKey(id) && Environment.TickCount64 < waitUntil)
            {
                await Task.Delay(20, ct);
                await using var poll = await runtimeFactory.CreateDbContextAsync(ct);
                job = await poll.ReportJobs.SingleOrDefaultAsync(x => x.Id == id, ct) ?? job;
                if (job.Status is ReportJobStatus.Succeeded or ReportJobStatus.Failed or ReportJobStatus.Cancelled)
                    return (job, job.Status == ReportJobStatus.Cancelled ? null : "作业已结束，不能取消");
            }
            if (_running.TryGetValue(id, out var running))
            {
                try { running.Cts.Cancel(); } catch (ObjectDisposedException) { }
                await Task.WhenAny(running.Done.Task, Task.Delay(TimeSpan.FromSeconds(5), ct));
            }
        }
        await using var check = await runtimeFactory.CreateDbContextAsync(ct);
        return (await check.ReportJobs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct), null);
    }

    public async Task<(ReportJob? Job, string? Error)> RetryAsync(long id, CancellationToken ct)
    {
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var job = await runtime.ReportJobs.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (job is null) return (null, null);
        if (job.Status is not (ReportJobStatus.Failed or ReportJobStatus.Cancelled))
            return (job, "仅失败或已取消的作业可以重试");
        job.Status = ReportJobStatus.Queued;
        job.Stage = "queued";
        job.Progress = 0;
        job.Error = "";
        job.RunId = null;
        job.StartedTs = null;
        job.CompletedTs = null;
        job.CancelledTs = null;
        await runtime.SaveChangesAsync(ct);
        await _queue.Writer.WriteAsync(job.Id, ct);
        return (job, null);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await RecoverAsync(stoppingToken);
        try
        {
            await foreach (var id in _queue.Reader.ReadAllAsync(stoppingToken))
            {
                try { await RunJobAsync(id, stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception ex) { logger.LogError(ex, "报表作业 #{Id} 执行异常", id); }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    private async Task RecoverAsync(CancellationToken ct)
    {
        try
        {
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var now = ScadaTime.NowMs();
            var running = await runtime.ReportJobs.Where(x => x.Status == ReportJobStatus.Running).ToListAsync(ct);
            foreach (var job in running)
            {
                job.Status = ReportJobStatus.Failed;
                job.Stage = "failed";
                job.Error = "服务重启，作业中断，可重试";
                job.CompletedTs = now;
            }
            if (running.Count > 0) await runtime.SaveChangesAsync(ct);
            var queued = await runtime.ReportJobs.AsNoTracking()
                .Where(x => x.Status == ReportJobStatus.Queued).OrderBy(x => x.Id).Select(x => x.Id).ToListAsync(ct);
            foreach (var id in queued) await _queue.Writer.WriteAsync(id, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "报表作业恢复失败");
        }
    }

    private async Task RunJobAsync(long id, CancellationToken stoppingToken)
    {
        ReportJob? job;
        await using (var runtime = await runtimeFactory.CreateDbContextAsync(stoppingToken))
        {
            job = await runtime.ReportJobs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, stoppingToken);
            if (job is null || job.Status != ReportJobStatus.Queued) return;
            var now = ScadaTime.NowMs();
            var claimed = await runtime.ReportJobs.Where(x => x.Id == id && x.Status == ReportJobStatus.Queued)
                .ExecuteUpdateAsync(x => x.SetProperty(j => j.Status, ReportJobStatus.Running)
                    .SetProperty(j => j.Stage, "building").SetProperty(j => j.Progress, 0)
                    .SetProperty(j => j.Attempts, j => j.Attempts + 1)
                    .SetProperty(j => j.StartedTs, now).SetProperty(j => j.Error, ""), stoppingToken);
            if (claimed == 0) return;
            job.Status = ReportJobStatus.Running;
            job.Stage = "building";
            job.Progress = 0;
            job.Attempts++;
            job.StartedTs = now;
            job.Error = "";
        }
        using var execution = new JobExecution();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        execution.Cts.Token.Register(() => { try { linked.Cancel(); } catch (ObjectDisposedException) { } });
        _running[id] = execution;
        var progress = 0;
        var stage = "building";
        var progressLock = new object();
        using var progressCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var progressTask = Task.Run(async () =>
        {
            while (!progressCts.IsCancellationRequested)
            {
                try { await Task.Delay(50, progressCts.Token); }
                catch (OperationCanceledException) { break; }
                int p; string s;
                lock (progressLock) { p = progress; s = stage; }
                await UpdateProgressAsync(id, p, s, CancellationToken.None);
            }
        });
        try
        {
            await using var db = await factory.CreateDbContextAsync(linked.Token);
            ReportRun run;
            if (job.RevisionOfRunId is long revisionOfId)
            {
                await using var runtime = await runtimeFactory.CreateDbContextAsync(linked.Token);
                var baseRun = await runtime.ReportRuns.AsNoTracking().SingleOrDefaultAsync(x => x.Id == revisionOfId, linked.Token)
                    ?? throw new InvalidOperationException("被修订的原归档不存在");
                var (revision, _) = await archive.GenerateRevisionAsync(baseRun, job.RevisionReason, job.RequestedById, job.RequestedBy,
                    linked.Token, (p, s) => { lock (progressLock) { progress = p; stage = s; } });
                run = revision;
            }
            else
            {
                var template = await db.ReportTemplates.AsNoTracking().SingleOrDefaultAsync(x => x.Id == job.TemplateId, linked.Token)
                    ?? throw new InvalidOperationException("报表模板不存在");
                run = await archive.GenerateAsync(template, job.AtTs ?? job.FromTs, job.Trigger, job.RequestedById, job.RequestedBy,
                    linked.Token, (p, s) => { lock (progressLock) { progress = p; stage = s; } });
            }
            progressCts.Cancel();
            try { await progressTask; } catch (OperationCanceledException) { }
            await FinishAsync(id, ReportJobStatus.Succeeded, 100, "completed", "", run.Id, null);
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            progressCts.Cancel();
            try { await progressTask; } catch (OperationCanceledException) { }
            await FinishAsync(id, ReportJobStatus.Cancelled, 0, "cancelled", "已取消", null, null);
        }
        catch (Exception ex)
        {
            progressCts.Cancel();
            try { await progressTask; } catch (OperationCanceledException) { }
            var message = ex.Message.Length > 500 ? ex.Message[..500] : ex.Message;
            await FinishAsync(id, ReportJobStatus.Failed, 0, "failed", message, null, null);
            logger.LogWarning(ex, "报表作业 #{Id} 失败", id);
        }
        finally
        {
            _running.TryRemove(id, out _);
            execution.Done.TrySetResult(true);
        }
    }

    private async Task UpdateProgressAsync(long id, int progress, string stage, CancellationToken ct)
    {
        try
        {
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            await runtime.ReportJobs.Where(x => x.Id == id && x.Status == ReportJobStatus.Running)
                .ExecuteUpdateAsync(x => x.SetProperty(j => j.Progress, Math.Clamp(progress, 0, 100)).SetProperty(j => j.Stage, stage), ct);
        }
        catch (Exception) { /* 进度写入失败不打断作业 */ }
    }

    private async Task FinishAsync(long id, ReportJobStatus status, int progress, string stage, string error, long? runId, long? cancelledTs)
    {
        try
        {
            await using var runtime = await runtimeFactory.CreateDbContextAsync(CancellationToken.None);
            var job = await runtime.ReportJobs.SingleOrDefaultAsync(x => x.Id == id);
            if (job is null) return;
            var now = ScadaTime.NowMs();
            job.Status = status;
            job.Progress = progress;
            job.Stage = stage;
            job.Error = error;
            job.RunId = runId ?? job.RunId;
            job.CompletedTs = now;
            if (status == ReportJobStatus.Cancelled) job.CancelledTs = cancelledTs ?? now;
            await runtime.SaveChangesAsync();
        }
        catch (Exception ex) { logger.LogWarning(ex, "更新报表作业 #{Id} 最终状态失败", id); }
    }
}
