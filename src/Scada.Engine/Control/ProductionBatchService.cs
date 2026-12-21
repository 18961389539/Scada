using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Scada.Core.Entities;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Data;

namespace Scada.Engine.Control;

// 批次编排层：开始批次 → 配方下发 →（可选）启动顺控。写值只走既有 RecipeService / ControlWorkflowService（均经 ControlCommandService）。
// 接管或重启后不自动续跑，把在途批次记为需人工确认。
public sealed class ProductionBatchService(
    IDbContextFactory<ConfigDbContext> factory,
    IDbContextFactory<RuntimeDbContext> runtimeFactory,
    RecipeService recipes,
    ControlWorkflowService workflow,
    ILogger<ProductionBatchService> logger,
    INodeRole? role = null) : BackgroundService
{
    public const string RestartInterruptMessage = "服务重启，批次结果未知，不会自动续跑；请核对现场后重新开批";
    public const string TakeoverUnknownMessage = "主备接管，批次结果未知，不会自动续跑；请核对现场后重新开批";

    private readonly INodeRole _role = role ?? new StandaloneNodeRole();
    private long _reconciledGeneration = long.MinValue;
    private readonly ConcurrentDictionary<int, CancellationTokenSource> _running = new();
    private readonly ConcurrentDictionary<int, Task> _tasks = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        do
        {
            await CatchUpAsync(stoppingToken).ConfigureAwait(false);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    // 只在收口成功后推进代际。启动或接管瞬间遇到数据库锁时下一拍重试，避免在途批次永远占住过程单元。
    public async Task<bool> CatchUpAsync(CancellationToken stoppingToken)
    {
        if (!_role.IsActive || _reconciledGeneration == _role.Generation) return false;
        if (!await ReconcileOrphanBatchesAsync(_role.Generation > 0, stoppingToken).ConfigureAwait(false)) return false;
        _reconciledGeneration = _role.Generation;
        return true;
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        foreach (var cts in _running.Values) Cancel(cts);
        try
        {
            var pending = _tasks.Values.ToArray();
            if (pending.Length > 0)
                await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
        }
        catch (Exception ex) { logger.LogWarning(ex, "等待批次编排结束超时"); }
        await base.StopAsync(cancellationToken);
    }

    public async Task<bool> ReconcileOrphanBatchesAsync(bool takeover, CancellationToken stoppingToken)
    {
        try
        {
            await using var runtime = await runtimeFactory.CreateDbContextAsync(stoppingToken);
            var message = takeover ? TakeoverUnknownMessage : RestartInterruptMessage;
            var now = ScadaTime.NowMs();
            foreach (var batch in await runtime.ProductionBatches
                .Where(x => x.Status == ProductionBatchStatus.Starting || x.Status == ProductionBatchStatus.Running)
                .ToListAsync(stoppingToken))
            {
                if (_running.ContainsKey(batch.Id)) continue;
                batch.Status = ProductionBatchStatus.NeedsConfirmation;
                batch.EndedTs = now;
                batch.Message = message;
                runtime.OperationLogs.Add(Audit(batch.StartedByUserId, "system", $"批次中断 {batch.BatchNumber}", message, batch.Id));
            }
            await runtime.SaveChangesAsync(stoppingToken);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "恢复生产批次状态失败");
            return false;
        }
    }

    public async Task<ProductionBatch> StartAsync(string batchNumber, int recipeId, int versionNo, int? sequenceId, int unitId, ControlActor actor, CancellationToken ct, string? confirmedObservation = null)
    {
        var number = batchNumber.Trim();
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var (template, recipe, version) = await RecipeService.LoadAsync(db, recipeId, versionNo, ct, requirePublished: true);
        ControlSequence? sequence = null;
        if (sequenceId is int sid)
        {
            sequence = await db.ControlSequences.AsNoTracking().SingleOrDefaultAsync(x => x.Id == sid, ct)
                ?? throw new ControlWorkflowException("顺控不存在", 404);
        }

        if (await runtime.ProductionBatches.AnyAsync(x => x.BatchNumber == number, ct))
            throw new ControlWorkflowException("批号已存在", 400);

        var (unit, unitError) = await ProcessUnitRules.RequireAsync(db, unitId, template.AreaId, template.UnitId, sequence?.UnitId, ct);
        if (unitError is not null)
            throw new ControlWorkflowException(unitError, 400);
        var snapshot = await BuildSnapshotAsync(db, unit, template, recipe, version, sequence, ct);
        ProductionBatch batch;
        await using (var transaction = await runtime.Database.BeginTransactionAsync(ct))
        {
            if (await runtime.ProductionBatches.AnyAsync(x => x.UnitId == unit.Id && (x.Status == ProductionBatchStatus.Starting || x.Status == ProductionBatchStatus.Running), ct))
                throw new ControlWorkflowException("该过程单元已有进行中的批次", 409);

            batch = new ProductionBatch
            {
                BatchNumber = number,
                AreaId = template.AreaId,
                UnitId = unit.Id,
                UnitName = unit.Name,
                UnitRevision = unit.Revision,
                UnitSnapshotJson = snapshot.UnitJson,
                ProductName = recipe.Name,
                RecipeId = recipe.Id,
                RecipeName = recipe.Name,
                RecipeVersion = version.Version,
                RecipeTemplateId = template.Id,
                RecipeTemplateRevision = version.TemplateRevision,
                RecipeSnapshotJson = snapshot.RecipeJson,
                SequenceId = sequence?.Id,
                SequenceName = sequence?.Name,
                SequenceRevision = sequence?.Revision,
                SequenceSnapshotJson = snapshot.SequenceJson,
                KeyPointMappingJson = snapshot.MappingJson,
                KeyPointMappingVersion = snapshot.MappingVersion,
                Status = ProductionBatchStatus.Starting,
                StartedTs = ScadaTime.NowMs(),
                StartedByUserId = actor.UserId,
                StartedBy = actor.UserName
            };
            runtime.ProductionBatches.Add(batch);
            try
            {
                await runtime.SaveChangesAsync(ct);
                runtime.OperationLogs.Add(Audit(actor.UserId, actor.UserName, $"开始批次 {number}",
                    sequence is null ? $"下发配方 {recipe.Name} v{version.Version}" : $"下发配方 {recipe.Name} v{version.Version} 后执行顺控 {sequence.Name}", batch.Id));
                await runtime.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            }
            catch (DbUpdateException ex) when (IsBatchNumberConflict(ex))
            {
                throw new ControlWorkflowException("批号已存在", 400);
            }
            catch (DbUpdateException ex) when (IsUnitOccupancyConflict(ex))
            {
                throw new ControlWorkflowException("该过程单元已有进行中的批次", 409);
            }
        }

        try
        {
            var download = await recipes.RequestAsync(recipe.Id, version.Version, actor, ct, confirmedObservation);
            batch.RecipeDownloadId = download.Id;
            if (download.Status is RecipeDownloadStatus.Rejected or RecipeDownloadStatus.Failed)
            {
                batch.Status = ProductionBatchStatus.Failed;
                batch.EndedTs = ScadaTime.NowMs();
                batch.Message = Trim("配方下发失败，整批失败，未启动顺控。" + (download.Message ?? ""));
                runtime.OperationLogs.Add(Audit(actor.UserId, actor.UserName, $"批次失败 {number}", batch.Message, batch.Id));
                await runtime.SaveChangesAsync(ct);
                return batch;
            }
            if (download.Status == RecipeDownloadStatus.Completed)
            {
                batch.RecipeEffective = true;
                batch.RecipeEffectiveTs = ScadaTime.NowMs();
            }
            await runtime.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            batch.Status = ProductionBatchStatus.Failed;
            batch.EndedTs = ScadaTime.NowMs();
            batch.Message = Trim("配方下发失败，整批失败，未启动顺控。" + ex.Message);
            runtime.OperationLogs.Add(Audit(actor.UserId, actor.UserName, $"批次失败 {number}", batch.Message, batch.Id));
            await runtime.SaveChangesAsync(ct);
            if (ex is ControlWorkflowException) throw;
            throw new ControlWorkflowException(batch.Message, 400);
        }

        var cts = new CancellationTokenSource();
        _running[batch.Id] = cts;
        _tasks[batch.Id] = Task.Run(() => OrchestrateAsync(batch.Id, actor, cts.Token));
        await using var fresh = await runtimeFactory.CreateDbContextAsync(ct);
        return await fresh.ProductionBatches.AsNoTracking().SingleAsync(x => x.Id == batch.Id, ct);
    }

    public async Task<bool> AbortAsync(int batchId, ControlActor actor, CancellationToken ct)
    {
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var batch = await runtime.ProductionBatches.SingleOrDefaultAsync(x => x.Id == batchId, ct);
        if (batch is null) return false;
        if (batch.Status is not (ProductionBatchStatus.Starting or ProductionBatchStatus.Running)) return false;

        if (batch.RecipeDownloadId is int downloadId)
        {
            var download = await runtime.RecipeDownloads.AsNoTracking().SingleOrDefaultAsync(x => x.Id == downloadId, ct);
            if (download?.Status == RecipeDownloadStatus.Pending && download.ApprovalId is Guid approval)
            {
                try { await workflow.DecideAsync(approval, false, actor, "中止批次", ct); }
                catch (ControlWorkflowException) { /* 复核可能已结束 */ }
            }
            else
                await recipes.AbortAsync(downloadId, actor, ct);
        }
        if (batch.SequenceRequestId is Guid seqReq)
        {
            try { await workflow.DecideAsync(seqReq, false, actor, "中止批次", ct); }
            catch (ControlWorkflowException) { }
        }
        if (batch.ControlSequenceRunId is int runId)
            await workflow.AbortAsync(runId, actor, ct);

        if (_running.TryGetValue(batchId, out var cts)) Cancel(cts);

        batch.Status = ProductionBatchStatus.Aborted;
        batch.EndedTs = ScadaTime.NowMs();
        batch.Message = "已中止批次（同时中止在途的配方下发与顺控）";
        runtime.OperationLogs.Add(Audit(actor.UserId, actor.UserName, $"中止批次 {batch.BatchNumber}", batch.Message, batch.Id));
        await runtime.SaveChangesAsync(ct);
        return true;
    }

    public Task WaitAsync(int batchId) => _tasks.TryGetValue(batchId, out var task) ? task : Task.CompletedTask;

    private async Task OrchestrateAsync(int batchId, ControlActor actor, CancellationToken ct)
    {
        try
        {
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var batch = await runtime.ProductionBatches.SingleAsync(x => x.Id == batchId, ct);
            if (batch.RecipeDownloadId is int downloadId)
                await WaitDownloadAsync(downloadId, ct);

            await runtime.Entry(batch).ReloadAsync(ct);
            if (batch.Status is ProductionBatchStatus.Aborted or ProductionBatchStatus.NeedsConfirmation) return;

            var download = batch.RecipeDownloadId is int did
                ? await runtime.RecipeDownloads.AsNoTracking().SingleOrDefaultAsync(x => x.Id == did, ct)
                : null;
            if (download is null || IsUnknown(download.Message) || IsUnknown(batch.Message))
            {
                await FinishAsync(runtime, batch, ProductionBatchStatus.NeedsConfirmation, download?.Message ?? TakeoverUnknownMessage, actor, "system");
                return;
            }
            if (download.Status != RecipeDownloadStatus.Completed)
            {
                var failed = download.Status == RecipeDownloadStatus.Aborted ? ProductionBatchStatus.Aborted : ProductionBatchStatus.Failed;
                await FinishAsync(runtime, batch, failed, "配方下发失败，整批失败，未启动顺控。" + (download.Message ?? RecipeService.Label(download.Status)), actor, actor.UserName);
                return;
            }
            if (!batch.RecipeEffective)
            {
                batch.RecipeEffective = true;
                batch.RecipeEffectiveTs = ScadaTime.NowMs();
                await runtime.SaveChangesAsync(ct);
            }

            if (batch.SequenceId is not int sequenceId)
            {
                await FinishAsync(runtime, batch, ProductionBatchStatus.Completed, "配方下发完成", actor, actor.UserName);
                return;
            }

            if (ct.IsCancellationRequested) return;
            await using var db = await factory.CreateDbContextAsync(ct);
            var sequence = await db.ControlSequences.AsNoTracking().SingleOrDefaultAsync(x => x.Id == sequenceId, ct);
            if (sequence is null)
            {
                await FinishAsync(runtime, batch, ProductionBatchStatus.Failed, "配方已下发，但顺控已不存在，未能启动", actor, actor.UserName);
                return;
            }

            batch.Status = ProductionBatchStatus.Running;
            batch.Message = $"配方已下发，正在执行顺控 {sequence.Name}";
            try
            {
                if (sequence.DualApproval)
                {
                    var pending = await workflow.RequestSequenceAsync(sequence, actor, ct);
                    batch.SequenceRequestId = pending.Id;
                    batch.Message = $"配方已下发，顺控 {sequence.Name} 等待复核";
                    runtime.OperationLogs.Add(Audit(actor.UserId, actor.UserName, $"批次 {batch.BatchNumber} 申请启动顺控", batch.Message, batch.Id));
                    await runtime.SaveChangesAsync(ct);
                    await WaitSequenceRequestAsync(batch.Id, pending.Id, ct);
                    await runtime.Entry(batch).ReloadAsync(ct);
                    if (batch.Status is ProductionBatchStatus.Aborted or ProductionBatchStatus.NeedsConfirmation) return;
                    if (batch.ControlSequenceRunId is not int approvedRun)
                    {
                        await FinishAsync(runtime, batch, ProductionBatchStatus.Failed, "顺控复核未通过或已过期，批次失败（配方已下发）", actor, actor.UserName);
                        return;
                    }
                    if (batch.SequenceStartedTs is null)
                    {
                        batch.SequenceStartedTs = ScadaTime.NowMs();
                        await runtime.SaveChangesAsync(ct);
                    }
                    await workflow.WaitAsync(approvedRun);
                }
                else
                {
                    var run = await workflow.StartAsync(sequence, actor, null, ct);
                    batch.ControlSequenceRunId = run.Id;
                    batch.SequenceStartedTs = ScadaTime.NowMs();
                    await runtime.SaveChangesAsync(ct);
                    await workflow.WaitAsync(run.Id);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                await FinishAsync(runtime, batch, ProductionBatchStatus.Failed, "配方已下发，但顺控启动失败：" + ex.Message, actor, actor.UserName);
                return;
            }

            await runtime.Entry(batch).ReloadAsync(ct);
            if (batch.Status is ProductionBatchStatus.Aborted or ProductionBatchStatus.NeedsConfirmation) return;
            if (batch.ControlSequenceRunId is not int runId)
            {
                await FinishAsync(runtime, batch, ProductionBatchStatus.Failed, "配方已下发，但未能取得顺控运行记录", actor, actor.UserName);
                return;
            }
            var runRow = await runtime.ControlSequenceRuns.AsNoTracking().SingleAsync(x => x.Id == runId, ct);
            if (IsUnknown(runRow.Message))
            {
                await FinishAsync(runtime, batch, ProductionBatchStatus.NeedsConfirmation, runRow.Message ?? TakeoverUnknownMessage, actor, "system");
                return;
            }
            var status = runRow.Status switch
            {
                ControlRunStatus.Completed => ProductionBatchStatus.Completed,
                ControlRunStatus.Aborted => ProductionBatchStatus.Aborted,
                _ => ProductionBatchStatus.Failed
            };
            var message = runRow.Status == ControlRunStatus.Completed
                ? "配方下发与顺控均已完成"
                : "顺控未完成：" + (runRow.Message ?? runRow.Status.ToString());
            await FinishAsync(runtime, batch, status, message, actor, actor.UserName);
        }
        catch (OperationCanceledException) { /* 中止或停止 */ }
        catch (Exception ex)
        {
            logger.LogError(ex, "编排生产批次 {BatchId} 失败", batchId);
            try
            {
                await using var runtime = await runtimeFactory.CreateDbContextAsync(CancellationToken.None);
                var batch = await runtime.ProductionBatches.SingleOrDefaultAsync(x => x.Id == batchId);
                if (batch is not null && batch.Status is ProductionBatchStatus.Starting or ProductionBatchStatus.Running)
                    await FinishAsync(runtime, batch, ProductionBatchStatus.Failed, Trim("批次编排失败：" + ex.Message), actor, "system");
            }
            catch (Exception saveEx) { logger.LogError(saveEx, "记录批次失败状态时出错"); }
        }
        finally
        {
            Release(batchId);
        }
    }

    // 编排任务自己收尾。WaitAsync 拿到的是任务引用，字典摘除之后仍会等到这一拍结束。
    private void Release(int batchId)
    {
        if (_running.TryRemove(batchId, out var cts))
        {
            try { cts.Dispose(); }
            catch (ObjectDisposedException) { }
        }
        _tasks.TryRemove(batchId, out _);
    }

    private static void Cancel(CancellationTokenSource cts)
    {
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private async Task WaitDownloadAsync(int downloadId, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var download = await runtime.RecipeDownloads.AsNoTracking().SingleOrDefaultAsync(x => x.Id == downloadId, ct);
            if (download is null) return;
            if (download.Status == RecipeDownloadStatus.Pending)
            {
                await Task.Delay(200, ct);
                continue;
            }
            if (download.Status == RecipeDownloadStatus.Running)
            {
                await recipes.WaitAsync(downloadId);
                return;
            }
            return;
        }
    }

    private async Task WaitSequenceRequestAsync(int batchId, Guid requestId, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var request = await runtime.ControlRequests.AsNoTracking().SingleOrDefaultAsync(x => x.Id == requestId, ct);
            var batch = await runtime.ProductionBatches.SingleOrDefaultAsync(x => x.Id == batchId, ct);
            if (batch is null || batch.Status is ProductionBatchStatus.Aborted or ProductionBatchStatus.NeedsConfirmation) return;
            if (request is null) return;
            if (request.Status == ControlRequestStatus.Pending || request.Status == ControlRequestStatus.Executing)
            {
                await Task.Delay(200, ct);
                continue;
            }
            if (request.RunId is int runId && batch.ControlSequenceRunId is null)
            {
                batch.ControlSequenceRunId = runId;
                batch.SequenceStartedTs ??= ScadaTime.NowMs();
                await runtime.SaveChangesAsync(ct);
            }
            return;
        }
    }

    private static async Task<(string UnitJson, string RecipeJson, string? SequenceJson, string MappingJson, string MappingVersion)> BuildSnapshotAsync(
        ConfigDbContext db, ProcessUnit unit, RecipeTemplate template, Recipe recipe, RecipeVersion version, ControlSequence? sequence, CancellationToken ct)
    {
        var parameters = RecipeService.Parameters(version, template);
        var values = RecipeService.Values(version);
        IReadOnlyList<ControlSequenceStep> steps = sequence is null ? [] : ControlWorkflowService.Steps(sequence);
        var tagIds = parameters.Select(p => p.TagId)
            .Concat(parameters.Where(p => p.StagingTagId is int).Select(p => p.StagingTagId!.Value))
            .Concat(version.StagingApplyTagId is int applyTagId ? [applyTagId] : [])
            .Concat(steps.Where(s => s.TagId is int).Select(s => s.TagId!.Value))
            .Distinct()
            .ToList();
        var tags = await db.Tags.AsNoTracking().Where(x => tagIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var deviceIds = tags.Values.Where(x => x.DeviceId is int).Select(x => x.DeviceId!.Value).Distinct().ToList();
        var devices = await db.Devices.AsNoTracking().Where(x => deviceIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);

        ProductionBatchPointMapping Map(string source, string key, string name, int tagId, int? stagingTagId = null)
        {
            tags.TryGetValue(tagId, out var tag);
            tags.TryGetValue(stagingTagId ?? 0, out var stagingTag);
            Device? device = null;
            if (tag?.DeviceId is int deviceId) devices.TryGetValue(deviceId, out device);
            return new ProductionBatchPointMapping(
                source, key, name, tagId, tag?.Name, tag?.DeviceId, device?.Name, device?.Protocol.ToString(),
                tag?.Address, tag?.NodeId, tag?.DataType.ToString(), tag?.Scale, tag?.Offset, tag?.Unit,
                stagingTagId, stagingTag?.Name ?? (stagingTagId is int ? $"#{stagingTagId}" : null));
        }

        var mappings = new List<ProductionBatchPointMapping>();
        foreach (var p in parameters)
            mappings.Add(Map("recipe", p.Key, p.Name, p.TagId, p.StagingTagId));
        if (version.StagingApplyTagId is int applyId)
            mappings.Add(Map("recipe-staging-apply", "stagingApply", "stagingApply", applyId));
        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            if (step.TagId is not int stepTagId) continue;
            mappings.Add(Map("sequence", step.Id ?? $"step-{i + 1}", string.IsNullOrWhiteSpace(step.Name) ? $"#{i + 1}" : step.Name, stepTagId));
        }

        var mappingJson = JsonSerializer.Serialize(mappings, RecipeService.Json);
        var mappingVersion = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(mappingJson))).ToLowerInvariant();
        var unitJson = JsonSerializer.Serialize(new ProductionBatchUnitSnapshot(
            unit.Id, unit.AreaId, unit.Name, unit.Description, ProcessUnitRules.ParseModules(unit.EquipmentModulesJson),
            unit.Revision, unit.UpdatedTs, unit.UpdatedBy), RecipeService.Json);
        var recipeJson = JsonSerializer.Serialize(new ProductionBatchRecipeSnapshot(
            recipe.Id, recipe.Name, template.Id, template.Name, version.TemplateRevision, version.Version, version.Id,
            version.Note, version.Source, version.StagingApplyTagId, version.PublishedBy, version.PublishedTs,
            parameters, values), RecipeService.Json);
        var sequenceJson = sequence is null ? null : JsonSerializer.Serialize(new ProductionBatchSequenceSnapshot(
            sequence.Id, sequence.Name, sequence.AreaId, sequence.UnitId, sequence.Description, sequence.DualApproval,
            sequence.Revision, steps), RecipeService.Json);
        return (unitJson, recipeJson, sequenceJson, mappingJson, mappingVersion);
    }

    private static async Task FinishAsync(RuntimeDbContext runtime, ProductionBatch batch, ProductionBatchStatus status, string message, ControlActor actor, string userName)
    {
        if (batch.Status is ProductionBatchStatus.Aborted or ProductionBatchStatus.NeedsConfirmation && status != batch.Status)
            return;
        // 有顺控但未取得运行记录时，不能把“仅配方生效”误记为正常完成。
        if (status == ProductionBatchStatus.Completed && batch.SequenceId is not null && batch.ControlSequenceRunId is null)
        {
            status = ProductionBatchStatus.Failed;
            message = "配方已生效但顺控未开工，不能计为正常完成：" + message;
        }
        batch.Status = status;
        batch.EndedTs = ScadaTime.NowMs();
        batch.Message = Trim(message);
        var action = status switch
        {
            ProductionBatchStatus.Completed => $"批次完成 {batch.BatchNumber}",
            ProductionBatchStatus.Aborted => $"批次中止 {batch.BatchNumber}",
            ProductionBatchStatus.NeedsConfirmation => $"批次待确认 {batch.BatchNumber}",
            _ => $"批次失败 {batch.BatchNumber}"
        };
        runtime.OperationLogs.Add(Audit(actor.UserId, userName, action, batch.Message, batch.Id));
        await runtime.SaveChangesAsync();
    }

    public static bool IsUnknown(string? message) =>
        !string.IsNullOrWhiteSpace(message) && (message.Contains("结果未知", StringComparison.Ordinal) || message.Contains("不会自动续", StringComparison.Ordinal) || message.Contains("服务重启", StringComparison.Ordinal));

    public static string Label(ProductionBatchStatus s) => s switch
    {
        ProductionBatchStatus.Starting => "启动中",
        ProductionBatchStatus.Running => "运行中",
        ProductionBatchStatus.Completed => "完成",
        ProductionBatchStatus.Failed => "失败",
        ProductionBatchStatus.Aborted => "已中止",
        ProductionBatchStatus.NeedsConfirmation => "需确认",
        _ => s.ToString()
    };

    private static string Trim(string text) => text.Length > 1000 ? text[..1000] : text;

    private static bool IsBatchNumberConflict(DbUpdateException exception)
    {
        var text = exception.InnerException?.Message ?? exception.Message;
        return text.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase)
            && text.Contains("BatchNumber", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsUnitOccupancyConflict(DbUpdateException exception)
    {
        var text = exception.InnerException?.Message ?? exception.Message;
        return text.Contains("IX_ProductionBatches_UnitId_InFlight", StringComparison.OrdinalIgnoreCase)
            || (text.Contains("UNIQUE constraint failed", StringComparison.OrdinalIgnoreCase)
                && text.Contains("UnitId", StringComparison.OrdinalIgnoreCase));
    }

    private static OperationLog Audit(int? userId, string userName, string action, string result, int batchId) => new()
    {
        UserId = userId,
        UserName = userName,
        Ts = ScadaTime.NowMs(),
        Action = action.Length > 200 ? action[..200] : action,
        Result = Trim(result),
        TargetType = "ProductionBatch",
        TargetId = batchId.ToString(CultureInfo.InvariantCulture)
    };
}
