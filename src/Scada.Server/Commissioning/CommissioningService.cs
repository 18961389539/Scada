using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Versioning;
using Scada.Data;
using Scada.Server.Services;

namespace Scada.Server.Commissioning;

/// <summary>
/// 设备自动调试助手：只读采集 + 人工确认。
/// 负责会话持久化（JSON 文件，放在配置库同级的 commissioning 目录）、清单导入与任务生成、
/// 实时总线只读订阅与有效变化计数、八类检查评估、问题整改复验、报告生成与 FAT/SAT 验收关联。
/// 全链路不调用任何控制写入接口（不写 PLC、不产生控制命令）。
/// </summary>
public sealed class CommissioningService : BackgroundService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false
    };

    private const int MaxImportBytes = 8 * 1024 * 1024;
    private const int MaxStoredRowErrors = 200;

    private readonly IDbContextFactory<ConfigDbContext> _configFactory;
    private readonly IDbContextFactory<RuntimeDbContext> _runtimeFactory;
    private readonly IRealtimeCache _cache;
    private readonly IRealtimeBus _bus;
    private readonly IOptions<ScadaSettings> _options;
    private readonly TimeProvider _clock;
    private readonly ProjectAcceptanceService _acceptance;
    private readonly ILogger<CommissioningService> _logger;

    private readonly object _sync = new();
    private CommissioningSessionDocument? _active;
    private CommissioningRuntimeIndex? _index;
    private bool _dirty;
    private long _lastFlushTs;
    private CommissioningAlarmSnapshot? _alarmCache;
    private long _alarmCacheTs;

    public int ScanIntervalMs { get; set; } = 500;
    public int FlushIntervalMs { get; set; } = 2_000;
    public int AlarmCacheMs { get; set; } = 1_500;

    public CommissioningService(
        IDbContextFactory<ConfigDbContext> configFactory,
        IDbContextFactory<RuntimeDbContext> runtimeFactory,
        IRealtimeCache cache,
        IRealtimeBus bus,
        IOptions<ScadaSettings> options,
        TimeProvider clock,
        ProjectAcceptanceService acceptance,
        ILogger<CommissioningService> logger)
    {
        _configFactory = configFactory;
        _runtimeFactory = runtimeFactory;
        _cache = cache;
        _bus = bus;
        _options = options;
        _clock = clock;
        _acceptance = acceptance;
        _logger = logger;
    }

    public string Root => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_options.Value.ConfigDbPath))!, "commissioning");
    private string SessionsRoot => Path.Combine(Root, "sessions");
    private string ReportsRoot => Path.Combine(Root, "reports");

    private long Now => _clock.GetUtcNow().ToUnixTimeMilliseconds();

    // ---------------------------------------------------------------------
    // 后台：只读订阅实时总线 + 定时评估/落盘
    // ---------------------------------------------------------------------

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { RestoreActiveSession(); }
        catch (Exception ex) { _logger.LogWarning(ex, "commissioning restore failed"); }

        using var lease = _bus.Subscribe("commissioning", out var reader);
        var readTask = Task.Run(async () =>
        {
            try
            {
                await foreach (var value in reader.ReadAllAsync(stoppingToken))
                {
                    try { Observe(value); }
                    catch (Exception ex) { _logger.LogDebug(ex, "commissioning observe failed"); }
                }
            }
            catch (OperationCanceledException) { }
        }, stoppingToken);

        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(ScanIntervalMs));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try { await OnTickAsync(Now, stoppingToken); }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) { _logger.LogWarning(ex, "commissioning tick failed"); }
            }
        }
        catch (OperationCanceledException) { }
        await Task.WhenAny(readTask, Task.CompletedTask);
    }

    private void RestoreActiveSession()
    {
        if (!Directory.Exists(SessionsRoot)) return;
        foreach (var file in Directory.GetFiles(SessionsRoot, "*.json"))
        {
            try
            {
                var doc = JsonSerializer.Deserialize<CommissioningSessionDocument>(File.ReadAllText(file), Json);
                if (doc is null || doc.Status != "monitoring") continue;
                lock (_sync)
                {
                    _active = doc;
                    _index = CommissioningRuntimeIndex.Build(doc);
                }
            }
            catch (Exception ex) { _logger.LogWarning(ex, "commissioning load failed: {File}", file); }
        }
    }

    /// <summary>实时样本入口：只读消费，不写任何设备。只有监测中的会话且命中已绑定测点才处理。</summary>
    public void Observe(TagValue value)
    {
        lock (_sync)
        {
            var doc = _active;
            var index = _index;
            if (doc is null || index is null || doc.Status != "monitoring") return;
            var hasPoints = index.PointKeysByTag.TryGetValue(value.TagId, out var pointKeys);
            var hasActions = index.ActionSignalsByTag.TryGetValue(value.TagId, out var signalRefs);
            if (!hasPoints && !hasActions) return;

            if (hasPoints && pointKeys is not null)
            {
                foreach (var key in pointKeys)
                    if (index.PointByKey.TryGetValue(key, out var point))
                        CommissioningObservation.ObservePoint(point, value);
            }
            if (hasActions && signalRefs is not null)
            {
                foreach (var signalRef in signalRefs)
                    if (index.ActionByKey.TryGetValue(signalRef.ActionKey, out var action))
                        CommissioningObservation.ObserveActionSignal(doc, action, signalRef.Role, value);
            }
            if (doc.LastSampleTs is null || value.Ts > doc.LastSampleTs) doc.LastSampleTs = value.Ts;
            _dirty = true;
        }
    }

    public async Task OnTickAsync(long now, CancellationToken ct)
    {
        CommissioningSessionDocument? doc;
        lock (_sync) { doc = _active; }
        if (doc is null || doc.Status != "monitoring") return;

        var alarms = await GetAlarmsAsync(doc, ct);
        lock (_sync)
        {
            if (_active is null || _active.Status != "monitoring" || !ReferenceEquals(_active, doc)) return;
            CommissioningEvaluator.Evaluate(doc, alarms, now);
            if (_dirty && now - _lastFlushTs >= FlushIntervalMs)
            {
                doc.UpdatedTs = now;
                SaveSessionUnsafe(doc);
                _lastFlushTs = now;
                _dirty = false;
            }
        }
    }

    // ---------------------------------------------------------------------
    // 会话管理
    // ---------------------------------------------------------------------

    public Task<List<CommissioningSessionSummary>> ListSessionsAsync(CancellationToken ct)
    {
        var list = new List<CommissioningSessionSummary>();
        if (Directory.Exists(SessionsRoot))
        {
            foreach (var file in Directory.GetFiles(SessionsRoot, "*.json"))
            {
                try
                {
                    var doc = JsonSerializer.Deserialize<CommissioningSessionDocument>(File.ReadAllText(file), Json);
                    if (doc is not null) list.Add(BuildSummary(doc));
                }
                catch (Exception ex) { _logger.LogWarning(ex, "commissioning list skipped {File}", file); }
            }
        }
        return Task.FromResult(list.OrderByDescending(s => s.UpdatedTs).ToList());
    }

    public async Task<CommissioningSessionSummary> CreateSessionAsync(CommissioningSessionCreateRequest request, string user, CancellationToken ct)
    {
        var name = (request.Name ?? "").Trim();
        if (name.Length == 0 || name.Length > 80) throw new ArgumentException(CommissioningText.T("error.session-name"));
        var now = Now;
        var thresholds = request.Thresholds?.Clone() ?? new CommissioningThresholds();
        thresholds.Normalize();
        var doc = new CommissioningSessionDocument
        {
            Id = NewSessionId(),
            Name = name,
            Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim(),
            Status = "draft",
            CreatedBy = user,
            CreatedTs = now,
            UpdatedBy = user,
            UpdatedTs = now,
            Thresholds = thresholds,
            ConfigVersion = await ReadConfigVersionAsync(ct),
            ProductVersion = ProductVersion.Current,
            ReadOnlyCollection = true
        };
        lock (_sync) { SaveSessionUnsafe(doc); }
        return BuildSummary(doc);
    }

    public async Task<CommissioningSessionDocument> GetSessionAsync(string id, CancellationToken ct)
    {
        await Task.CompletedTask;
        lock (_sync)
        {
            var doc = GetSessionUnsafe(id);
            if (doc is null) throw new KeyNotFoundException(CommissioningText.T("error.session-not-found", CommissioningText.Args(("id", id))));
            // 返回快照副本，避免后台采样线程在序列化期间修改同一对象。
            return JsonSerializer.Deserialize<CommissioningSessionDocument>(JsonSerializer.Serialize(doc, Json), Json)!;
        }
    }

    public async Task<CommissioningSessionDetail> GetDetailAsync(string id, CancellationToken ct)
    {
        await Task.CompletedTask;
        lock (_sync)
        {
            var doc = GetSessionUnsafe(id);
            if (doc is null) throw new KeyNotFoundException(CommissioningText.T("error.session-not-found", CommissioningText.Args(("id", id))));
            var detail = new CommissioningSessionDetail
            {
                Summary = BuildSummary(doc),
                Imports = doc.Imports.ToList(),
                Stations = doc.Stations.ToList(),
                Actions = doc.Actions.ToList(),
                Points = doc.Points.ToList(),
                Tasks = doc.Tasks.ToList(),
                Issues = doc.Issues.ToList(),
                Bottleneck = CommissioningEvaluator.BuildBottleneck(doc)
            };
            detail.Acceptance = BuildAcceptanceViewUnsafe(doc);
            // 深拷贝：释放锁后再序列化也不会与采样线程竞争。
            return JsonSerializer.Deserialize<CommissioningSessionDetail>(JsonSerializer.Serialize(detail, Json), Json)!;
        }
    }

    public async Task<CommissioningSessionSummary> GetSummaryAsync(string id, CancellationToken ct)
    {
        await Task.CompletedTask;
        lock (_sync)
        {
            var doc = GetSessionUnsafe(id);
            if (doc is null) throw new KeyNotFoundException(CommissioningText.T("error.session-not-found", CommissioningText.Args(("id", id))));
            return BuildSummary(doc);
        }
    }

    private string NewSessionId()
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var id = $"CM-{DateTimeOffset.FromUnixTimeMilliseconds(Now):yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6]}";
            if (!File.Exists(SessionPath(id))) return id;
        }
        return $"CM-{Guid.NewGuid():N}"[..24];
    }

    // ---------------------------------------------------------------------
    // 导入（PLC 变量表 / IO 清单 / 动作清单 / 节拍要求）
    // ---------------------------------------------------------------------

    public async Task<CommissioningParsedImport> PreviewImportAsync(string id, CommissioningImportRequest request, CancellationToken ct)
    {
        var kind = NormalizeKind(request.Kind);
        var context = await PrepareImportAsync(id, ct);
        var content = DecodeAndCheck(request);
        var table = CommissioningImportParser.ReadTable(content, request.FileName);
        return CommissioningImportParser.Parse(kind, table, context);
    }

    public async Task<CommissioningImportResult> ImportAsync(string id, CommissioningImportRequest request, string user, CancellationToken ct)
    {
        var kind = NormalizeKind(request.Kind);
        var context = await PrepareImportAsync(id, ct);
        var content = DecodeAndCheck(request);
        var table = CommissioningImportParser.ReadTable(content, request.FileName);
        var parsed = CommissioningImportParser.Parse(kind, table, context);
        var now = Now;
        var batch = new CommissioningImportBatch
        {
            Id = $"IMP-{now.ToString(CultureInfo.InvariantCulture)}-{Guid.NewGuid().ToString("N")[..4]}",
            Kind = kind,
            FileName = string.IsNullOrWhiteSpace(request.FileName) ? kind + ".csv" : request.FileName!.Trim(),
            ImportedBy = user,
            ImportedTs = now,
            RowCount = parsed.RowCount,
            AcceptedCount = parsed.AcceptedCount,
            RejectedCount = parsed.RejectedCount,
            Sha256 = CommissioningImportParser.Sha256Hex(content),
            Errors = parsed.Errors.Take(MaxStoredRowErrors).ToList()
        };

        lock (_sync)
        {
            var doc = GetSessionUnsafe(id) ?? throw new KeyNotFoundException(CommissioningText.T("error.session-not-found", CommissioningText.Args(("id", id))));
            ApplyImportUnsafe(doc, kind, parsed, batch, user, now);
            if (ReferenceEquals(doc, _active)) _index = CommissioningRuntimeIndex.Build(doc);
            SaveSessionUnsafe(doc);
        }

        var alarms = await BuildAlarmsForSessionAsync(id, ct);
        CommissioningImportResult result;
        lock (_sync)
        {
            var doc = GetSessionUnsafe(id)!;
            CommissioningEvaluator.Evaluate(doc, alarms, now);
            SaveSessionUnsafe(doc);
            result = new CommissioningImportResult
            {
                Batch = batch,
                TasksGenerated = doc.Tasks.Count,
                PointsTotal = doc.Points.Count,
                PointsMapped = doc.Points.Count(p => p.MappingStatus == "mapped"),
                PointsUnmapped = doc.Points.Count(p => p.MappingStatus != "mapped"),
                ActionsTotal = doc.Actions.Count,
                ActionsBlocked = doc.Actions.Count(a => a.UnresolvedSignals.Count > 0 || a.MissingParams.Count > 0),
                StationsTotal = doc.Stations.Count,
                IssuesOpen = doc.Issues.Count(i => CommissioningIssueStatus.IsActive(i.Status)),
                IssuesTotal = doc.Issues.Count
            };
        }
        return result;
    }

    private static string NormalizeKind(string? kind)
    {
        var k = (kind ?? "").Trim().ToLowerInvariant();
        if (!CommissioningImportKinds.IsKnown(k)) throw new ArgumentException(CommissioningText.T("import.unsupported", CommissioningText.Args(("kind", kind ?? ""))));
        return k;
    }

    private static byte[] DecodeAndCheck(CommissioningImportRequest request)
    {
        var content = CommissioningImportParser.DecodeContent(request.Text, request.ContentBase64, request.FileName);
        if (content.Length > MaxImportBytes)
            throw new ArgumentException(CommissioningText.T("error.import-too-large", CommissioningText.Args(("max", MaxImportBytes.ToString(CultureInfo.InvariantCulture)))));
        return content;
    }

    private async Task<CommissioningImportContext> PrepareImportAsync(string id, CancellationToken ct)
    {
        CommissioningThresholds thresholds;
        lock (_sync)
        {
            var doc = GetSessionUnsafe(id) ?? throw new KeyNotFoundException(CommissioningText.T("error.session-not-found", CommissioningText.Args(("id", id))));
            thresholds = doc.Thresholds.Clone();
            thresholds.Normalize();
        }
        return await BuildImportContextAsync(thresholds, ct);
    }

    private async Task<CommissioningImportContext> BuildImportContextAsync(CommissioningThresholds thresholds, CancellationToken ct)
    {
        await using var db = await _configFactory.CreateDbContextAsync(ct);
        var tags = await db.Tags.AsNoTracking().Select(t => new { t.Id, t.Name }).ToListAsync(ct);
        var byId = new Dictionary<int, string>();
        var byName = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        foreach (var tag in tags)
        {
            byId[tag.Id] = tag.Name;
            if (!byName.TryGetValue(tag.Name, out var ids)) byName[tag.Name] = ids = [];
            ids.Add(tag.Id);
        }
        return new CommissioningImportContext
        {
            TagNamesById = byId,
            TagIdsByName = byName,
            DefaultActionTimeoutMs = thresholds.DefaultActionTimeoutMs,
            DefaultWaitMs = thresholds.DefaultWaitMs
        };
    }

    private static void ApplyImportUnsafe(CommissioningSessionDocument doc, string kind, CommissioningParsedImport parsed, CommissioningImportBatch batch, string user, long now)
    {
        switch (kind)
        {
            case CommissioningImportKinds.Io:
            case CommissioningImportKinds.Plc:
            {
                var old = doc.Points.Where(p => p.Source == kind).ToDictionary(p => p.Key, StringComparer.Ordinal);
                var usedKeys = doc.Points.Where(p => p.Source != kind).Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
                foreach (var point in parsed.Points)
                {
                    if (usedKeys.Contains(point.Key)) point.Key = $"{kind}:{point.Code}";
                    usedKeys.Add(point.Key);
                    if (old.TryGetValue(point.Key, out var prev) && prev.TagId == point.TagId)
                    {
                        var key = point.Key; var code = point.Code; var name = point.Name; var source = point.Source;
                        // 同一点位重新导入：保留采集计数与人工确认（任务合并时会保留人工确认）。
                        var keepTagId = point.TagId; var keepTagName = point.TagName; var keepMapping = point.MappingStatus; var keepMappingMsg = point.MappingMessage;
                        CopyObservation(prev, point);
                        point.Key = key; point.Code = code; point.Name = name; point.Source = source;
                        point.TagId = keepTagId; point.TagName = keepTagName; point.MappingStatus = keepMapping; point.MappingMessage = keepMappingMsg;
                    }
                }
                doc.Points.RemoveAll(p => p.Source == kind);
                doc.Points.AddRange(parsed.Points);
                break;
            }
            case CommissioningImportKinds.Actions:
            {
                doc.Actions = parsed.Actions;
                var live = doc.Actions.Select(a => a.Key).ToHashSet(StringComparer.Ordinal);
                foreach (var key in doc.Runtime.Actions.Keys.Where(k => !live.Contains(k)).ToList()) doc.Runtime.Actions.Remove(key);
                doc.Stations.RemoveAll(s => s.Source == "action");
                foreach (var station in doc.Actions.Select(a => a.Station).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.Ordinal))
                {
                    if (!doc.Stations.Any(s => s.Name == station))
                        doc.Stations.Add(new CommissioningStationRecord { Name = station, TaktTargetMs = 0, Source = "action" });
                }
                break;
            }
            case CommissioningImportKinds.Takt:
            {
                var actionStations = doc.Actions.Select(a => a.Station).Where(s => !string.IsNullOrWhiteSpace(s)).ToHashSet(StringComparer.Ordinal);
                doc.Stations.RemoveAll(s => s.Source == CommissioningImportKinds.Takt && !actionStations.Contains(s.Name) &&
                                            !parsed.Stations.Any(p => p.Name == s.Name));
                foreach (var station in parsed.Stations)
                {
                    var existing = doc.Stations.FirstOrDefault(s => s.Name == station.Name);
                    if (existing is not null)
                    {
                        existing.TaktTargetMs = station.TaktTargetMs;
                        existing.MaxWaitMs = station.MaxWaitMs;
                        existing.Source = CommissioningImportKinds.Takt;
                        existing.Note = station.Note;
                    }
                    else doc.Stations.Add(station);
                }
                break;
            }
        }
        doc.Imports.Add(batch);
        if (doc.Imports.Count > 30) doc.Imports = doc.Imports.Skip(doc.Imports.Count - 30).ToList();
        CommissioningTaskBuilder.MergeInto(doc);
        doc.UpdatedBy = user;
        doc.UpdatedTs = now;
        doc.Revision++;
    }

    private static void CopyObservation(CommissioningPointRecord from, CommissioningPointRecord to)
    {
        to.HasBaseline = from.HasBaseline;
        to.TotalSamples = from.TotalSamples;
        to.ValidChangeCount = from.ValidChangeCount;
        to.RisingCount = from.RisingCount;
        to.FallingCount = from.FallingCount;
        to.BadQualitySamples = from.BadQualitySamples;
        to.SimulatedSamples = from.SimulatedSamples;
        to.AbnormalSamples = from.AbnormalSamples;
        to.OutOfOrderSamples = from.OutOfOrderSamples;
        to.LastValue = from.LastValue;
        to.LastText = from.LastText;
        to.LastQuality = from.LastQuality;
        to.LastValueTs = from.LastValueTs;
        to.FirstSampleTs = from.FirstSampleTs;
        to.LastSampleTs = from.LastSampleTs;
        to.FirstChangeTs = from.FirstChangeTs;
        to.LastChangeTs = from.LastChangeTs;
        to.RecentEdges = from.RecentEdges.Select(e => new CommissioningEdgeRecord { Ts = e.Ts, On = e.On }).ToList();
    }

    // ---------------------------------------------------------------------
    // 监测启停 / 评估 / 人工确认 / 映射修复
    // ---------------------------------------------------------------------

    public async Task<CommissioningSessionSummary> EvaluateNowAsync(string id, CancellationToken ct)
    {
        var alarms = await BuildAlarmsForSessionAsync(id, ct);
        var now = Now;
        lock (_sync)
        {
            var doc = GetSessionUnsafe(id) ?? throw new KeyNotFoundException(CommissioningText.T("error.session-not-found", CommissioningText.Args(("id", id))));
            CommissioningEvaluator.Evaluate(doc, alarms, now);
            SaveSessionUnsafe(doc);
            return BuildSummary(doc);
        }
    }

    public async Task<CommissioningSessionSummary> StartMonitoringAsync(string id, string user, CancellationToken ct)
    {
        var now = Now;
        CommissioningAlarmSnapshot? alarms = null;
        var seed = new List<TagValue>();
        lock (_sync)
        {
            var doc = GetSessionUnsafe(id) ?? throw new KeyNotFoundException(CommissioningText.T("error.session-not-found", CommissioningText.Args(("id", id))));
            if (doc.Points.Count == 0 && doc.Actions.Count == 0)
                throw new ArgumentException(CommissioningText.T("error.no-checklist"));
            if (_active is not null && !ReferenceEquals(_active, doc))
            {
                _active.Status = "stopped";
                _active.MonitoringStoppedTs = now;
                _active.UpdatedTs = now;
                SaveSessionUnsafe(_active);
            }
            doc.Status = "monitoring";
            doc.MonitoringStartedTs = now;
            doc.MonitoringStoppedTs = null;
            doc.UpdatedBy = user;
            doc.UpdatedTs = now;
            _active = doc;
            _index = CommissioningRuntimeIndex.Build(doc);
            // 用实时缓存建立基线（首个样本只作基线，不计为变化）。
            var tagIds = _index.PointKeysByTag.Keys.Concat(_index.ActionSignalsByTag.Keys).Distinct().ToList();
            foreach (var value in _cache.GetMany(tagIds)) seed.Add(value);
            _dirty = true;
            _lastFlushTs = now;
        }
        foreach (var value in seed) Observe(value);
        alarms = await BuildAlarmsForSessionAsync(id, ct);
        lock (_sync)
        {
            var doc = GetSessionUnsafe(id);
            if (doc is null) throw new KeyNotFoundException(CommissioningText.T("error.session-not-found", CommissioningText.Args(("id", id))));
            CommissioningEvaluator.Evaluate(doc, alarms, now);
            SaveSessionUnsafe(doc);
            return BuildSummary(doc);
        }
    }

    public async Task<CommissioningSessionSummary> StopMonitoringAsync(string id, string user, CancellationToken ct)
    {
        var now = Now;
        var alarms = await BuildAlarmsForSessionAsync(id, ct);
        lock (_sync)
        {
            var doc = GetSessionUnsafe(id) ?? throw new KeyNotFoundException(CommissioningText.T("error.session-not-found", CommissioningText.Args(("id", id))));
            CommissioningEvaluator.Evaluate(doc, alarms, now);
            doc.Status = "stopped";
            doc.MonitoringStoppedTs = now;
            doc.UpdatedBy = user;
            doc.UpdatedTs = now;
            if (ReferenceEquals(_active, doc)) { _active = null; _index = null; }
            SaveSessionUnsafe(doc);
            _dirty = false;
            return BuildSummary(doc);
        }
    }

    public async Task<CommissioningSessionSummary> ConfirmTaskAsync(string id, string taskKey, CommissioningTaskConfirmRequest request, string user, CancellationToken ct)
    {
        var result = (request.Result ?? "").Trim().ToLowerInvariant();
        if (result is not ("pass" or "fail" or "waive" or "clear"))
            throw new ArgumentException(CommissioningText.T("error.confirm-result"));
        var note = (request.Note ?? "").Trim();
        if (result != "clear" && note.Length == 0) throw new ArgumentException(CommissioningText.T("error.confirm-note"));
        var alarms = await BuildAlarmsForSessionAsync(id, ct);
        var now = Now;
        lock (_sync)
        {
            var doc = GetSessionUnsafe(id) ?? throw new KeyNotFoundException(CommissioningText.T("error.session-not-found", CommissioningText.Args(("id", id))));
            var task = doc.Tasks.FirstOrDefault(t => t.Key == taskKey)
                       ?? throw new KeyNotFoundException(CommissioningText.T("error.task-not-found", CommissioningText.Args(("key", taskKey))));
            task.Manual = result == "clear" ? null : new CommissioningManualRecord { Result = result, Note = note, By = user, Ts = now };
            doc.UpdatedBy = user;
            doc.UpdatedTs = now;
            CommissioningEvaluator.Evaluate(doc, alarms, now);
            SaveSessionUnsafe(doc);
            return BuildSummary(doc);
        }
    }

    public async Task<CommissioningSessionSummary> RemapPointAsync(string id, string pointKey, int? tagId, string user, CancellationToken ct)
    {
        string? tagName = null;
        if (tagId is int tid)
        {
            await using var db = await _configFactory.CreateDbContextAsync(ct);
            tagName = await db.Tags.AsNoTracking().Where(t => t.Id == tid).Select(t => t.Name).FirstOrDefaultAsync(ct);
            if (tagName is null) throw new KeyNotFoundException(CommissioningText.T("error.tag-not-found", CommissioningText.Args(("tagId", tid.ToString(CultureInfo.InvariantCulture)))));
        }
        var now = Now;
        lock (_sync)
        {
            var doc = GetSessionUnsafe(id) ?? throw new KeyNotFoundException(CommissioningText.T("error.session-not-found", CommissioningText.Args(("id", id))));
            var point = doc.Points.FirstOrDefault(p => p.Key == pointKey)
                        ?? throw new KeyNotFoundException(CommissioningText.T("error.point-not-found", CommissioningText.Args(("key", pointKey))));
            point.TagId = tagId;
            point.TagName = tagName ?? "";
            point.MappingStatus = tagId is null ? "unmapped" : "mapped";
            point.MappingMessage = tagId is null ? CommissioningText.T("io.unmapped") : null;
            point.ResetObservation(now);
            var task = doc.Tasks.FirstOrDefault(t => t.Key == $"io:{point.Key}");
            if (task is not null)
            {
                task.Findings = [];
                task.Manual = null;
                task.EvidenceSinceTs = now;
            }
            doc.UpdatedBy = user;
            doc.UpdatedTs = now;
            doc.Revision++;
            if (ReferenceEquals(doc, _active)) _index = CommissioningRuntimeIndex.Build(doc);
            SaveSessionUnsafe(doc);
        }
        var alarms = await BuildAlarmsForSessionAsync(id, ct);
        lock (_sync)
        {
            var doc = GetSessionUnsafe(id)!;
            CommissioningEvaluator.Evaluate(doc, alarms, now);
            SaveSessionUnsafe(doc);
            return BuildSummary(doc);
        }
    }

    // ---------------------------------------------------------------------
    // 问题清单：整改 → 复验（重置观察窗口）→ 通过/重开
    // ---------------------------------------------------------------------

    public Task<CommissioningIssueRecord> RectifyIssueAsync(string id, string issueId, string note, string user, CancellationToken ct)
    {
        var text = (note ?? "").Trim();
        if (text.Length == 0) throw new ArgumentException(CommissioningText.T("error.issue-note"));
        var now = Now;
        lock (_sync)
        {
            var doc = GetSessionUnsafe(id) ?? throw new KeyNotFoundException(CommissioningText.T("error.session-not-found", CommissioningText.Args(("id", id))));
            var issue = doc.Issues.FirstOrDefault(i => i.Id == issueId)
                        ?? throw new KeyNotFoundException(CommissioningText.T("error.issue-not-found", CommissioningText.Args(("id", issueId))));
            if (issue.Status is not (CommissioningIssueStatus.Open or CommissioningIssueStatus.Reopened))
                throw new ArgumentException(CommissioningText.T("error.issue-state", CommissioningText.Args(("status", CommissioningText.IssueStatusText(issue.Status)))));
            issue.Status = CommissioningIssueStatus.Rectified;
            issue.RectifiedTs = now;
            issue.RectifiedBy = user;
            issue.RectificationNote = text;
            issue.UpdatedTs = now;
            doc.UpdatedBy = user;
            doc.UpdatedTs = now;
            SaveSessionUnsafe(doc);
            return Task.FromResult(issue);
        }
    }

    public async Task<CommissioningIssueRecord> VerifyIssueAsync(string id, string issueId, CommissioningIssueVerifyRequest request, string user, CancellationToken ct)
    {
        var alarms = await BuildAlarmsForSessionAsync(id, ct);
        var now = Now;
        var note = (request.Note ?? "").Trim();
        var reset = request.ResetObservation ?? true;
        lock (_sync)
        {
            var doc = GetSessionUnsafe(id) ?? throw new KeyNotFoundException(CommissioningText.T("error.session-not-found", CommissioningText.Args(("id", id))));
            var issue = doc.Issues.FirstOrDefault(i => i.Id == issueId)
                        ?? throw new KeyNotFoundException(CommissioningText.T("error.issue-not-found", CommissioningText.Args(("id", issueId))));
            if (issue.Status == CommissioningIssueStatus.Closed || issue.Status == CommissioningIssueStatus.Verified)
                throw new ArgumentException(CommissioningText.T("error.issue-state", CommissioningText.Args(("status", CommissioningText.IssueStatusText(issue.Status)))));
            var task = doc.Tasks.FirstOrDefault(t => t.Key == issue.TaskKey);
            if (reset && task is not null) ResetTaskEvidenceUnsafe(doc, task, now);
            if (task is not null) task.Findings.Clear();
            CommissioningEvaluator.Evaluate(doc, alarms, now);

            string result;
            if (task is null) result = "failed";
            else if (task.Manual?.Result == "pass") result = "passed";
            else if (task.Findings.Any(f => f.Code == issue.Code && f.Severity != CommissioningSeverity.Info)) result = "failed";
            else if (task.AutoStatus == CommissioningTaskStatus.Passed) result = "passed";
            else result = "pending";

            issue.RecheckAttempts++;
            issue.Verifications.Add(new CommissioningVerificationRecord
            {
                AttemptNo = issue.RecheckAttempts,
                Ts = now,
                By = user,
                Result = result,
                Note = note,
                TaskStatus = task?.Status ?? "",
                ResetObservation = reset,
                RemainingFindings = task?.Findings.Count(f => f.Severity != CommissioningSeverity.Info) ?? 0
            });
            issue.UpdatedTs = now;
            switch (result)
            {
                case "passed":
                    issue.Status = CommissioningIssueStatus.Verified;
                    issue.VerifiedTs = now;
                    issue.VerifiedBy = user;
                    issue.VerificationNote = note;
                    break;
                case "failed":
                    issue.Status = CommissioningIssueStatus.Reopened;
                    issue.ReopenedTs = now;
                    break;
                default:
                    if (issue.Status == CommissioningIssueStatus.Open) issue.Status = CommissioningIssueStatus.Rectified;
                    else if (issue.Status == CommissioningIssueStatus.Rectified && issue.RectifiedTs is null) issue.RectifiedTs = now;
                    break;
            }
            doc.UpdatedBy = user;
            doc.UpdatedTs = now;
            SaveSessionUnsafe(doc);
            return issue;
        }
    }

    public Task<CommissioningIssueRecord> CloseIssueAsync(string id, string issueId, string note, string user, CancellationToken ct)
    {
        var text = (note ?? "").Trim();
        if (text.Length == 0) throw new ArgumentException(CommissioningText.T("error.issue-note"));
        var now = Now;
        lock (_sync)
        {
            var doc = GetSessionUnsafe(id) ?? throw new KeyNotFoundException(CommissioningText.T("error.session-not-found", CommissioningText.Args(("id", id))));
            var issue = doc.Issues.FirstOrDefault(i => i.Id == issueId)
                        ?? throw new KeyNotFoundException(CommissioningText.T("error.issue-not-found", CommissioningText.Args(("id", issueId))));
            if (issue.Status != CommissioningIssueStatus.Verified)
                throw new ArgumentException(CommissioningText.T("error.issue-state", CommissioningText.Args(("status", CommissioningText.IssueStatusText(issue.Status)))));
            issue.Status = CommissioningIssueStatus.Closed;
            issue.ClosedTs = now;
            issue.ClosedBy = user;
            issue.VerificationNote = string.IsNullOrEmpty(issue.VerificationNote) ? text : issue.VerificationNote + "；" + text;
            issue.UpdatedTs = now;
            doc.UpdatedBy = user;
            doc.UpdatedTs = now;
            SaveSessionUnsafe(doc);
            return Task.FromResult(issue);
        }
    }

    private static void ResetTaskEvidenceUnsafe(CommissioningSessionDocument doc, CommissioningTaskRecord task, long now)
    {
        task.EvidenceSinceTs = now;
        task.Findings.Clear();
        switch (task.TargetType)
        {
            case "point":
            {
                var point = doc.Points.FirstOrDefault(p => p.Key == task.TargetId);
                point?.ResetObservation(now);
                break;
            }
            case "action":
            {
                var action = doc.Actions.FirstOrDefault(a => a.Key == task.TargetId);
                if (action is not null)
                {
                    doc.Runtime.Actions[action.Key] = new CommissioningActionState();
                    if (!string.IsNullOrWhiteSpace(action.Station)) doc.Runtime.Stations.Remove(action.Station);
                }
                break;
            }
            case "station":
            {
                doc.Runtime.Stations.Remove(task.TargetId);
                foreach (var action in doc.Actions.Where(a => string.Equals(a.Station, task.TargetId, StringComparison.Ordinal)))
                    doc.Runtime.Actions.Remove(action.Key);
                break;
            }
            case "system":
            {
                doc.Runtime.Stations.Clear();
                break;
            }
        }
    }

    // ---------------------------------------------------------------------
    // 调试报告
    // ---------------------------------------------------------------------

    public async Task<CommissioningReport> GenerateReportAsync(string id, string user, CancellationToken ct)
    {
        var alarms = await BuildAlarmsForSessionAsync(id, ct);
        var now = Now;
        lock (_sync)
        {
            var doc = GetSessionUnsafe(id) ?? throw new KeyNotFoundException(CommissioningText.T("error.session-not-found", CommissioningText.Args(("id", id))));
            CommissioningEvaluator.Evaluate(doc, alarms, now);
            var report = BuildReport(doc, now, user);
            SaveReportUnsafe(report);
            doc.LastReportId = report.Id;
            doc.UpdatedBy = user;
            doc.UpdatedTs = now;
            SaveSessionUnsafe(doc);
            return report;
        }
    }

    public Task<CommissioningReport?> GetReportAsync(string reportId, CancellationToken ct)
    {
        if (!IsSafeId(reportId)) return Task.FromResult<CommissioningReport?>(null);
        if (!Directory.Exists(ReportsRoot)) return Task.FromResult<CommissioningReport?>(null);
        foreach (var dir in Directory.GetDirectories(ReportsRoot))
        {
            var path = Path.Combine(dir, reportId + ".json");
            if (!File.Exists(path)) continue;
            try
            {
                return Task.FromResult<CommissioningReport?>(JsonSerializer.Deserialize<CommissioningReport>(File.ReadAllText(path), Json));
            }
            catch (Exception ex) { _logger.LogWarning(ex, "commissioning report load failed {Path}", path); }
        }
        return Task.FromResult<CommissioningReport?>(null);
    }

    public Task<List<CommissioningReportSummary>> ListReportsAsync(string? sessionId, CancellationToken ct)
    {
        var list = new List<CommissioningReportSummary>();
        if (Directory.Exists(ReportsRoot))
        {
            var dirs = sessionId is null ? Directory.GetDirectories(ReportsRoot) : [Path.Combine(ReportsRoot, sessionId)];
            foreach (var dir in dirs.Where(Directory.Exists))
            {
                foreach (var file in Directory.GetFiles(dir, "*.summary.json"))
                {
                    try
                    {
                        var summary = JsonSerializer.Deserialize<CommissioningReportSummary>(File.ReadAllText(file), Json);
                        if (summary is not null) list.Add(summary);
                    }
                    catch (Exception ex) { _logger.LogWarning(ex, "commissioning report summary skipped {File}", file); }
                }
            }
        }
        return Task.FromResult(list.OrderByDescending(r => r.GeneratedTs).ToList());
    }

    private CommissioningReport BuildReport(CommissioningSessionDocument doc, long now, string user)
    {
        var report = new CommissioningReport
        {
            Id = $"CR-{DateTimeOffset.FromUnixTimeMilliseconds(now):yyyyMMddHHmmss}-{Guid.NewGuid().ToString("N")[..4]}",
            SessionId = doc.Id,
            SessionName = doc.Name,
            Note = doc.Note,
            ProjectName = _options.Value.SiteName,
            GeneratedTs = now,
            GeneratedBy = user,
            ProductVersion = doc.ProductVersion,
            ConfigVersion = doc.ConfigVersion,
            SessionStatus = doc.Status,
            MonitoringStartedTs = doc.MonitoringStartedTs,
            MonitoringStoppedTs = doc.MonitoringStoppedTs,
            LastSampleTs = doc.LastSampleTs,
            ReadOnlyCollection = true,
            TaskCounts = CountTasks(doc.Tasks),
            Points = new CommissioningPointSummary
            {
                Total = doc.Points.Count,
                Mapped = doc.Points.Count(p => p.TagId is not null && p.MappingStatus == "mapped"),
                Unmapped = doc.Points.Count(p => p.TagId is null || p.MappingStatus != "mapped"),
                Verified = doc.Points.Count(p => p.Verification == CommissioningPointVerification.Verified),
                Unverified = doc.Points.Count(p => p.Verification == CommissioningPointVerification.Unverified),
                ManuallyConfirmed = doc.Points.Count(p => p.Verification == CommissioningPointVerification.ManuallyConfirmed),
                ValidChanges = doc.Points.Sum(p => (long)p.ValidChangeCount),
                TotalSamples = doc.Points.Sum(p => (long)p.TotalSamples),
                BadQualitySamples = doc.Points.Sum(p => (long)p.BadQualitySamples),
                SimulatedSamples = doc.Points.Sum(p => (long)p.SimulatedSamples),
                AbnormalSamples = doc.Points.Sum(p => (long)p.AbnormalSamples)
            },
            IssueSummary = BuildIssueSummary(doc.Issues),
            Bottleneck = CommissioningEvaluator.BuildBottleneck(doc),
            Acceptance = doc.Acceptance,
            Imports = doc.Imports.ToList(),
            Stations = doc.Stations.ToList(),
            PointChecklist = doc.Points.ToList(),
            Issues = doc.Issues.ToList()
        };

        foreach (var category in CommissioningCategories.All)
        {
            var tasks = doc.Tasks.Where(t => t.Category == category).ToList();
            report.Categories.Add(new CommissioningCategoryView
            {
                Key = category,
                Name = CommissioningText.CategoryName(category),
                Description = CommissioningText.CategoryDescription(category),
                Counts = CountTasks(tasks),
                Tasks = tasks
            });
        }

        var activeErrorIssues = doc.Issues.Count(i => CommissioningIssueStatus.IsActive(i.Status) && i.Severity == CommissioningSeverity.Error);
        var activeIssues = doc.Issues.Count(i => CommissioningIssueStatus.IsActive(i.Status));
        var counts = report.TaskCounts;
        report.Result = counts.Total == 0 ? "in-progress"
            : counts.Failed > 0 || activeErrorIssues > 0 ? "fail"
            : counts.Passed == counts.Total && activeIssues == 0 ? "pass"
            : "warning";
        report.ResultText = CommissioningText.T("report.result." + report.Result);
        report.ContentHash = ComputeReportHash(report);
        return report;
    }

    private static string ComputeReportHash(CommissioningReport report)
    {
        var previous = report.ContentHash;
        report.ContentHash = "";
        try
        {
            var json = JsonSerializer.Serialize(report, Json);
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
        }
        finally { report.ContentHash = previous; }
    }

    private static CommissioningTaskCounts CountTasks(IEnumerable<CommissioningTaskRecord> tasks)
    {
        var counts = new CommissioningTaskCounts();
        foreach (var task in tasks)
        {
            counts.Total++;
            switch (task.Status)
            {
                case CommissioningTaskStatus.Passed: counts.Passed++; break;
                case CommissioningTaskStatus.Failed: counts.Failed++; break;
                case CommissioningTaskStatus.Warning: counts.Warning++; break;
                case CommissioningTaskStatus.Unverified: counts.Unverified++; break;
                case CommissioningTaskStatus.Pending: counts.Pending++; break;
                case CommissioningTaskStatus.Blocked: counts.Blocked++; break;
                case CommissioningTaskStatus.Waived: counts.Waived++; break;
            }
            if (task.Manual is not null) counts.ManuallyConfirmed++;
            foreach (var finding in task.Findings)
            {
                if (finding.Severity == CommissioningSeverity.Error) counts.ErrorFindings.Add(finding);
                else if (finding.Severity == CommissioningSeverity.Warning) counts.WarningFindings.Add(finding);
            }
        }
        return counts;
    }

    private static CommissioningIssueSummary BuildIssueSummary(IEnumerable<CommissioningIssueRecord> issues)
    {
        var summary = new CommissioningIssueSummary();
        foreach (var issue in issues)
        {
            summary.Total++;
            switch (issue.Status)
            {
                case CommissioningIssueStatus.Open: summary.Open++; break;
                case CommissioningIssueStatus.Rectified: summary.Rectified++; break;
                case CommissioningIssueStatus.Verified: summary.Verified++; break;
                case CommissioningIssueStatus.Reopened: summary.Reopened++; break;
                case CommissioningIssueStatus.Closed: summary.Closed++; break;
            }
            if (issue.Severity == CommissioningSeverity.Error) summary.Errors++; else summary.Warnings++;
        }
        return summary;
    }

    private void SaveReportUnsafe(CommissioningReport report)
    {
        var dir = Path.Combine(ReportsRoot, report.SessionId);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, report.Id + ".json");
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(report, Json), Encoding.UTF8);
        File.Move(tmp, path, true);
        var summary = new CommissioningReportSummary
        {
            Id = report.Id, SessionId = report.SessionId, SessionName = report.SessionName,
            GeneratedTs = report.GeneratedTs, GeneratedBy = report.GeneratedBy,
            Result = report.Result, ResultText = report.ResultText,
            TotalTasks = report.TaskCounts.Total, Passed = report.TaskCounts.Passed, Failed = report.TaskCounts.Failed,
            Warning = report.TaskCounts.Warning, Unverified = report.TaskCounts.Unverified,
            PointsTotal = report.Points.Total, PointsVerified = report.Points.Verified, PointsUnverified = report.Points.Unverified + report.Points.Unmapped,
            IssuesActive = report.IssueSummary.Active, IssuesVerified = report.IssueSummary.Verified,
            ContentHash = report.ContentHash, Acceptance = report.Acceptance
        };
        var summaryPath = Path.Combine(dir, report.Id + ".summary.json");
        File.WriteAllText(summaryPath, JsonSerializer.Serialize(summary, Json), Encoding.UTF8);
        // 控制报告保留数量，避免目录无限增长。
        var reports = Directory.GetFiles(dir, "CR-*.json").Where(f => !f.EndsWith(".summary.json", StringComparison.Ordinal)).OrderByDescending(File.GetLastWriteTimeUtc).Skip(50).ToList();
        foreach (var old in reports)
        {
            try
            {
                File.Delete(old);
                var s = Path.ChangeExtension(old, ".summary.json");
                if (File.Exists(s)) File.Delete(s);
            }
            catch { /* 清理旧报告失败不影响当前报告 */ }
        }
    }

    // ---------------------------------------------------------------------
    // FAT / SAT 验收关联
    // ---------------------------------------------------------------------

    public async Task<CommissioningAcceptanceLink> LinkAcceptanceAsync(string id, CommissioningAcceptanceLinkRequest request, string user, CancellationToken ct)
    {
        var phase = (request.Phase ?? "").Trim().ToLowerInvariant();
        if (phase is not ("fat" or "sat")) throw new ArgumentException(CommissioningText.T("error.phase"));
        ProjectAcceptanceReport report;
        if (string.IsNullOrWhiteSpace(request.AcceptanceReportId))
        {
            report = await _acceptance.RunAsync(user, ct, phase);
        }
        else
        {
            report = await _acceptance.GetAsync(request.AcceptanceReportId.Trim())
                     ?? throw new KeyNotFoundException(CommissioningText.T("error.acceptance-report-not-found", CommissioningText.Args(("id", request.AcceptanceReportId))));
            var actual = (report.Phase ?? "").Trim().ToLowerInvariant();
            if (actual != phase)
                throw new ArgumentException(CommissioningText.T("error.acceptance-phase-mismatch", CommissioningText.Args(("actual", actual), ("expected", phase))));
        }
        var now = Now;
        lock (_sync)
        {
            var doc = GetSessionUnsafe(id) ?? throw new KeyNotFoundException(CommissioningText.T("error.session-not-found", CommissioningText.Args(("id", id))));
            doc.Acceptance = new CommissioningAcceptanceLink
            {
                Phase = phase,
                AcceptanceReportId = report.Id,
                AcceptanceStatus = report.Summary.Status,
                AcceptanceResultText = report.Summary.ResultText,
                AcceptanceCheckedTs = report.CheckedTs,
                AcceptanceSnapshotHash = report.SnapshotHash ?? "",
                LinkedTs = now,
                LinkedBy = user,
                Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim(),
                OpenIssuesAtLink = doc.Issues.Count(i => CommissioningIssueStatus.IsActive(i.Status))
            };
            doc.UpdatedBy = user;
            doc.UpdatedTs = now;
            SaveSessionUnsafe(doc);
            return doc.Acceptance;
        }
    }

    public async Task<CommissioningAcceptanceView> GetAcceptanceAsync(string id, CancellationToken ct)
    {
        await Task.CompletedTask;
        lock (_sync)
        {
            var doc = GetSessionUnsafe(id) ?? throw new KeyNotFoundException(CommissioningText.T("error.session-not-found", CommissioningText.Args(("id", id))));
            return BuildAcceptanceViewUnsafe(doc);
        }
    }

    private static CommissioningAcceptanceView BuildAcceptanceViewUnsafe(CommissioningSessionDocument doc)
    {
        var active = doc.Issues.Count(i => CommissioningIssueStatus.IsActive(i.Status));
        var errors = doc.Tasks.Sum(t => t.Findings.Count(f => f.Severity == CommissioningSeverity.Error));
        var unverified = doc.Tasks.Count(t => t.Status is CommissioningTaskStatus.Unverified or CommissioningTaskStatus.Pending or CommissioningTaskStatus.Blocked);
        var ready = active == 0 && errors == 0;
        var text = !ready
            ? CommissioningText.T("readiness.blocked", CommissioningText.Args(
                ("active", active.ToString(CultureInfo.InvariantCulture)),
                ("errors", errors.ToString(CultureInfo.InvariantCulture)),
                ("unverified", unverified.ToString(CultureInfo.InvariantCulture))))
            : unverified > 0
                ? CommissioningText.T("readiness.ready-with-warning", CommissioningText.Args(("unverified", unverified.ToString(CultureInfo.InvariantCulture))))
                : CommissioningText.T("readiness.ready");
        return new CommissioningAcceptanceView
        {
            Link = doc.Acceptance,
            Ready = ready,
            ActiveIssues = active,
            ErrorFindings = errors,
            UnverifiedTasks = unverified,
            ReadinessText = text
        };
    }

    // ---------------------------------------------------------------------
    // 报警快照（只读查询）
    // ---------------------------------------------------------------------

    private async Task<CommissioningAlarmSnapshot> BuildAlarmsForSessionAsync(string id, CancellationToken ct)
    {
        CommissioningSessionDocument? snapshot;
        lock (_sync) { snapshot = GetSessionUnsafe(id); }
        if (snapshot is null) throw new KeyNotFoundException(CommissioningText.T("error.session-not-found", CommissioningText.Args(("id", id))));
        return await GetAlarmsAsync(snapshot, ct);
    }

    private async Task<CommissioningAlarmSnapshot> GetAlarmsAsync(CommissioningSessionDocument doc, CancellationToken ct)
    {
        var boundTagIds = CollectBoundTagIds(doc);
        var cacheAllowed = ReferenceEquals(doc, _active);
        if (cacheAllowed && _alarmCache is not null && Now - _alarmCacheTs < AlarmCacheMs) return _alarmCache;

        await using var configDb = await _configFactory.CreateDbContextAsync(ct);
        var tags = await configDb.Tags.AsNoTracking().Select(t => new { t.Id, t.Name }).ToListAsync(ct);
        var knownTagIds = tags.Select(t => t.Id).ToHashSet();
        var tagNames = tags.ToDictionary(t => t.Id, t => t.Name);
        var rules = boundTagIds.Count == 0
            ? []
            : await configDb.AlarmRules.AsNoTracking().Where(r => boundTagIds.Contains(r.TagId))
                .Select(r => new CommissioningAlarmRuleInfo(r.Id, r.TagId, r.Level.ToString(), r.Message, r.Enabled, null)).ToListAsync(ct);
        rules = rules.Select(r => r with { TagName = tagNames.GetValueOrDefault(r.TagId) }).ToList();
        var ruleIds = rules.Select(r => r.RuleId).ToList();

        List<CommissioningAlarmEventInfo> events;
        if (ruleIds.Count == 0)
        {
            events = [];
        }
        else
        {
            await using var runtimeDb = await _runtimeFactory.CreateDbContextAsync(ct);
            events = await runtimeDb.AlarmEvents.AsNoTracking()
                .Where(e => e.RuleId != null && ruleIds.Contains(e.RuleId.Value))
                .OrderByDescending(e => e.StartTs).Take(5000)
                .Select(e => new CommissioningAlarmEventInfo(e.Id, e.RuleId, e.TagId, e.StartTs, e.EndTs, e.AckTs, e.AckUser, e.Message, e.Simulated))
                .ToListAsync(ct);
        }
        var snapshot = new CommissioningAlarmSnapshot { Rules = rules, Events = events, KnownTagIds = knownTagIds, TagNames = tagNames };
        if (cacheAllowed) { _alarmCache = snapshot; _alarmCacheTs = Now; }
        return snapshot;
    }

    private static HashSet<int> CollectBoundTagIds(CommissioningSessionDocument doc)
    {
        var ids = new HashSet<int>();
        foreach (var point in doc.Points) if (point.TagId is int id) ids.Add(id);
        foreach (var action in doc.Actions) foreach (var id in action.AllTagIds()) ids.Add(id);
        return ids;
    }

    private async Task<string> ReadConfigVersionAsync(CancellationToken ct)
    {
        try
        {
            await using var db = await _configFactory.CreateDbContextAsync(ct);
            var latest = await db.ConfigVersions.AsNoTracking().OrderByDescending(v => v.Id).Select(v => v.Id).FirstOrDefaultAsync(ct);
            return latest == 0 ? "未建立" : $"v{latest}";
        }
        catch { return "未建立"; }
    }

    // ---------------------------------------------------------------------
    // 汇总与持久化
    // ---------------------------------------------------------------------

    private static CommissioningSessionSummary BuildSummary(CommissioningSessionDocument doc)
    {
        var counts = CountTasks(doc.Tasks);
        var issueSummary = BuildIssueSummary(doc.Issues);
        var summary = new CommissioningSessionSummary
        {
            Id = doc.Id, Name = doc.Name, Note = doc.Note, Status = doc.Status,
            CreatedBy = doc.CreatedBy, CreatedTs = doc.CreatedTs, UpdatedTs = doc.UpdatedTs, UpdatedBy = doc.UpdatedBy,
            MonitoringStartedTs = doc.MonitoringStartedTs, MonitoringStoppedTs = doc.MonitoringStoppedTs,
            LastEvaluatedTs = doc.LastEvaluatedTs,
            PointsTotal = doc.Points.Count,
            PointsVerified = doc.Points.Count(p => p.Verification == CommissioningPointVerification.Verified),
            PointsUnverified = doc.Points.Count(p => p.Verification == CommissioningPointVerification.Unverified),
            PointsManuallyConfirmed = doc.Points.Count(p => p.Verification == CommissioningPointVerification.ManuallyConfirmed),
            PointsUnmapped = doc.Points.Count(p => p.Verification == CommissioningPointVerification.Unmapped),
            TasksTotal = counts.Total, TasksPassed = counts.Passed, TasksFailed = counts.Failed, TasksWarning = counts.Warning,
            TasksUnverified = counts.Unverified, TasksPending = counts.Pending, TasksBlocked = counts.Blocked, TasksWaived = counts.Waived,
            IssuesTotal = issueSummary.Total, IssuesOpen = issueSummary.Open, IssuesRectified = issueSummary.Rectified,
            IssuesVerified = issueSummary.Verified, IssuesReopened = issueSummary.Reopened, IssuesClosed = issueSummary.Closed,
            Acceptance = doc.Acceptance, LastReportId = doc.LastReportId, ConfigVersion = doc.ConfigVersion,
            ReadOnlyCollection = doc.ReadOnlyCollection, Thresholds = doc.Thresholds
        };
        foreach (var category in CommissioningCategories.All)
            summary.TasksByCategory[category] = doc.Tasks.Count(t => t.Category == category);
        return summary;
    }

    private CommissioningSessionDocument? GetSessionUnsafe(string id)
    {
        if (!IsSafeId(id)) return null;
        if (_active is not null && _active.Id == id) return _active;
        var path = SessionPath(id);
        if (!File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize<CommissioningSessionDocument>(File.ReadAllText(path), Json); }
        catch (Exception ex) { _logger.LogWarning(ex, "commissioning session load failed {Id}", id); return null; }
    }

    private void SaveSessionUnsafe(CommissioningSessionDocument doc)
    {
        Directory.CreateDirectory(SessionsRoot);
        var path = SessionPath(doc.Id);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(doc, Json), Encoding.UTF8);
        File.Move(tmp, path, true);
    }

    private string SessionPath(string id) => Path.Combine(SessionsRoot, id + ".json");

    private static bool IsSafeId(string? id) =>
        !string.IsNullOrEmpty(id) && id.Length <= 64 && id.All(c => char.IsLetterOrDigit(c) || c is '-' or '_');
}