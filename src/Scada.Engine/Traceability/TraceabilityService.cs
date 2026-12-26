using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Scada.Core;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Data;
using Scada.Engine.Control;
using Scada.Engine.Semantics;

namespace Scada.Engine.Traceability;

public sealed record TraceabilityStatus(int JobId, string State, string? PendingSn, long? ScanExpiresTs, int? Reply, string? Error,
    TraceabilityRunKind RunKind = TraceabilityRunKind.Normal, long? OriginalRecordId = null,
    string? CycleNo = null, string? RawSn = null);

public sealed class TraceabilityService(
    IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, IConfigSnapshot config, IRealtimeCache cache,
    ICollectorControl collector, ControlCommandService commands, INodeRole role, ILogger<TraceabilityService> logger) : BackgroundService
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    // 重码检测窗口默认：同一任务近 10 天内已出现过的 SN。任务可另行配置天数。
    public const int DefaultDuplicateCheckWindowDays = 10;
    public const int MinDuplicateCheckWindowDays = 1;
    public const int MaxDuplicateCheckWindowDays = 3650;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<int, (string Sn, string RawSn, string? CycleNo, long ExpiresTs, long Revision, TraceabilityRunKind RunKind, long? OriginalRecordId)> _scans = new();
    private readonly ConcurrentDictionary<int, TraceabilityStatus> _statuses = new();
    private bool _pendingLoaded;

    public static List<int> SnTags(TraceabilityJob job) => JsonSerializer.Deserialize<List<int>>(job.SnTagIdsJson, Json) ?? [];
    public static TraceabilityScannerOptions ScannerOptions(TraceabilityJob job) => JsonSerializer.Deserialize<TraceabilityScannerOptions>(job.ScannerOptionsJson, Json) ?? new();
    public static List<TraceabilityField> Fields(TraceabilityJob job) => JsonSerializer.Deserialize<List<TraceabilityField>>(job.FieldsJson, Json) ?? [];
    public static List<TraceabilityValue> Values(TraceabilityRecord record) => JsonSerializer.Deserialize<List<TraceabilityValue>>(record.ValuesJson, Json) ?? [];

    public TraceabilityStatus Status(int id)
    {
        var status = _statuses.GetValueOrDefault(id) ?? new(id, "idle", null, null, null, null);
        return status.ScanExpiresTs <= ScadaTime.NowMs()
            ? status with { PendingSn = null, ScanExpiresTs = null, RunKind = TraceabilityRunKind.Normal, OriginalRecordId = null, CycleNo = null, RawSn = null }
            : status;
    }

    public async Task<T> ExclusiveAsync<T>(Func<Task<T>> action, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (!_pendingLoaded)
            {
                await LoadPendingAsync(ct);
                _pendingLoaded = true;
            }
            return await action();
        }
        finally { _gate.Release(); }
    }

    public Task<TraceabilityStatus> ScanAsync(int jobId, string sn, CancellationToken ct) =>
        ScanAsync(jobId, sn, TraceabilityRunKind.Normal, null, null, ct);

    public Task<TraceabilityStatus> ScanAsync(int jobId, string sn, TraceabilityRunKind runKind, long? originalRecordId, CancellationToken ct) =>
        ScanAsync(jobId, sn, runKind, originalRecordId, null, ct);

    public Task<TraceabilityStatus> ScanAsync(int jobId, string sn, TraceabilityRunKind runKind, long? originalRecordId,
        string? cycleNo, CancellationToken ct) =>
        BindScanAsync(jobId, sn, TraceabilitySnSource.WebScan, null, runKind, originalRecordId, cycleNo, ct);

    public Task<TraceabilityStatus> ReceiveScannerAsync(int jobId, string sn, TraceabilitySnSource source, long revision, CancellationToken ct) =>
        ReceiveScannerAsync(jobId, sn, source, revision, TraceabilityRunKind.Normal, null, ct);

    public Task<TraceabilityStatus> ReceiveScannerAsync(int jobId, string sn, TraceabilitySnSource source, long revision,
        TraceabilityRunKind runKind, long? originalRecordId, CancellationToken ct)
    {
        if (source is not (TraceabilitySnSource.Tcp or TraceabilitySnSource.Serial))
            throw new InvalidOperationException($"扫码来源无效：{source}，只接受 TCP 或串口扫码器。");
        return BindScanAsync(jobId, sn, source, revision, runKind, originalRecordId, null, ct);
    }

    private Task<TraceabilityStatus> BindScanAsync(int jobId, string sn, TraceabilitySnSource source, long? revision,
        TraceabilityRunKind runKind, long? originalRecordId, string? cycleNo, CancellationToken ct) => ExclusiveAsync(async () =>
    {
        if (!role.IsActive) throw new InvalidOperationException(role.StandbyMessage);
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var job = await db.TraceabilityJobs.SingleOrDefaultAsync(job => job.Id == jobId, ct)
            ?? throw new InvalidOperationException($"追溯任务 #{jobId} 不存在。");
        if (!job.Enabled || job.SnSource != source || revision.HasValue && job.Revision != revision.Value)
            throw new InvalidOperationException($"追溯任务 #{jobId} 不接受该扫码：任务{(job.Enabled ? "已启用" : "已停用")}，SN 来源为 {job.SnSource}，配置版本 r{job.Revision}" +
                (revision.HasValue ? $"，扫码版本 r{revision.Value}" : "") + "。");
        if (await runtime.TraceabilityAttempts.AnyAsync(attempt => attempt.JobId == jobId && attempt.ClosedTs == null, ct))
            throw new InvalidOperationException($"追溯任务 #{jobId} 的上一次采集仍在等待 PLC 确认，暂不能接收新 SN。");
        if (_scans.TryGetValue(jobId, out var previous) && previous.ExpiresTs > ScadaTime.NowMs() && previous.Revision == job.Revision)
            throw new InvalidOperationException($"追溯任务 #{jobId} 已有待用 SN {previous.Sn}（有效至 {DateTimeOffset.FromUnixTimeMilliseconds(previous.ExpiresTs).ToLocalTime():HH:mm:ss}），请先清除再重新扫码。");
        var parsedSn = TraceabilityCapture.NormalizeTextSn(sn);
        var value = parsedSn.Normalized;
        var rawSn = parsedSn.Raw;
        var normalizedCycle = TraceabilityCapture.NormalizeCycleNo(cycleNo);
        if (!Enum.IsDefined(runKind)) throw new InvalidOperationException($"本次采集类型 {runKind} 无效。");
        if (runKind != TraceabilityRunKind.Normal)
        {
            if (originalRecordId is not long originalId)
                throw new InvalidOperationException("返工/复测扫码必须选择同 SN 的原始采集记录。");
            var original = await runtime.TraceabilityRecords.AsNoTracking().SingleOrDefaultAsync(record => record.Id == originalId, ct);
            var originalSn = original is null ? null : string.IsNullOrEmpty(original.NormalizedSn) ? original.Sn : original.NormalizedSn;
            if (original is null || originalSn != value)
                throw new InvalidOperationException($"返工/复测的原记录 #{originalId} 不存在或与 SN {value} 不匹配。");
            if (normalizedCycle is not null && !string.IsNullOrEmpty(original.CycleNo) && normalizedCycle == original.CycleNo)
                throw new InvalidOperationException($"返工/复测必须使用新的工位循环号/设备事务号（原记录循环号为 {original.CycleNo}）。");
        }
        else
        {
            originalRecordId = null;
        }
        var expires = ScadaTime.NowMs() + job.ScanExpirySeconds * 1000L;
        _scans[jobId] = (value, rawSn, normalizedCycle, expires, job.Revision, runKind, originalRecordId);
        await PersistPendingAsync(jobId, value, rawSn, normalizedCycle, expires, job.Revision, runKind, originalRecordId, ct);
        var status = new TraceabilityStatus(jobId, "ready", value, expires, null, null, runKind, originalRecordId, normalizedCycle, rawSn);
        _statuses[jobId] = status;
        await LogScanEventAsync(job, value, TraceabilityScanEventKind.Received, runKind,
            $"扫码到达，有效期至 {DateTimeOffset.FromUnixTimeMilliseconds(expires).ToLocalTime():yyyy-MM-dd HH:mm:ss}" +
            (normalizedCycle is null ? "" : $"，循环 {normalizedCycle}"), ct, normalizedCycle);
        return status;
    }, ct);

    public Task<bool> ClearScanAsync(int id, CancellationToken ct) => ExclusiveAsync(async () =>
    {
        var pending = _scans.TryGetValue(id, out var scan) ? scan : default;
        ResetScan(id);
        await DeletePendingAsync(id, ct);
        if (pending.Sn is not null)
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var job = await db.TraceabilityJobs.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, ct);
            if (job is not null)
                await LogScanEventAsync(job, pending.Sn, TraceabilityScanEventKind.Cleared, pending.RunKind, "人工清除待用 SN", ct, pending.CycleNo);
        }
        return true;
    }, ct);

    public void ResetScan(int id)
    {
        _scans.Remove(id);
        var status = Status(id);
        _statuses[id] = status with
        {
            PendingSn = null, ScanExpiresTs = null, RunKind = TraceabilityRunKind.Normal, OriginalRecordId = null,
            CycleNo = null, RawSn = null,
            State = status.State == "ready" ? "idle" : status.State
        };
    }


    public static int WindowDays(TraceabilityJob job) =>
        job.DuplicateCheckWindowDays is < MinDuplicateCheckWindowDays or > MaxDuplicateCheckWindowDays
            ? DefaultDuplicateCheckWindowDays
            : job.DuplicateCheckWindowDays;

    public static long WindowMs(TraceabilityJob job) => WindowDays(job) * 24L * 60 * 60 * 1000;

    public static string? ListenWarning(TraceabilityJob job)
    {
        if (job.SnSource != TraceabilitySnSource.Tcp) return null;
        var options = ScannerOptions(job);
        if (options.TcpMode != TraceabilityTcpMode.Server) return null;
        if (TraceabilityScannerConnection.IsLoopbackListen(options.Host)) return null;
        if (options.AllowedSources is { Count: > 0 }) return null;
        return $"TCP 扫码器正在监听 {options.Host}:{options.Port}（非环回），未配置来源 IP 允许名单，任何能连上的客户端都可以注入 SN。";
    }

    private async Task LoadPendingAsync(CancellationToken ct)
    {
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var now = ScadaTime.NowMs();
        var rows = await runtime.TraceabilityPendingScans.AsNoTracking().Where(row => row.ExpiresTs > now).ToListAsync(ct);
        foreach (var row in rows)
        {
            var rawSn = string.IsNullOrEmpty(row.RawSn) ? row.Sn : row.RawSn;
            _scans[row.JobId] = (row.Sn, rawSn, row.CycleNo, row.ExpiresTs, row.Revision, row.RunKind, row.OriginalRecordId);
            _statuses[row.JobId] = new TraceabilityStatus(row.JobId, "ready", row.Sn, row.ExpiresTs, null, null, row.RunKind, row.OriginalRecordId, row.CycleNo, rawSn);
        }
        var expired = await runtime.TraceabilityPendingScans.Where(row => row.ExpiresTs <= now).ToListAsync(ct);
        if (expired.Count > 0)
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var jobs = await db.TraceabilityJobs.AsNoTracking().ToDictionaryAsync(job => job.Id, ct);
            foreach (var row in expired)
                if (jobs.TryGetValue(row.JobId, out var job))
                    runtime.TraceabilityScanEvents.Add(new TraceabilityScanEvent
                    {
                        JobId = job.Id, JobName = job.Name, AreaId = AreaOf(job), Sn = row.Sn, CycleNo = row.CycleNo,
                        Kind = TraceabilityScanEventKind.Expired, RunKind = row.RunKind, Ts = now, Detail = "服务重启时发现待用 SN 已过期"
                    });
            runtime.TraceabilityPendingScans.RemoveRange(expired);
            await runtime.SaveChangesAsync(ct);
        }
    }

    private int AreaOf(TraceabilityJob job) =>
        config.TryGetTag(job.TriggerTagId, out var tag) && tag.DeviceId is int deviceId && config.TryGetDevice(deviceId, out var device)
            ? device.AreaId
            : 0;

    private async Task LogScanEventAsync(TraceabilityJob job, string sn, TraceabilityScanEventKind kind,
        TraceabilityRunKind runKind, string? detail, CancellationToken ct, string? cycleNo = null)
    {
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        runtime.TraceabilityScanEvents.Add(new TraceabilityScanEvent
        {
            JobId = job.Id, JobName = job.Name, AreaId = AreaOf(job), Sn = sn, CycleNo = cycleNo, Kind = kind,
            RunKind = runKind, Ts = ScadaTime.NowMs(), Detail = detail
        });
        await runtime.SaveChangesAsync(ct);
    }

    private async Task PersistPendingAsync(int jobId, string sn, string rawSn, string? cycleNo, long expiresTs, long revision,
        TraceabilityRunKind runKind, long? originalRecordId, CancellationToken ct)
    {
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var row = await runtime.TraceabilityPendingScans.FindAsync([jobId], ct);
        if (row is null)
        {
            runtime.TraceabilityPendingScans.Add(new TraceabilityPendingScan
            {
                JobId = jobId, Sn = sn, RawSn = rawSn, CycleNo = cycleNo, ExpiresTs = expiresTs, Revision = revision,
                RunKind = runKind, OriginalRecordId = originalRecordId
            });
        }
        else
        {
            row.Sn = sn; row.RawSn = rawSn; row.CycleNo = cycleNo; row.ExpiresTs = expiresTs; row.Revision = revision;
            row.RunKind = runKind; row.OriginalRecordId = originalRecordId;
        }
        await runtime.SaveChangesAsync(ct);
    }

    private async Task DeletePendingAsync(int jobId, CancellationToken ct)
    {
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var row = await runtime.TraceabilityPendingScans.FindAsync([jobId], ct);
        if (row is null) return;
        runtime.TraceabilityPendingScans.Remove(row);
        await runtime.SaveChangesAsync(ct);
    }

    public List<string> Validate(TraceabilityJob job)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(job.Name) || job.Name.Length > 100) errors.Add($"任务名称须为 1～100 个字符，当前 {job.Name?.Length ?? 0} 个。");
        if (!Enum.IsDefined(job.SnSource) || !Enum.IsDefined(job.SnFormat)) errors.Add($"SN 来源（{job.SnSource}）或格式（{job.SnFormat}）无效。");
        if (job.ScanExpirySeconds is < 5 or > 3600) errors.Add($"扫码有效期须为 5～3600 秒，当前为 {job.ScanExpirySeconds} 秒。");
        if (job.DuplicateCheckWindowDays is < MinDuplicateCheckWindowDays or > MaxDuplicateCheckWindowDays)
            errors.Add($"重码检测窗口须为 {MinDuplicateCheckWindowDays}～{MaxDuplicateCheckWindowDays} 天，当前为 {job.DuplicateCheckWindowDays} 天。");
        if (job.SnSource is TraceabilitySnSource.Tcp or TraceabilitySnSource.Serial)
        {
            TraceabilityScannerOptions options;
            try { options = ScannerOptions(job); }
            catch (JsonException ex) { errors.Add($"扫码器配置无法解析：{ex.Message}"); return errors; }
            if (!Enum.IsDefined(options.Terminator) || !Enum.IsDefined(options.Encoding))
                errors.Add($"扫码器终止符（{options.Terminator}）或编码（{options.Encoding}）无效。");
            if (job.SnSource == TraceabilitySnSource.Tcp)
            {
                if (!Enum.IsDefined(options.TcpMode) || string.IsNullOrWhiteSpace(options.Host) || options.Host.Length > 253 || options.Host.Any(char.IsWhiteSpace) || options.Port is < 1 or > 65535)
                    errors.Add($"TCP 扫码器须配置 1～253 个字符且不含空白的主机名（当前“{options.Host}”）和 1～65535 的端口（当前 {options.Port}）。");
                if (options.TcpMode == TraceabilityTcpMode.Server && !System.Net.IPAddress.TryParse(options.Host, out _))
                    errors.Add($"TCP 监听地址“{options.Host}”不是本机 IP 地址。");
                if (TraceabilityScannerConnection.InvalidAllowedSources(options.AllowedSources) is { } allowError)
                    errors.Add(allowError);
            }
            else if (string.IsNullOrWhiteSpace(options.SerialPort) || options.SerialPort.Length > 128 || options.BaudRate is < 300 or > 921600 || options.DataBits is < 5 or > 8 || !Enum.IsDefined(options.Parity) || !Enum.IsDefined(options.StopBits))
                errors.Add($"串口扫码器设置无效：端口“{options.SerialPort}”，波特率 {options.BaudRate}，数据位 {options.DataBits}，校验 {options.Parity}，停止位 {options.StopBits}。");
        }
        if (!config.TryGetTag(job.TriggerTagId, out var trigger) || trigger.Kind != TagKind.Physical || trigger.DeviceId is not int deviceId || !config.TryGetDevice(deviceId, out var device))
        { errors.Add($"触发点 #{job.TriggerTagId} 必须是直连 PLC 的物理点。"); return errors; }
        if (!TraceabilityAcquisition.SupportsImmediateRead(device.Protocol))
            errors.Add(TraceabilityAcquisition.UnsupportedMessage(deviceId, device.Protocol, device.GatewayId));
        if (!trigger.Writable || trigger.DataType is TagDataType.Bool or TagDataType.String || trigger.Scale != 1 || trigger.Offset != 0 ||
            !CommandValuePolicy.TryGetRawValue(trigger, 1, out _, out _) || !CommandValuePolicy.TryGetRawValue(trigger, 2, out _, out _) || !CommandValuePolicy.TryGetRawValue(trigger, 3, out _, out _))
            errors.Add($"触发点 #{trigger.Id} 须可写、非 Bool、缩放系数 1、偏移 0，并能写入原始值 1、2、3。");
        var snTags = SnTags(job);
        var fields = Fields(job);
        if (job.CycleTagId is int cycleTagId)
        {
            if (cycleTagId == trigger.Id || !config.TryGetTag(cycleTagId, out var cycleTag) ||
                cycleTag.Kind != TagKind.Physical || cycleTag.DeviceId != deviceId)
                errors.Add($"工位循环号/设备事务号点 #{cycleTagId} 必须属于触发点所在 PLC #{deviceId}，且不能是触发点本身。");
            else if (cycleTag.DataType is TagDataType.Bool or TagDataType.String)
                errors.Add($"工位循环号/设备事务号点 #{cycleTagId} 必须为数值测点。");
            else if (snTags.Contains(cycleTagId))
                errors.Add($"工位循环号/设备事务号点 #{cycleTagId} 不能与 SN 寄存器重复。");
        }
        if (fields.Count is < 1 or > 64 || fields.Any(field => string.IsNullOrWhiteSpace(field.Name) || field.Name.Length > 100) || fields.Select(field => field.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != fields.Count)
            errors.Add($"须配置 1～64 个数据字段，名称非空、不重复且不超过 100 个字符（当前 {fields.Count} 个）。");
        var outcomeMappings = fields.Select(field => field.OutcomeMapping).OfType<TraceabilityOutcomeMapping>().ToArray();
        if (outcomeMappings.Length > 1 || outcomeMappings.Any(mapping =>
            !double.IsFinite(mapping.PassValue) || !double.IsFinite(mapping.FailValue) || mapping.PassValue == mapping.FailValue))
            errors.Add("最多只能有一个检验结果字段，且合格/不合格值必须不同且为有限数值。");
        if (job.SnSource != TraceabilitySnSource.Plc && snTags.Count != 0) errors.Add($"SN 来源为 {job.SnSource}，不能同时配置 {snTags.Count} 个 PLC SN 寄存器。");
        if (job.SnSource == TraceabilitySnSource.Plc && (snTags.Count is < 1 or > 100 || snTags.Distinct().Count() != snTags.Count || job.SnFormat == TraceabilitySnFormat.Numeric && snTags.Count != 1))
            errors.Add($"PLC SN 须配置 1 个数值点，或 1～100 个按字节顺序排列的 ASCII 寄存器（当前 {snTags.Count} 个，格式 {job.SnFormat}）。");
        foreach (var id in fields.Select(field => field.TagId).Concat(snTags))
        {
            if (id == trigger.Id || !config.TryGetTag(id, out var tag) || tag.Kind != TagKind.Physical || tag.DeviceId != deviceId)
            { errors.Add($"点 #{id} 必须属于触发点所在 PLC #{deviceId}，且不能是触发点本身。"); continue; }
            if (tag.DataType == TagDataType.String)
            { errors.Add($"点 #{id} 是字符串测点，追溯只支持数值测点。"); continue; }
            if (snTags.Contains(id) && job.SnFormat != TraceabilitySnFormat.Numeric && (tag.DataType != TagDataType.UInt16 || tag.Scale != 1 || tag.Offset != 0))
                errors.Add($"ASCII SN 点 #{id} 须为未缩放、无偏移的 UInt16 寄存器（当前 {tag.DataType}，缩放 {tag.Scale}，偏移 {tag.Offset}）。");
        }
        return errors;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await ProcessOnceAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError(ex, "Traceability polling failed"); }
            try { if (!await timer.WaitForNextTickAsync(stoppingToken)) break; }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }

    public async Task ProcessOnceAsync(CancellationToken ct)
    {
        if (!role.IsActive) return;
        await ExclusiveAsync(async () =>
        {
            if (!_pendingLoaded)
            {
                await LoadPendingAsync(ct);
                _pendingLoaded = true;
            }
            var nowExpire = ScadaTime.NowMs();
            var staleScans = _scans.Where(pair => pair.Value.ExpiresTs <= nowExpire).ToList();
            foreach (var stale in staleScans) _scans.Remove(stale.Key);
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            var jobs = await db.TraceabilityJobs.AsNoTracking().ToListAsync(ct);
            foreach (var stale in staleScans)
            {
                await DeletePendingAsync(stale.Key, ct);
                if (jobs.FirstOrDefault(job => job.Id == stale.Key) is { } staleJob)
                    await LogScanEventAsync(staleJob, stale.Value.Sn, TraceabilityScanEventKind.Expired, stale.Value.RunKind,
                        "待用 SN 已过期，未收到触发", ct, stale.Value.CycleNo);
            }
            foreach (var job in jobs)
            {
                if (!role.IsActive) break;
                try { await ProcessJobAsync(job, ct); }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    var status = Status(job.Id);
                    _statuses[job.Id] = status with { State = "error", Error = ex.Message };
                    logger.LogWarning(ex, "Traceability job {JobId} failed", job.Id);
                }
            }
            return true;
        }, ct);
    }

    private async Task ProcessJobAsync(TraceabilityJob job, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var pending = await runtime.TraceabilityAttempts.SingleOrDefaultAsync(attempt => attempt.JobId == job.Id && attempt.ClosedTs == null, ct);
        if (!job.Enabled && pending is null) return;
        if (!config.TryGetTag(job.TriggerTagId, out var trigger) || trigger.DeviceId is not int deviceId || !config.TryGetDevice(deviceId, out var device))
            throw new InvalidOperationException($"追溯任务 #{job.Id}（{job.Name}）的触发点 #{job.TriggerTagId} 所在 PLC 不可用或已被删除。");
        if (pending is not null)
        {
            if (pending.Reply == 0)
            {
                pending.Reply = 3; pending.FailureKind = TraceabilityFailureKind.Interrupted;
                pending.Error = $"采集在提交前中断（尝试 {pending.Id.ToString("N")[..8]}），不会自动重新采集。";
                pending.Reason = string.IsNullOrEmpty(pending.Reason) ? "提交前中断" : pending.Reason;
                await db.SaveChangesAsync(ct);
                await runtime.SaveChangesAsync(ct);
                await ReplyAsync(runtime, job, trigger, pending, ct);
                return;
            }
            if (pending.Reply == 2)
            {
                var existing = pending.RecordId is long recordId
                    ? await runtime.TraceabilityRecords.SingleOrDefaultAsync(record => record.Id == recordId, ct)
                    : await runtime.TraceabilityRecords.SingleOrDefaultAsync(record => record.CycleId == pending.Id, ct);
                if (existing is not null)
                {
                    if (pending.Kind == TraceabilityAttemptKind.ReplyRetry)
                    {
                        pending.RetryCount++;
                        pending.Reason = $"回写应答第 {pending.RetryCount} 次重试";
                        await runtime.SaveChangesAsync(ct);
                        try { await ReplyAsync(runtime, job, trigger, pending, ct); }
                        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                        {
                            pending.Error = $"回写应答重试失败：{ex.Message}";
                            pending.Reason = $"第 {pending.RetryCount} 次重试失败：{ex.Message}";
                            await runtime.SaveChangesAsync(ct);
                            _statuses[job.Id] = new(job.Id, "awaitingReply", null, null, 2, pending.Error,
                                TraceabilityRunKind.Normal, existing.OriginalRecordId, pending.CycleNo, pending.RawSn);
                        }
                        return;
                    }
                    // 首次入库后回写超时：保留原记录，新建同循环重试尝试并留下原因，便于看到两次尝试。
                    var existingSnForRetry = string.IsNullOrEmpty(existing.NormalizedSn) ? existing.Sn : existing.NormalizedSn;
                    if (_scans.TryGetValue(job.Id, out var queuedRetry) && queuedRetry.Revision == job.Revision &&
                        queuedRetry.Sn == existingSnForRetry && queuedRetry.RunKind == existing.RunKind &&
                        (string.IsNullOrEmpty(queuedRetry.CycleNo) || string.IsNullOrEmpty(existing.CycleNo) ||
                         queuedRetry.CycleNo == existing.CycleNo))
                    {
                        _scans.Remove(job.Id);
                        await DeletePendingAsync(job.Id, ct);
                    }
                    pending.ClosedTs = ScadaTime.NowMs();
                    pending.FailureKind = TraceabilityFailureKind.AwaitingPlc;
                    pending.Error ??= "回写应答超时，等待同循环重试";
                    pending.Reason = string.IsNullOrEmpty(pending.Reason) ? "首次入库后回写应答超时" : pending.Reason;
                    await runtime.SaveChangesAsync(ct);
                    var normalizedSn = string.IsNullOrEmpty(pending.NormalizedSn) ? pending.Sn ?? existing.Sn : pending.NormalizedSn;
                    var rawSn = string.IsNullOrEmpty(pending.RawSn) ? existing.RawSn : pending.RawSn;
                    var retry = new TraceabilityAttempt
                    {
                        Id = Guid.NewGuid(), JobId = job.Id, JobName = job.Name, AreaId = device.AreaId, DeviceId = deviceId,
                        Sn = normalizedSn, NormalizedSn = normalizedSn, RawSn = rawSn,
                        SnPath = string.IsNullOrEmpty(pending.SnPath) ? existing.SnPath : pending.SnPath,
                        CycleNo = string.IsNullOrEmpty(pending.CycleNo) ? existing.CycleNo : pending.CycleNo,
                        Kind = TraceabilityAttemptKind.ReplyRetry,
                        RetryOfAttemptId = pending.Id, RetryOfRecordId = existing.Id, RecordId = existing.Id,
                        RetryCount = pending.RetryCount + 1,
                        Reason = "首次入库后回写应答超时，同循环重试找回原记录",
                        StartedTs = ScadaTime.NowMs(), Reply = 2
                    };
                    runtime.TraceabilityAttempts.Add(retry);
                    await runtime.SaveChangesAsync(ct);
                    _statuses[job.Id] = new(job.Id, "retrying", retry.Sn, null, 2, "回写应答超时，正在同循环重试",
                        TraceabilityRunKind.Normal, existing.OriginalRecordId, retry.CycleNo, retry.RawSn);
                    try { await ReplyAsync(runtime, job, trigger, retry, ct); }
                    catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                    {
                        retry.Error = $"回写应答重试失败：{ex.Message}";
                        retry.Reason = $"第 {retry.RetryCount} 次重试失败：{ex.Message}";
                        await runtime.SaveChangesAsync(ct);
                        _statuses[job.Id] = new(job.Id, "awaitingReply", null, null, 2, retry.Error,
                            TraceabilityRunKind.Normal, existing.OriginalRecordId, retry.CycleNo, retry.RawSn);
                    }
                    return;
                }
            }
            await ReplyAsync(runtime, job, trigger, pending, ct);
            return;
        }
        var current = cache.Get(trigger.Id);
        var now = ScadaTime.NowMs();
        if (current is null || current.Quality != TagQuality.Good || current.Ts < now - Math.Max(5000L, (long)Scada.Core.Entities.ScanCadence.Effective(device, trigger) * 3))
        {
            var detail = current is null
                ? "实时缓存中没有该点"
                : $"质量为 {current.Quality}，最后更新于 {DateTimeOffset.FromUnixTimeMilliseconds(current.Ts).ToLocalTime():HH:mm:ss}";
            _statuses[job.Id] = Status(job.Id) with { State = "offline", Error = $"触发点 #{trigger.Id} 离线或数值过期：{detail}。" };
            return;
        }
        if (current.Value != 1) return;
        var validation = Validate(job);
        if (validation.Count > 0) throw new InvalidOperationException(string.Join(" ", validation));
        var hasScan = _scans.Remove(job.Id, out var scanned) && scanned.ExpiresTs > now && scanned.Revision == job.Revision;
        var scan = hasScan ? scanned.Sn : null;
        var scanRaw = hasScan ? scanned.RawSn : null;
        var scanCycleNo = hasScan ? scanned.CycleNo : null;
        var runKind = hasScan ? scanned.RunKind : TraceabilityRunKind.Normal;
        var originalRecordId = hasScan ? scanned.OriginalRecordId : null;
        if (scan is not null)
        {
            await DeletePendingAsync(job.Id, ct);
            runtime.TraceabilityScanEvents.Add(new TraceabilityScanEvent
            {
                JobId = job.Id, JobName = job.Name, AreaId = device.AreaId, Sn = scan, CycleNo = scanCycleNo,
                Kind = TraceabilityScanEventKind.Triggered, RunKind = runKind, Ts = now,
                Detail = $"触发点 #{trigger.Id} 收到上升沿，开始采集" + (string.IsNullOrEmpty(scanCycleNo) ? "" : $"，循环 {scanCycleNo}")
            });
        }
        var attempt = new TraceabilityAttempt
        {
            Id = Guid.NewGuid(), JobId = job.Id, JobName = job.Name, AreaId = device.AreaId, DeviceId = deviceId,
            Sn = scan, NormalizedSn = scan ?? "", RawSn = hasScan ? scanRaw ?? scan ?? "" : "",
            SnPath = hasScan ? "Text" : "", CycleNo = scanCycleNo ?? "",
            Kind = runKind switch
            {
                TraceabilityRunKind.Rework => TraceabilityAttemptKind.Rework,
                TraceabilityRunKind.Retest => TraceabilityAttemptKind.Retest,
                _ => TraceabilityAttemptKind.Capture
            },
            Reason = runKind switch
            {
                TraceabilityRunKind.Rework => "返工新循环",
                TraceabilityRunKind.Retest => "复测新循环",
                _ => ""
            },
            StartedTs = now
        };
        runtime.TraceabilityAttempts.Add(attempt);
        try { await runtime.SaveChangesAsync(ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var failure = await WriteReplyAsync(trigger, 3, attempt.Id, ct);
            _statuses[job.Id] = new(job.Id, failure.Success ? "failed" : "awaitingReply", null, null, 3,
                failure.Success ? ex.Message : $"{ex.Message}；应答被拒绝：{failure.Message}");
            logger.LogError(ex, "Cannot start traceability capture for job {JobId} because its database is unavailable", job.Id);
            return;
        }
        _statuses[job.Id] = new(job.Id, "capturing", null, null, null, null, runKind, originalRecordId, scanCycleNo, scanRaw);
        var result = await TraceabilityCapture.RunAsync(async token =>
        {
            var fields = Fields(job);
            var snIds = job.SnSource == TraceabilitySnSource.Plc ? SnTags(job) : [];
            var cycleNo = "";
            if (job.CycleTagId is int configuredCycleTag)
            {
                var cycleValue = (await collector.ReadAsync(deviceId, [configuredCycleTag], token)).Single();
                if (cycleValue.Quality != TagQuality.Good || !double.IsFinite(cycleValue.Value))
                    throw new IOException($"工位循环号/设备事务号点 #{configuredCycleTag} 质量为 {cycleValue.Quality} 或数值无效。");
                TraceabilityCapture.EnsureOfficial([cycleValue], job.AllowSimulated);
                cycleNo = TraceabilityCapture.FormatCycleNo(cycleValue.Value);
            }
            else if (!string.IsNullOrWhiteSpace(scanCycleNo))
            {
                cycleNo = TraceabilityCapture.NormalizeCycleNo(scanCycleNo) ?? "";
            }
            TraceabilitySnResult? preReadSn = null;
            if (cycleNo.Length > 0)
            {
                preReadSn = job.SnSource == TraceabilitySnSource.Plc
                    ? null
                    : TraceabilityCapture.NormalizeTextSn(scanRaw ?? scan);
                var existing = await runtime.TraceabilityRecords.AsNoTracking()
                    .Where(record => record.JobId == job.Id && record.CycleNo == cycleNo)
                    .OrderByDescending(record => record.Id).FirstOrDefaultAsync(token);
                if (existing is not null)
                {
                    var existingSn = string.IsNullOrEmpty(existing.NormalizedSn) ? existing.Sn : existing.NormalizedSn;
                    if (preReadSn is not null && existingSn != preReadSn.Normalized || existing.RunKind != runKind)
                        throw new TraceabilityFailureException(TraceabilityFailureKind.Duplicate,
                            $"工位循环号/设备事务号 {cycleNo} 已用于记录 #{existing.Id}（SN {existing.Sn}，类型 {existing.RunKind}），不能作为新的采集提交。", existing.Id);
                    // 相同循环重试：仅校验触发仍在请求状态，不重复读取参数/不重复入库。
                    var triggerValue = (await collector.ReadAsync(deviceId, [trigger.Id], token)).Single();
                    if (triggerValue.Quality != TagQuality.Good || !double.IsFinite(triggerValue.Value))
                        throw new IOException($"采集点 #{trigger.Id} 缺失、质量为非 Good 或数值无效。");
                    if (triggerValue.Value != 1)
                        throw new IOException($"PLC 已撤回采集请求：触发点 #{trigger.Id} 当前值为 {triggerValue.Value}，不再是 1。");
                    TraceabilityCapture.EnsureOfficial([triggerValue], job.AllowSimulated);
                    if (preReadSn is not null)
                    {
                        attempt.Sn = preReadSn.Normalized;
                        attempt.RawSn = preReadSn.Raw;
                        attempt.NormalizedSn = preReadSn.Normalized;
                        attempt.SnPath = preReadSn.Path;
                    }
                    else
                    {
                        attempt.Sn = existingSn;
                        attempt.RawSn = string.IsNullOrEmpty(existing.RawSn) ? existing.Sn : existing.RawSn;
                        attempt.NormalizedSn = existingSn;
                        attempt.SnPath = string.IsNullOrEmpty(existing.SnPath) ? "Numeric" : existing.SnPath;
                    }
                    attempt.CycleNo = cycleNo;
                    attempt.Kind = TraceabilityAttemptKind.Retry;
                    attempt.RetryOfAttemptId = existing.CycleId;
                    attempt.RetryOfRecordId = existing.Id;
                    attempt.RecordId = existing.Id;
                    attempt.Reply = 2;
                    attempt.Reason = $"相同循环 {cycleNo} 重试，找回原记录 #{existing.Id}";
                    throw new TraceabilityCycleReuseException(existing);
                }
            }
            var idList = fields.Select(field => field.TagId).Concat(snIds).ToList();
            idList.Add(trigger.Id);
            var ids = idList.Distinct().ToArray();
            var values = (await collector.ReadAsync(deviceId, ids, token)).ToDictionary(value => value.TagId);
            foreach (var id in ids)
                if (!values.TryGetValue(id, out var value) || value.Quality != TagQuality.Good || !double.IsFinite(value.Value))
                    throw new IOException($"采集点 #{id} 缺失、质量为非 Good 或数值无效。");
            if (values[trigger.Id].Value != 1)
                throw new IOException($"PLC 已撤回采集请求：触发点 #{trigger.Id} 当前值为 {values[trigger.Id].Value}，不再是 1。");
            TraceabilityCapture.EnsureOfficial(values.Values, job.AllowSimulated);
            var snResult = job.SnSource == TraceabilitySnSource.Plc
                ? TraceabilityCapture.ReadSnResult(snIds.Select(id => values[id]).ToArray(), job.SnFormat)
                : preReadSn ?? TraceabilityCapture.NormalizeTextSn(scanRaw ?? scan);
            var sn = snResult.Normalized;
            attempt.Sn = sn;
            attempt.RawSn = snResult.Raw;
            attempt.NormalizedSn = sn;
            attempt.SnPath = snResult.Path;
            attempt.CycleNo = cycleNo;
            var simulated = values.Values.Any(value => value.Simulated);
            long? duplicateOfRecordId = null;
            if (job.DuplicateCheckEnabled && runKind == TraceabilityRunKind.Normal)
            {
                duplicateOfRecordId = await runtime.TraceabilityRecords
                    .Where(record => record.JobId == job.Id && record.Sn == sn && record.Simulated == simulated && record.Ts >= now - WindowMs(job))
                    .OrderByDescending(record => record.Ts).ThenByDescending(record => record.Id)
                    .Select(record => (long?)record.Id).FirstOrDefaultAsync(token);
            }
            if (duplicateOfRecordId is not null)
                throw new TraceabilityFailureException(TraceabilityFailureKind.Duplicate,
                    $"SN {sn} 在本任务近 {WindowDays(job)} 天内已采集过（重码），本次采集被拒绝并应答 3。", duplicateOfRecordId);
            var payload = fields.Select(field =>
            {
                var value = values[field.TagId];
                return new TraceabilityValue(field.Name, field.TagId, value.Value,
                    config.TryGetTag(field.TagId, out var tag) ? tag.Unit : null,
                    field.OutcomeMapping?.Evaluate(value.Value), value.Ts, value.SourceTs, value.Quality, value.Simulated);
            }).ToArray();
            var sampledTs = payload.Where(value => value.Ts.HasValue).Select(value => value.Ts!.Value).DefaultIfEmpty(0).Max();
            return new TraceabilityRecord
            {
                CycleId = attempt.Id, JobId = job.Id, JobName = job.Name, AreaId = device.AreaId, Sn = sn,
                RawSn = snResult.Raw, NormalizedSn = sn, SnPath = snResult.Path, CycleNo = cycleNo,
                Ts = ScadaTime.NowMs(), SampledTs = sampledTs == 0 ? null : sampledTs,
                ValuesJson = JsonSerializer.Serialize(payload, Json),
                Outcome = payload.SingleOrDefault(value => value.Outcome.HasValue)?.Outcome ?? TraceabilityOutcome.NotEvaluated,
                Simulated = simulated, JobRevision = job.Revision, SnSource = job.SnSource,
                RunKind = runKind, OriginalRecordId = originalRecordId,
                RuleSnapshotHash = BusinessSemanticsHash.TraceabilityRuleHash(job)
            };
        }, async (record, token) =>
        {
            runtime.TraceabilityRecords.Add(record);
            attempt.Reply = 2;
            try
            {
                await db.SaveChangesAsync(token);
                await runtime.SaveChangesAsync(token);
                attempt.RecordId = record.Id;
                await runtime.SaveChangesAsync(token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new TraceabilityFailureException(TraceabilityFailureKind.PersistenceFailed, ex.Message);
            }
        }, async (code, token) =>
        {
            if (code == 3)
            {
                foreach (var entry in runtime.ChangeTracker.Entries<TraceabilityRecord>().Where(entry => entry.State == EntityState.Added).ToList()) entry.State = EntityState.Detached;
                attempt.Reply = 3; attempt.Error = "采集或数据库提交失败，已向 PLC 应答 3。";
                try { await runtime.SaveChangesAsync(token); }
                catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogError(ex, "Cannot persist failed capture for traceability job {JobId} attempt {AttemptId} before replying 3", job.Id, attempt.Id); }
            }
            await ReplyAsync(runtime, job, trigger, attempt, token);
        }, ct);
        if (result.Error is not null)
        {
            attempt.Error = result.Error;
            attempt.FailureKind = result.FailureKind;
            attempt.DuplicateOfRecordId = result.DuplicateOfRecordId;
            attempt.WindowDays = result.FailureKind == TraceabilityFailureKind.Duplicate ? WindowDays(job) : null;
            try { await runtime.SaveChangesAsync(ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogError(ex, "Failed to persist traceability failure for job {JobId} attempt {AttemptId}", job.Id, attempt.Id); }
        }
        else if (result.ReplyError is not null)
        {
            attempt.Error = attempt.Kind == TraceabilityAttemptKind.Retry
                ? $"相同循环重试回写应答超时：{result.ReplyError}"
                : $"首次入库后回写应答超时：{result.ReplyError}";
            attempt.FailureKind = TraceabilityFailureKind.AwaitingPlc;
            attempt.Reason = attempt.Error;
            try { await runtime.SaveChangesAsync(ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogError(ex, "Failed to persist traceability reply timeout for job {JobId} attempt {AttemptId}", job.Id, attempt.Id); }
        }
        _statuses[job.Id] = new(job.Id, result.ReplyError is not null ? "awaitingReply" : result.Reply == 2 ? "completed" : "failed",
            null, null, result.Reply, result.ReplyError ?? result.Error, runKind, originalRecordId, attempt.CycleNo, attempt.RawSn);
    }

    private async Task ReplyAsync(RuntimeDbContext runtime, TraceabilityJob job, Tag trigger, TraceabilityAttempt attempt, CancellationToken ct)
    {
        if (!role.IsActive) throw new InvalidOperationException(role.StandbyMessage);
        var feedback = (await collector.ReadAsync(trigger.DeviceId!.Value, [trigger.Id], ct)).Single();
        if (feedback.Quality != TagQuality.Good) throw new IOException($"无法在应答前校验触发点 #{trigger.Id}：质量为 {feedback.Quality}。");
        if (feedback.Value != attempt.Reply && feedback.Value != 1)
            throw new IOException($"触发点 #{trigger.Id} 在确认前变为 {feedback.Value}（期望 {attempt.Reply} 或 1），待确认结果需人工核对。");
        if (feedback.Value == 1)
        {
            var result = await WriteReplyAsync(trigger, attempt.Reply, attempt.Id, ct, attempt.CycleNo);
            if (!result.Success) throw new IOException($"向触发点 #{trigger.Id} 写入应答 {attempt.Reply} 失败：{result.Message}");
        }
        attempt.Acknowledged = true; attempt.ClosedTs = ScadaTime.NowMs();
        if (attempt.Reply == 2) attempt.Error = null;
        var record = attempt.RecordId is long recordId
            ? await runtime.TraceabilityRecords.SingleOrDefaultAsync(row => row.Id == recordId, ct)
            : await runtime.TraceabilityRecords.SingleOrDefaultAsync(row => row.CycleId == attempt.Id, ct);
        if (record is not null) record.Acknowledged = true;
        await runtime.SaveChangesAsync(ct);
        _statuses[job.Id] = new(job.Id, attempt.Reply == 2 ? "completed" : "failed", null, null, attempt.Reply, attempt.Error,
            TraceabilityRunKind.Normal, record?.OriginalRecordId, attempt.CycleNo, attempt.RawSn);
    }

    /// <summary>同一尝试、同一应答码始终得到同一命令号，重试不会再写一次。</summary>
    internal static Guid TraceabilityCommandId(Guid attemptId, int reply)
    {
        var bytes = attemptId.ToByteArray();
        bytes[^1] ^= (byte)reply;
        return new Guid(bytes);
    }

    // 追溯应答走控制闭环：挂牌或就地时拒绝并留下审计，命令号保持幂等，服务来源写入现场。
    private Task<ControlSubmissionResult> WriteReplyAsync(Tag trigger, int reply, Guid attemptId, CancellationToken ct, string? cycleNo = null) =>
        commands.SubmitAsync(new ControlSubmission(
            trigger.Id, reply, new ControlActor(null, "traceability"), ControlOrigin.Traceability,
            string.IsNullOrWhiteSpace(cycleNo) ? $"追溯应答 {reply}" : $"追溯应答 {reply}（循环 {cycleNo}）",
            Confirmed: true, RequestId: TraceabilityCommandId(attemptId, reply), Service: true), ct);

}
