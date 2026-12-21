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
    private sealed record IngestClaim(int GatewayId, Guid StreamId, long Sequence, string Token);
    private sealed record PlannedCursor(int TagId, long Ts, double Value, TagQuality Quality, string? Text);
    private sealed record PreparedIngest(IngestClaim Claim, List<HistoryValue> History, List<PlannedCursor> Cursors, GatewayTelemetry Packet);
    private const long ClaimLeaseMs = 120_000;

    public async Task<bool> ProcessOneAsync(CancellationToken ct)
    {
        await _mutations.WaitAsync(ct);
        IngestClaim? claim = null;
        var holding = true;
        try
        {
            // 认领先落库并带上唯一标记，解析与配置查询都放到认领之后：任何一步失败都能找到批次累计次数或转死信。
            claim = await ClaimIngestAsync(ct);
            if (claim is null) return false;
            _mutations.Release();
            holding = false;
            var prepared = await PrepareIngestAsync(claim, ct);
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
            if (claim is not null && await RecordFailureAsync(claim, ex, ct)) return true;
            throw;
        }
        finally { if (holding) _mutations.Release(); }
    }

    private async Task<IngestClaim?> ClaimIngestAsync(CancellationToken ct)
    {
        await using var runtime = await OpenRuntimeAsync(ct);
        var now = Now;
        // 候选与流进度都在运行库内筛选，不再把全部就绪行和全部数据流读进内存，也不在这里打开配置库。
        var candidate = await (
            from inbox in runtime.GatewayInbox.AsNoTracking()
            join progress in runtime.GatewayStreams.AsNoTracking() on new { inbox.GatewayId, inbox.StreamId } equals new { progress.GatewayId, progress.StreamId }
            where inbox.NextAttemptTs <= now && inbox.DeadLetteredTs == null && inbox.Sequence == progress.ProcessedThrough + 1
            orderby inbox.ReceivedTs, inbox.Sequence
            select new { inbox.GatewayId, inbox.StreamId, inbox.Sequence }).FirstOrDefaultAsync(ct);
        if (candidate is null) return null;
        await using var tx = await runtime.Database.BeginTransactionAsync(ct);
        var batch = await runtime.GatewayInbox.FindAsync([candidate.GatewayId, candidate.StreamId, candidate.Sequence], ct);
        if (batch is null || batch.DeadLetteredTs != null || batch.NextAttemptTs > now) return null;
        var stream = await runtime.GatewayStreams.FindAsync([batch.GatewayId, batch.StreamId], ct);
        if (stream is null || batch.Sequence != stream.ProcessedThrough + 1) return null;
        // 认领标记占用 ProcessingError，租约 120 秒：进程崩溃后批次到期可被重新认领，旧认领的收尾会因标记不匹配而放弃。
        var token = "claim:" + Guid.NewGuid().ToString("N");
        batch.ProcessingError = token;
        batch.NextAttemptTs = now + ClaimLeaseMs;
        await runtime.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return new(batch.GatewayId, batch.StreamId, batch.Sequence, token);
    }

    private async Task<PreparedIngest> PrepareIngestAsync(IngestClaim claim, CancellationToken ct)
    {
        await using var runtime = await OpenRuntimeAsync(ct);
        var batch = await runtime.GatewayInbox.AsNoTracking().SingleOrDefaultAsync(
            x => x.GatewayId == claim.GatewayId && x.StreamId == claim.StreamId && x.Sequence == claim.Sequence, ct)
            ?? throw new InvalidDataException("网关收件箱批次不存在");
        if (batch.ProcessingError != claim.Token) throw new InvalidOperationException("网关收件箱认领标记已失效");
        if (TokenHash(batch.PayloadJson) != batch.PayloadHash) throw new InvalidDataException("网关收件箱数据校验失败");
        var packet = JsonSerializer.Deserialize<GatewayTelemetry>(batch.PayloadJson, GatewayProtocol.Json)
            ?? throw new InvalidDataException("网关收件箱数据包为空");
        ValidatePacket(packet, Now);
        if (packet.StreamId != claim.StreamId || packet.Sequence != claim.Sequence) throw new InvalidDataException("网关收件箱批次标识与载荷不一致");
        await using var db = await OpenAsync(ct);
        var revision = await db.GatewayConfigurations.AsNoTracking()
            .SingleOrDefaultAsync(x => x.GatewayId == claim.GatewayId && x.Revision == batch.Revision, ct)
            ?? throw new InvalidOperationException($"找不到网关配置修订 {batch.Revision}");
        var metadata = JsonSerializer.Deserialize<GatewayConfiguration>(revision.SnapshotJson, GatewayProtocol.Json)
            ?? throw new InvalidDataException("网关配置快照为空");
        var tags = metadata.Tags.ToDictionary(x => x.Id);
        var stored = await runtime.GatewayArchiveCursors.AsNoTracking()
            .Where(x => x.GatewayId == claim.GatewayId && x.StreamId == claim.StreamId)
            .ToDictionaryAsync(x => x.TagId, ct);
        var working = stored.ToDictionary(x => x.Key, x => new ArchiveState(x.Value.Ts, x.Value.Value, x.Value.Quality, x.Value.Text));
        var history = new List<HistoryValue>();
        var planned = new Dictionary<int, PlannedCursor>();
        var official = _config.TryGetDevice(packet.DeviceId, out var live) && live.Enabled && _paths.Resolve(live).GatewayId == claim.GatewayId;
        if (official)
        {
            foreach (var value in packet.Values)
            {
                if (!tags.TryGetValue(value.TagId, out var tag)) throw new InvalidDataException($"测点 #{value.TagId} 不在配置修订 {batch.Revision} 中");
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
        return new PreparedIngest(claim, history, planned.Values.ToList(), packet);
    }

    private async Task<bool> FinishIngestAsync(PreparedIngest prepared, CancellationToken ct)
    {
        var claim = prepared.Claim;
        var packet = prepared.Packet;
        await using var runtime = await OpenRuntimeAsync(ct); await using var runtimeTx = await runtime.Database.BeginTransactionAsync(ct);
        var batch = await runtime.GatewayInbox.FindAsync([claim.GatewayId, claim.StreamId, claim.Sequence], ct);
        if (batch is null || batch.ProcessingError != claim.Token) return false;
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
        MarkTraceCompleted(runtime, batch, Now);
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
                    if (!Fresh(point.Ts, Now, cutoff)) continue;
                    var stamped = _config.TryGetTag(point.TagId, out var live) ? point with { DefinitionRevision = live.CalculationRevision } : point;
                    // 新格式值按“来源＋代次＋测点＋序号”判定新旧（允许跳号、拒绝旧代次迟到值、重复样本不覆盖）；
                    // 旧版网关报文没有来源字段，继续按采样时间过滤。
                    var accepted = old is null || (stamped.Source is null ? stamped.Ts > old.Ts : TagValueOrdering.ShouldAccept(old, stamped));
                    if (!accepted) continue;
                    _cache.Set(stamped); if (old is null || old.Value != stamped.Value || old.Text != stamped.Text || old.Quality != stamped.Quality) _bus.Publish(stamped);
                }
            }
        }
        return true;
    }

    // 失败分类：数据库忙/IO/超时只退避重试；解析、配置缺失、数据无效等永久错误累计到上限后转死信。
    // 死信保留原始载荷并推进处理序号，避免单个坏包永久阻塞该网关的后续数据。
    // 认领后的所有阶段都走这里，并且只记录仍持有当前认领标记的那次尝试。
    private async Task<bool> RecordFailureAsync(IngestClaim claim, Exception failure, CancellationToken ct)
    {
        try
        {
            await using var runtime = await OpenRuntimeAsync(ct);
            await using var runtimeTx = await runtime.Database.BeginTransactionAsync(ct);
            var batch = await runtime.GatewayInbox.FindAsync([claim.GatewayId, claim.StreamId, claim.Sequence], ct);
            if (batch is null || batch.ProcessingError != claim.Token) return false;
            var attempts = batch.Attempts + 1;
            var transient = IsTransient(failure);
            var max = Math.Max(_settings.MaxInboxAttempts, 1);
            batch.Attempts = attempts;
            if (!transient && attempts >= max)
            {
                batch.DeadLetteredTs = Now;
                batch.NextAttemptTs = 0;
                batch.ProcessingError = Truncate($"已转死信（尝试 {attempts}/{max}）：{failure.Message}", 500);
                MarkTraceDeadLettered(runtime, batch, Now, batch.ProcessingError);
                var stream = await runtime.GatewayStreams.FindAsync([batch.GatewayId, batch.StreamId], ct);
                if (stream is not null && stream.ProcessedThrough < batch.Sequence) stream.ProcessedThrough = batch.Sequence;
                runtime.OperationLogs.Add(new OperationLog
                {
                    UserName = "system", Ts = Now, Action = $"网关 #{batch.GatewayId} 收件箱序号 {batch.Sequence} 转死信",
                    Result = "失败", TargetType = "GatewayInbox", TargetId = $"{batch.StreamId:N}/{batch.Sequence}",
                    Details = Truncate(failure.Message, 1000)
                });
                await runtime.SaveChangesAsync(ct); await runtimeTx.CommitAsync(ct);
                _logger.LogError(failure, "网关 {Gateway} 数据流 {Stream} 序号 {Sequence} 处理失败 {Attempts}/{Max} 次，已转死信并跳过；原始载荷保留待管理员处理",
                    batch.GatewayId, batch.StreamId, batch.Sequence, attempts, max);
                return true;
            }
            batch.NextAttemptTs = Now + RetryDelayMs(_settings, attempts);
            batch.ProcessingError = Truncate($"{(transient ? "临时" : "永久")}错误（尝试 {attempts}/{max}）：{failure.Message}", 500);
            MarkTraceRetryFailure(runtime, batch, batch.ProcessingError);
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