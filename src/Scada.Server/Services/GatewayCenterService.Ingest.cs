using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Data;
using Scada.Engine.History;
using HistoryValue = Scada.Core.Models.HistoryValue;

using static Scada.Server.Services.GatewayRules;

namespace Scada.Server.Services;

// 网关持久收件箱：认领、写历史、推进序号、失败分类与后台轮询。
// 会话面只负责把数据包落进收件箱，这里单独消费，避免一个文件同时处理协议与批处理重试。
public sealed partial class GatewayCenterService
{
    private sealed record PlannedCursor(int TagId, long Ts, double Value, TagQuality Quality, string? Text);
    private sealed record PreparedIngest(GatewayInboxBatch Batch, string Claim, List<HistoryValue> History, List<PlannedCursor> Cursors, GatewayTelemetry Packet);

    public async Task<bool> ProcessOneAsync(CancellationToken ct)
    {
        await _mutations.WaitAsync(ct);
        GatewayInboxBatch? selected = null;
        PreparedIngest? prepared = null;
        var holding = true;
        try
        {
            prepared = await ClaimIngestAsync(ct);
            if (prepared is null) return false;
            selected = prepared.Batch;
            _mutations.Release();
            holding = false;
            await _history.WriteGatewayHistoryAsync(prepared.History, ct);
            await _mutations.WaitAsync(ct);
            holding = true;
            return await FinishIngestAsync(prepared, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (!holding)
            {
                await _mutations.WaitAsync(CancellationToken.None);
                holding = true;
            }
            if (selected is not null && await RecordFailureAsync(selected, ex, ct)) return true;
            throw;
        }
        finally { if (holding) _mutations.Release(); }
    }

    private async Task<PreparedIngest?> ClaimIngestAsync(CancellationToken ct)
    {
        await using var runtime = await OpenRuntimeAsync(ct);
        // 空收件箱是常态：先只读确认有没有待处理批次，再决定要不要拿写锁。
        // 原实现每 200 毫秒无条件 BEGIN IMMEDIATE，等于长期和所有业务写入抢运行库的同一把写锁。
        if (!await runtime.GatewayInbox.AsNoTracking().AnyAsync(x => x.NextAttemptTs <= Now && x.DeadLetteredTs == null, ct))
            return null;
        await using var runtimeTx = await runtime.Database.BeginTransactionAsync(ct);
        // 收件箱在运行库，流进度在配置库，不能跨库 join。先按原来的时间、序号取出可尝试批次，再按 GatewayId+StreamId 对上进度。
        var ready = await runtime.GatewayInbox.AsNoTracking()
            .Where(x => x.NextAttemptTs <= Now && x.DeadLetteredTs == null)
            .OrderBy(x => x.ReceivedTs).ThenBy(x => x.Sequence)
            .Select(x => new { x.GatewayId, x.StreamId, x.Sequence })
            .ToListAsync(ct);
        if (ready.Count == 0) return null;
        await using var db = await OpenAsync(ct);
        var streams = await runtime.GatewayStreams.AsNoTracking().ToListAsync(ct);
        var progress = streams.ToDictionary(x => (x.GatewayId, x.StreamId));
        var chosen = ready.FirstOrDefault(inbox => progress.TryGetValue((inbox.GatewayId, inbox.StreamId), out var matched) && inbox.Sequence == matched.ProcessedThrough + 1);
        if (chosen is null) return null;
        var batch = await runtime.GatewayInbox.FindAsync([chosen.GatewayId, chosen.StreamId, chosen.Sequence], ct);
        if (batch is null) return null;
        var stream = await runtime.GatewayStreams.FindAsync([batch.GatewayId, batch.StreamId], ct) ?? throw new InvalidDataException("网关收件箱数据流缺失");
        if (batch.Sequence != stream.ProcessedThrough + 1) throw new InvalidDataException("网关收件箱处理序号不连续");
        if (TokenHash(batch.PayloadJson) != batch.PayloadHash) throw new InvalidDataException("网关收件箱数据校验失败");
        var packet = JsonSerializer.Deserialize<GatewayTelemetry>(batch.PayloadJson, GatewayProtocol.Json)!;
        var revision = await db.GatewayConfigurations.AsNoTracking().SingleAsync(x => x.GatewayId == batch.GatewayId && x.Revision == batch.Revision, ct);
        var metadata = JsonSerializer.Deserialize<GatewayConfiguration>(revision.SnapshotJson, GatewayProtocol.Json)!;
        var tags = metadata.Tags.ToDictionary(x => x.Id);
        var stored = await runtime.GatewayArchiveCursors.Where(x => x.GatewayId == batch.GatewayId && x.StreamId == batch.StreamId).ToDictionaryAsync(x => x.TagId, ct);
        var working = stored.ToDictionary(x => x.Key, x => new ArchiveState(x.Value.Ts, x.Value.Value, x.Value.Quality, x.Value.Text));
        var history = new List<HistoryValue>();
        var planned = new Dictionary<int, PlannedCursor>();
        var official = _config.TryGetDevice(packet.DeviceId, out var live) && live.Enabled && _paths.Resolve(live).GatewayId == batch.GatewayId;
        if (official)
        {
        foreach (var value in packet.Values)
        {
            var tag = tags[value.TagId];
            working.TryGetValue(value.TagId, out var cursor);
            // 未来时标不进历史。更早的补数仍要留下，实时缓存继续用新鲜度窗口丢掉它。
            if (tag.ArchiveMode == ArchiveMode.None || value.Ts > Now + 1000 || cursor is not null && value.Ts == cursor.Ts
                || cursor is not null && value.Ts > cursor.Ts && !ArchivePolicy.ShouldStore(tag, value, cursor, value.Ts)) continue;
            history.Add(new(value.TagId, value.Ts, value.Value, value.Quality, value.Text));
            if (cursor is null || value.Ts >= cursor.Ts)
            {
                working[value.TagId] = new ArchiveState(value.Ts, value.Value, value.Quality, value.Text);
                planned[value.TagId] = new PlannedCursor(value.TagId, value.Ts, value.Value, value.Quality, value.Text);
            }
        }
        }
        var claim = "claim:" + Guid.NewGuid().ToString("N");
        batch.ProcessingError = claim;
        batch.NextAttemptTs = Now + 120_000;
        await runtime.SaveChangesAsync(ct); await runtimeTx.CommitAsync(ct);
        return new PreparedIngest(batch, claim, history, planned.Values.ToList(), packet);
    }

    private async Task<bool> FinishIngestAsync(PreparedIngest prepared, CancellationToken ct)
    {
        var batchKey = prepared.Batch;
        var packet = prepared.Packet;
        await using var runtime = await OpenRuntimeAsync(ct); await using var runtimeTx = await runtime.Database.BeginTransactionAsync(ct);
        var batch = await runtime.GatewayInbox.FindAsync([batchKey.GatewayId, batchKey.StreamId, batchKey.Sequence], ct);
        if (batch is null || batch.ProcessingError != prepared.Claim) return false;
        await using var db = await OpenAsync(ct); await using var tx = await db.Database.BeginTransactionAsync(ct);
        var stream = await runtime.GatewayStreams.FindAsync([batch.GatewayId, batch.StreamId], ct) ?? throw new InvalidDataException("网关收件箱数据流缺失");
        foreach (var cursor in prepared.Cursors)
        {
            var row = await runtime.GatewayArchiveCursors.FindAsync([batch.GatewayId, batch.StreamId, cursor.TagId], ct);
            if (row is null)
                runtime.GatewayArchiveCursors.Add(new GatewayArchiveCursor { GatewayId = batch.GatewayId, StreamId = batch.StreamId, TagId = cursor.TagId, Ts = cursor.Ts, Value = cursor.Value, Quality = cursor.Quality, Text = cursor.Text });
            else if (cursor.Ts >= row.Ts) { row.Ts = cursor.Ts; row.Value = cursor.Value; row.Quality = cursor.Quality; row.Text = cursor.Text; }
        }
        var gateway = await db.Gateways.SingleAsync(x => x.Id == batch.GatewayId, ct);
        var current = await BuildConfigurationAsync(db, batch.GatewayId, ct, recordRevision: false);
        GatewayDeviceHealth? health = null;
        if (gateway.Enabled && gateway.LeaseUntilTs > Now && gateway.SessionId == batch.SessionId && gateway.AppliedRevision == current.Revision && packet.ConfigurationRevision == current.Revision)
        {
            var device = current.Devices.FirstOrDefault(x => x.Device.Id == packet.DeviceId)?.Device;
            if (device?.Enabled == true && _config.TryGetDevice(device.Id, out var observed) && _paths.Resolve(observed).GatewayId == gateway.Id && observed.Enabled)
            {
                var fresh = packet.Values.Where(x => Fresh(x.Ts, Now, SampleFreshness(device))).ToArray();
                if (fresh.Length > 0) health = await ObserveAsync(runtime, device, gateway, current.Revision, fresh.Max(x => x.Ts),
                    fresh.Any(x => x.Quality != TagQuality.CommFailure), fresh.Max(x => x.Ts), fresh.FirstOrDefault(x => x.Error is not null)?.Error, ct);
            }
        }
        stream.ProcessedThrough = batch.Sequence;
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        await runtime.SaveChangesAsync(ct);
        runtime.GatewayInbox.Remove(batch);
        await runtime.SaveChangesAsync(ct); await runtimeTx.CommitAsync(ct); Remember(gateway);
        if (health is not null) RememberHealth([health]);
        if (gateway.Enabled && gateway.LeaseUntilTs > Now && gateway.SessionId == batch.SessionId && gateway.AppliedRevision == current.Revision && packet.ConfigurationRevision == current.Revision)
        {
            var device = current.Devices.FirstOrDefault(x => x.Device.Id == packet.DeviceId)?.Device;
            if (device?.Enabled == true && _config.TryGetDevice(device.Id, out var observed) && _paths.Resolve(observed).GatewayId == batch.GatewayId && observed.Enabled)
            {
                var cutoff = Math.Max(3000L, Math.Max(device.PollIntervalMs * 3L, device.PollIntervalMs + (long)device.TimeoutMs));
                foreach (var point in packet.Values)
                {
                    var old = _cache.Get(point.TagId);
                    if (!Fresh(point.Ts, Now, cutoff) || old is not null && point.Ts <= old.Ts) continue;
                    var stamped = _config.TryGetTag(point.TagId, out var live) ? point with { DefinitionRevision = live.CalculationRevision } : point;
                    _cache.Set(stamped); if (old is null || old.Value != stamped.Value || old.Text != stamped.Text || old.Quality != stamped.Quality) _bus.Publish(stamped);
                }
            }
        }
        return true;
    }

    // 失败分类：数据库忙/IO/超时只退避重试；解析、配置缺失、数据无效等永久错误累计到上限后转死信。
    // 死信保留原始载荷并推进处理序号，避免单个坏包永久阻塞该网关的后续数据。
    private async Task<bool> RecordFailureAsync(GatewayInboxBatch selected, Exception failure, CancellationToken ct)
    {
        try
        {
            await using var runtime = await OpenRuntimeAsync(ct);
            await using var runtimeTx = await runtime.Database.BeginTransactionAsync(ct);
            var batch = await runtime.GatewayInbox.FindAsync([selected.GatewayId, selected.StreamId, selected.Sequence], ct);
            if (batch is null) return false;
            var attempts = batch.Attempts + 1;
            var transient = IsTransient(failure);
            var max = Math.Max(_settings.MaxInboxAttempts, 1);
            batch.Attempts = attempts;
            if (!transient && attempts >= max)
            {
                batch.DeadLetteredTs = Now;
                batch.NextAttemptTs = 0;
                batch.ProcessingError = Truncate($"已转死信（尝试 {attempts}/{max}）：{failure.Message}", 500);
                await using var retry = await OpenAsync(ct);
                await using var tx = await retry.Database.BeginTransactionAsync(ct);
                var stream = await runtime.GatewayStreams.FindAsync([batch.GatewayId, batch.StreamId], ct);
                if (stream is not null && stream.ProcessedThrough < batch.Sequence) stream.ProcessedThrough = batch.Sequence;
                runtime.OperationLogs.Add(new OperationLog
                {
                    UserName = "system", Ts = Now, Action = $"网关 #{batch.GatewayId} 收件箱序号 {batch.Sequence} 转死信",
                    Result = "失败", TargetType = "GatewayInbox", TargetId = $"{batch.StreamId:N}/{batch.Sequence}",
                    Details = Truncate(failure.Message, 1000)
                });
                await retry.SaveChangesAsync(ct); await tx.CommitAsync(ct);
                await runtime.SaveChangesAsync(ct);
                await runtime.SaveChangesAsync(ct); await runtimeTx.CommitAsync(ct);
                _logger.LogError(failure, "网关 {Gateway} 数据流 {Stream} 序号 {Sequence} 处理失败 {Attempts}/{Max} 次，已转死信并跳过；原始载荷保留待管理员处理",
                    batch.GatewayId, batch.StreamId, batch.Sequence, attempts, max);
                return true;
            }
            batch.NextAttemptTs = Now + RetryDelayMs(_settings, attempts);
            batch.ProcessingError = Truncate($"{(transient ? "临时" : "永久")}错误（尝试 {attempts}/{max}）：{failure.Message}", 500);
            await runtime.SaveChangesAsync(ct); await runtimeTx.CommitAsync(ct);
            _logger.LogWarning(failure, "网关 {Gateway} 数据流 {Stream} 序号 {Sequence} 处理失败，保留待重试（{Attempts}/{Max}）",
                batch.GatewayId, batch.StreamId, batch.Sequence, attempts, max);
            return false;
        }
        catch (Exception recordError)
        {
            if (recordError is OperationCanceledException && ct.IsCancellationRequested) throw;
            _logger.LogError(recordError, "无法记录网关收件箱失败进度，原始数据仍保留");
            return false;
        }
    }

    private async Task ProcessInboxAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { if (!await ProcessOneAsync(stoppingToken)) await Task.Delay(200, stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { _logger.LogError(ex, "网关持久收件箱处理失败，数据保留待重试"); try { await Task.Delay(100, stoppingToken); } catch (OperationCanceledException) { break; } }
        }
    }
}
