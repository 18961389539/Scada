using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Protocols;
using Scada.Engine.Maintenance;

namespace Scada.Engine.Diagnostics;

/// <summary>
/// 测点全链路诊断服务（Engine 侧）。负责按需录制最近 100 次采集结果、滑动查看租约与限时临时跟踪，
/// 并把采集结果、实时缓存、报警/归档/推送观测拼装成一张全链路快照。
/// 录制是旁路：没有会话时采集/历史/推送链路不分配、不排队；关闭或过期后会话对象与其缓冲立即释放。
/// </summary>
public sealed class TagDiagnosticsService : ITagDiagnosticsRecorder
{
    private const int WatchTtlMs = TagDiagnosticsLimits.WatchTtlSeconds * 1000;

    private static readonly Regex Ipv4Pattern = new(@"\b(?:\d{1,3}\.){3}\d{1,3}\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex Ipv6Pattern = new(
        @"(?<![0-9A-Fa-f:])(?:(?:[0-9A-Fa-f]{1,4}:)+:[0-9A-Fa-f]{0,4}(?::[0-9A-Fa-f]{1,4})*|(?:[0-9A-Fa-f]{1,4}:){7}[0-9A-Fa-f]{1,4}|::[0-9A-Fa-f]{1,4}(?::[0-9A-Fa-f]{1,4})*)(?![0-9A-Fa-f:])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex MacPattern = new(@"\b(?:[0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly IConfigSnapshot _config;
    private readonly IRealtimeCache _cache;
    private readonly Func<long> _clock;
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<int, Session> _sessions = new();

    public TagDiagnosticsService(IConfigSnapshot config, IRealtimeCache cache, Func<long>? clock = null)
    {
        _config = config;
        _cache = cache;
        _clock = clock ?? ScadaTime.NowMs;
    }

    // 快路径：采集/总线/历史/推送线程先读这个布尔，没有诊断会话时连测点字典都不访问。
    public bool HasActiveSessions => !_sessions.IsEmpty;

    public int ActiveTagCount => _sessions.Count;

    /// <summary>当前真正处于录制窗口内的测点编号（测试与诊断页状态展示用）。</summary>
    public IReadOnlyList<int> ActiveTagIds
    {
        get
        {
            lock (_gate)
            {
                ExpireLocked(_clock());
                return _sessions.Keys.OrderBy(x => x).ToArray();
            }
        }
    }

    public string OpenSession(int tagId)
    {
        lock (_gate)
        {
            var now = _clock();
            ExpireLocked(now);
            var session = GetOrCreateLocked(tagId, now);
            var watchId = Guid.NewGuid().ToString("N");
            session.Watchers[watchId] = now + WatchTtlMs;
            return watchId;
        }
    }

    /// <summary>刷新滑动查看租约；会话不存在或该租约已过期时返回 false（不会凭空重开）。</summary>
    public bool RefreshWatch(int tagId, string? watchId)
    {
        if (string.IsNullOrEmpty(watchId)) return false;
        lock (_gate)
        {
            var now = _clock();
            if (!ActiveLocked(tagId, now, out var session)) return false;
            if (!session.Watchers.TryGetValue(watchId, out var until) || until <= now) return false;
            session.Watchers[watchId] = now + WatchTtlMs;
            return true;
        }
    }

    /// <summary>
    /// 关闭查看租约（watchId 为空表示关闭该测点的全部查看租约）。
    /// 没有剩余查看租约且未在临时跟踪时，会话连同 100 条缓冲一起移除，返回 true 表示额外开销已释放。
    /// </summary>
    public bool CloseSession(int tagId, string? watchId)
    {
        lock (_gate)
        {
            var now = _clock();
            if (!_sessions.TryGetValue(tagId, out var session)) return true;
            ExpireLocked(now);
            if (!_sessions.TryGetValue(tagId, out session)) return true;
            if (string.IsNullOrEmpty(watchId)) session.Watchers.Clear();
            else session.Watchers.Remove(watchId);
            return !PruneOrRemoveLocked(tagId, session, now);
        }
    }

    public long StartTracking(int tagId, int durationSec)
    {
        var seconds = Math.Clamp(durationSec, TagDiagnosticsLimits.MinTrackSeconds, TagDiagnosticsLimits.MaxTrackSeconds);
        lock (_gate)
        {
            var now = _clock();
            ExpireLocked(now);
            var session = GetOrCreateLocked(tagId, now);
            session.TrackUntilTs = now + seconds * 1000L;
            session.TrackDurationSec = seconds;
            return session.TrackUntilTs.Value;
        }
    }

    public bool StopTracking(int tagId)
    {
        lock (_gate)
        {
            var now = _clock();
            if (!_sessions.TryGetValue(tagId, out var session)) return true;
            session.TrackUntilTs = null;
            session.TrackDurationSec = null;
            return !PruneOrRemoveLocked(tagId, session, now);
        }
    }

    public void SetScreenReferences(int tagId, IReadOnlyList<TagDiagnosticsScreenRef> references)
    {
        lock (_gate)
        {
            if (_sessions.TryGetValue(tagId, out var session)) session.ScreenRefs = references;
        }
    }

    public bool HasScreenReferences(int tagId)
    {
        lock (_gate)
        {
            var now = _clock();
            if (!ActiveLocked(tagId, now, out var session)) return false;
            return session.ScreenRefs is not null;
        }
    }

    public bool IsRecording(int tagId)
    {
        if (_sessions.IsEmpty) return false;
        lock (_gate)
        {
            if (!_sessions.TryGetValue(tagId, out var session)) return false;
            return PruneOrRemoveLocked(tagId, session, _clock());
        }
    }

    public void RecordSample(TagDiagnosticsSampleDraft draft)
    {
        if (_sessions.IsEmpty) return;
        try
        {
            lock (_gate)
            {
                var now = _clock();
                if (!ActiveLocked(draft.TagId, now, out var session)) return;
                var sample = new TagDiagnosticsSample(
                    ++session.Sequence,
                    draft.Ts,
                    draft.ReadDurationMs,
                    draft.RawValue,
                    Trim(draft.RawText),
                    draft.Value,
                    Trim(draft.Text),
                    draft.Quality,
                    Trim(draft.Error),
                    draft.Fault,
                    draft.FaultStage,
                    TagDiagnosticsArchiveStatus.Pending,
                    null,
                    null,
                    null,
                    TagDiagnosticsPushStatus.Pending,
                    null,
                    0,
                    null);
                session.Samples.Add(sample);
                if (session.Samples.Count > TagDiagnosticsLimits.SampleCapacity) session.Samples.RemoveAt(0);
                session.LastSampleTs = draft.Ts;
            }
        }
        catch
        {
            // 诊断录制是旁路，任何自身异常都不能传给采集线程。
        }
    }

    public void RecordArchive(int tagId, long ts, string status, long? archiveTs, string? error, string? detail = null)
    {
        if (_sessions.IsEmpty) return;
        try
        {
            lock (_gate)
            {
                var now = _clock();
                if (!ActiveLocked(tagId, now, out var session)) return;
                session.LastArchive = new ArchiveEvent(ts, status, archiveTs, Trim(error, 300), Trim(detail, 300), now);
                if (status == TagDiagnosticsArchiveStatus.Pending) return;
                for (var i = session.Samples.Count - 1; i >= 0; i--)
                {
                    var sample = session.Samples[i];
                    if (sample.Ts != ts) continue;
                    session.Samples[i] = sample with
                    {
                        ArchiveStatus = status,
                        ArchiveTs = archiveTs ?? sample.ArchiveTs,
                        ArchiveError = Trim(error, 300),
                        ArchiveDetail = Trim(detail, 300) ?? sample.ArchiveDetail
                    };
                    break;
                }
            }
        }
        catch
        {
            // 旁路观测，吞掉自身异常。
        }
    }

    public void RecordPush(int tagId, long ts, string status, int subscribers, long? pushTs, string? error)
    {
        if (_sessions.IsEmpty) return;
        try
        {
            lock (_gate)
            {
                var now = _clock();
                if (!ActiveLocked(tagId, now, out var session)) return;
                session.LastPush = new PushEvent(ts, status, Math.Max(0, subscribers), pushTs, Trim(error, 300), now);
                for (var i = session.Samples.Count - 1; i >= 0; i--)
                {
                    var sample = session.Samples[i];
                    if (sample.Ts != ts) continue;
                    session.Samples[i] = sample with
                    {
                        PushStatus = status,
                        PushTs = pushTs ?? sample.PushTs,
                        PushSubscribers = Math.Max(0, subscribers),
                        PushError = Trim(error, 300)
                    };
                    break;
                }
            }
        }
        catch
        {
            // 旁路观测，吞掉自身异常。
        }
    }

    public TagDiagnosticsSnapshot BuildSnapshot(
        Tag tag,
        Device? device,
        TagValue? cached,
        TagDiagnosticsAlarmState alarm,
        TagDiagnosticsArchiveContext archive,
        int webSubscribers,
        IReadOnlyList<TagDiagnosticsScreenRef>? screensOverride,
        string? watchSessionId = null)
    {
        var now = _clock();
        Capture capture;
        lock (_gate)
        {
            ExpireLocked(now);
            capture = CaptureLocked(tag.Id, watchSessionId, screensOverride, now);
        }

        var latest = capture.Samples.Count > 0 ? capture.Samples[0] : null;
        var isPhysical = tag.Kind == TagKind.Physical && tag.DeviceId is not null;
        var scanPeriodMs = isPhysical && device is not null
            ? ScanCadence.Effective(device, tag)
            : tag.Kind is TagKind.Calculated or TagKind.Derived ? tag.CalculationIntervalMs : (int?)null;
        var staleAfterMs = StaleAfterMs(tag, device);
        var ageMs = cached is null ? (long?)null : Math.Max(0, now - cached.Ts);
        var stale = ageMs is long age && age > staleAfterMs;
        var address = isPhysical && device is not null ? PointAddress.Display(device.Protocol, tag) : null;
        var rawValue = latest?.RawValue;
        var rawText = latest?.RawText;
        var value = cached?.Value ?? latest?.Value;
        var text = cached?.Text ?? latest?.Text;
        var quality = cached?.Quality.ToString() ?? latest?.Quality.ToString();
        var error = cached?.Error ?? latest?.Error;
        var lastReadDurationMs = latest?.ReadDurationMs;
        var lastUpdateTs = cached?.Ts ?? latest?.Ts;
        var lastArchiveTs = archive.LastArchivedTs ?? capture.LastArchive?.ArchiveTs;

        var stages = BuildStages(tag, device, isPhysical, scanPeriodMs, staleAfterMs, latest, cached, ageMs, stale,
            alarm, archive, capture, webSubscribers, now);
        var faults = BuildFaultSummary(capture, latest, cached, stale, ageMs, staleAfterMs);

        var session = new TagDiagnosticsSession(
            Active: capture.Active,
            Recording: capture.Recording,
            Watching: capture.Watching,
            Tracking: capture.Tracking,
            WatchSessionId: capture.WatchSessionId,
            WatcherCount: capture.WatcherCount,
            SampleCount: capture.Samples.Count,
            SampleCapacity: TagDiagnosticsLimits.SampleCapacity,
            OpenedAtTs: capture.OpenedAtTs,
            WatchUntilTs: capture.WatchUntilTs,
            TrackUntilTs: capture.TrackUntilTs,
            TrackDurationSec: capture.TrackDurationSec,
            LastSampleTs: capture.LastSampleTs);

        var archiveState = new TagDiagnosticsArchiveState(
            tag.ArchiveMode.ToString(),
            archive.LastArchivedTs,
            archive.WriterDegraded,
            archive.PendingRecords,
            archive.PendingSpoolSamples,
            archive.LostSamples,
            capture.LastArchive?.Status,
            capture.LastArchive?.AtTs,
            capture.LastArchive?.Error);

        var webPush = new TagDiagnosticsWebPush(
            Math.Max(0, webSubscribers),
            webSubscribers > 0,
            capture.LastPush?.Status,
            capture.LastPush?.PushTs,
            capture.LastPush?.AtTs,
            capture.LastPush?.Error);

        return new TagDiagnosticsSnapshot(
            tag.Id,
            tag.Name,
            tag.Kind.ToString(),
            tag.Description,
            tag.DeviceId,
            device?.Name,
            device?.Protocol.ToString(),
            address,
            tag.DataType.ToString(),
            tag.Scale,
            tag.Offset,
            tag.Unit,
            scanPeriodMs,
            tag.ArchiveMode.ToString(),
            tag.ArchivePeriodSec,
            tag.Deadband,
            tag.Kind == TagKind.Physical ? null : tag.Expression,
            rawValue,
            rawText,
            value,
            text,
            quality,
            error,
            lastReadDurationMs,
            lastUpdateTs,
            lastArchiveTs,
            stale,
            ageMs,
            session,
            webPush,
            archiveState,
            alarm,
            stages,
            capture.Samples,
            faults,
            now);
    }

    private List<TagDiagnosticsStage> BuildStages(
        Tag tag,
        Device? device,
        bool isPhysical,
        int? scanPeriodMs,
        long staleAfterMs,
        TagDiagnosticsSample? latest,
        TagValue? cached,
        long? ageMs,
        bool stale,
        TagDiagnosticsAlarmState alarm,
        TagDiagnosticsArchiveContext archive,
        Capture capture,
        int webSubscribers,
        long now)
    {
        var unit = string.IsNullOrWhiteSpace(tag.Unit) ? string.Empty : " " + tag.Unit.Trim();
        var stages = new List<TagDiagnosticsStage>(9);

        // 1. PLC 原始数据
        string plcStatus, plcSummary; string? plcDetail;
        long? plcTs = latest?.Ts;
        if (!isPhysical)
        {
            plcStatus = TagDiagnosticsStageStatus.Skipped;
            plcSummary = "计算测点无 PLC 原始数据";
            plcDetail = "计算/派生测点由计算引擎产出，不经过设备采集链路";
        }
        else if (latest is null)
        {
            plcStatus = TagDiagnosticsStageStatus.Waiting;
            plcSummary = "等待采样";
            plcDetail = $"诊断已开始录制，等待下一次采集（周期 {scanPeriodMs}ms）";
        }
        else if (latest.Fault == TagDiagnosticsFaultKind.CommunicationFailure && latest.RawValue is null && latest.RawText is null)
        {
            plcStatus = TagDiagnosticsStageStatus.Error;
            plcSummary = "通信失败";
            plcDetail = latest.Error ?? "未读取到 PLC 原始数据";
        }
        else if (latest.RawValue is null && latest.RawText is null)
        {
            plcStatus = TagDiagnosticsStageStatus.Waiting;
            plcSummary = "本次无原始值";
            plcDetail = latest.Error ?? "本次读取未返回原始数据";
        }
        else
        {
            plcStatus = TagDiagnosticsStageStatus.Ok;
            plcSummary = "原始数据已读取";
            plcDetail = $"原始值 {RawText(latest)}（{tag.DataType}）";
        }
        stages.Add(new TagDiagnosticsStage(TagDiagnosticsStageKeys.PlcRaw, plcStatus, plcSummary, plcDetail, plcTs));

        // 2. 协议驱动读取
        string readStatus, readSummary; string? readDetail;
        if (!isPhysical)
        {
            readStatus = TagDiagnosticsStageStatus.Skipped;
            readSummary = "不经过协议驱动";
            readDetail = "计算测点不经过设备驱动";
        }
        else if (latest is null)
        {
            readStatus = TagDiagnosticsStageStatus.Waiting;
            readSummary = "等待读取";
            readDetail = device is null ? "关联设备不存在" : $"{device.Protocol} · 周期 {scanPeriodMs}ms";
        }
        else if (latest.Fault == TagDiagnosticsFaultKind.CommunicationFailure)
        {
            readStatus = TagDiagnosticsStageStatus.Error;
            readSummary = "通信失败";
            var duration = latest.ReadDurationMs is double ms ? $"（耗时 {ms.ToString("0.##", CultureInfo.InvariantCulture)}ms）" : string.Empty;
            readDetail = $"{latest.Error ?? "设备读取失败"}{duration}";
        }
        else
        {
            readStatus = TagDiagnosticsStageStatus.Ok;
            readSummary = "读取成功";
            readDetail = $"耗时 {FormatNumber(latest.ReadDurationMs, "0.##")}ms · {device?.Protocol.ToString() ?? "—"}";
        }
        stages.Add(new TagDiagnosticsStage(TagDiagnosticsStageKeys.ProtocolRead, readStatus, readSummary, readDetail, latest?.Ts));

        // 3. 数据类型转换
        string convertStatus, convertSummary; string? convertDetail;
        if (!isPhysical)
        {
            convertStatus = TagDiagnosticsStageStatus.Skipped;
            convertSummary = "不经过类型转换";
            convertDetail = "计算测点由计算引擎直接产出工程值";
        }
        else if (latest is null)
        {
            convertStatus = TagDiagnosticsStageStatus.Waiting;
            convertSummary = "等待转换";
            convertDetail = $"目标类型 {tag.DataType}";
        }
        else if (latest.Fault == TagDiagnosticsFaultKind.ConversionFailure && latest.FaultStage == TagDiagnosticsStageKeys.DataTypeConversion)
        {
            convertStatus = TagDiagnosticsStageStatus.Error;
            convertSummary = "转换失败";
            convertDetail = latest.Error ?? "协议数据转换为目标类型失败";
        }
        else if (latest.Fault == TagDiagnosticsFaultKind.QualityAnomaly)
        {
            convertStatus = TagDiagnosticsStageStatus.Warning;
            convertSummary = "质量异常";
            convertDetail = latest.Error ?? $"质量 {latest.Quality}";
        }
        else if (latest.Fault == TagDiagnosticsFaultKind.CommunicationFailure)
        {
            convertStatus = TagDiagnosticsStageStatus.Skipped;
            convertSummary = "上游读取失败，未执行转换";
            convertDetail = latest.Error;
        }
        else
        {
            convertStatus = TagDiagnosticsStageStatus.Ok;
            convertSummary = "转换成功";
            convertDetail = $"{tag.DataType}：{RawText(latest)}";
        }
        stages.Add(new TagDiagnosticsStage(TagDiagnosticsStageKeys.DataTypeConversion, convertStatus, convertSummary, convertDetail, latest?.Ts));

        // 4. 倍率与偏移
        string scaleStatus, scaleSummary; string? scaleDetail;
        if (!isPhysical)
        {
            scaleStatus = TagDiagnosticsStageStatus.Skipped;
            scaleSummary = "不经过倍率换算";
            scaleDetail = "计算测点公式输出即工程值";
        }
        else if (latest is null)
        {
            scaleStatus = TagDiagnosticsStageStatus.Waiting;
            scaleSummary = "等待换算";
            scaleDetail = $"× {FormatNumber(tag.Scale)} + {FormatNumber(tag.Offset)}{unit}";
        }
        else if (latest.Fault == TagDiagnosticsFaultKind.ConversionFailure && latest.FaultStage == TagDiagnosticsStageKeys.ScaleOffset)
        {
            scaleStatus = TagDiagnosticsStageStatus.Error;
            scaleSummary = "转换失败";
            scaleDetail = latest.Error ?? "工程量换算失败";
        }
        else if (latest.Fault == TagDiagnosticsFaultKind.CommunicationFailure)
        {
            scaleStatus = TagDiagnosticsStageStatus.Skipped;
            scaleSummary = "上游读取失败，未执行换算";
            scaleDetail = "保持上一次有效值";
        }
        else
        {
            var equation = tag.DataType switch
            {
                TagDataType.Bool => $"Bool 原值 {FormatNumber(latest.RawValue)} 直通",
                TagDataType.String => $"文本原样输出：{latest.Text ?? latest.RawText ?? "—"}",
                _ => $"{FormatNumber(latest.RawValue)} × {FormatNumber(tag.Scale)} + {FormatNumber(tag.Offset)} = {FormatNumber(latest.Value)}{unit}"
            };
            if (latest.Quality == TagQuality.Good)
            {
                scaleStatus = TagDiagnosticsStageStatus.Ok;
                scaleSummary = "换算完成";
                scaleDetail = equation;
            }
            else
            {
                scaleStatus = TagDiagnosticsStageStatus.Warning;
                scaleSummary = "质量异常";
                scaleDetail = $"{equation}（质量 {latest.Quality}）";
            }
        }
        stages.Add(new TagDiagnosticsStage(TagDiagnosticsStageKeys.ScaleOffset, scaleStatus, scaleSummary, scaleDetail, latest?.Ts));

        // 5. 实时缓存
        string cacheStatus, cacheSummary; string? cacheDetail;
        long? cacheTs = cached?.Ts;
        if (cached is null)
        {
            cacheStatus = TagDiagnosticsStageStatus.Waiting;
            cacheSummary = "尚未写入实时缓存";
            cacheDetail = "等待首个样本发布";
        }
        else if (stale)
        {
            cacheStatus = TagDiagnosticsStageStatus.Warning;
            cacheSummary = "数据过期";
            cacheDetail = $"已 {ageMs}ms 未更新（阈值 {staleAfterMs}ms），缓存质量 {cached.Quality}";
        }
        else if (cached.Quality == TagQuality.Good)
        {
            cacheStatus = TagDiagnosticsStageStatus.Ok;
            cacheSummary = "缓存正常";
            cacheDetail = $"值 {FormatNumber(cached.Value)}{unit} · 质量 Good";
        }
        else if (cached.Quality == TagQuality.CommFailure)
        {
            cacheStatus = TagDiagnosticsStageStatus.Error;
            cacheSummary = "通信失败导致质量异常";
            cacheDetail = cached.Error ?? "缓存质量 CommFailure";
        }
        else
        {
            cacheStatus = TagDiagnosticsStageStatus.Warning;
            cacheSummary = "质量异常";
            cacheDetail = cached.Error ?? $"缓存质量 {cached.Quality}";
        }
        stages.Add(new TagDiagnosticsStage(TagDiagnosticsStageKeys.RealtimeCache, cacheStatus, cacheSummary, cacheDetail, cacheTs));

        // 6. 报警判断
        string alarmStatus, alarmSummary; string? alarmDetail;
        if (alarm.EnabledRules == 0)
        {
            alarmStatus = TagDiagnosticsStageStatus.Skipped;
            alarmSummary = "未配置报警规则";
            alarmDetail = "该测点没有启用的报警规则";
        }
        else if (alarm.ActiveAlarms > 0)
        {
            alarmStatus = TagDiagnosticsStageStatus.Warning;
            alarmSummary = "报警中";
            alarmDetail = $"启用 {alarm.EnabledRules} 条规则，活动报警 {alarm.ActiveAlarms} 条"
                + (string.IsNullOrWhiteSpace(alarm.LatestMessage) ? string.Empty : $"：{alarm.LatestMessage}");
        }
        else
        {
            alarmStatus = TagDiagnosticsStageStatus.Ok;
            alarmSummary = "正常";
            alarmDetail = $"启用 {alarm.EnabledRules} 条规则，当前无活动报警";
        }
        stages.Add(new TagDiagnosticsStage(TagDiagnosticsStageKeys.AlarmEvaluation, alarmStatus, alarmSummary, alarmDetail, now));

        // 7. 历史归档
        string archiveStatus, archiveSummary; string? archiveDetail;
        long? archiveTs = archive.LastArchivedTs ?? capture.LastArchive?.ArchiveTs ?? capture.LastArchive?.AtTs;
        var lastArchive = capture.LastArchive;
        var latestArchiveFailed = latest?.ArchiveStatus == TagDiagnosticsArchiveStatus.Failed;
        if (tag.ArchiveMode == ArchiveMode.None)
        {
            archiveStatus = TagDiagnosticsStageStatus.Skipped;
            archiveSummary = "未启用历史归档";
            archiveDetail = "ArchiveMode = None，该测点不写入历史库";
        }
        else if (lastArchive?.Status == TagDiagnosticsArchiveStatus.Failed || latestArchiveFailed)
        {
            archiveStatus = TagDiagnosticsStageStatus.Error;
            archiveSummary = "归档失败";
            archiveDetail = lastArchive?.Error ?? latest?.ArchiveError ?? "历史归档失败";
        }
        else if (archive.WriterDegraded)
        {
            archiveStatus = TagDiagnosticsStageStatus.Warning;
            archiveSummary = "历史写入降级";
            archiveDetail = $"待写 {archive.PendingRecords} 条，磁盘暂存 {archive.PendingSpoolSamples} 条，累计丢失 {archive.LostSamples} 条";
        }
        else if (lastArchive?.Status == TagDiagnosticsArchiveStatus.Spooled)
        {
            archiveStatus = TagDiagnosticsStageStatus.Warning;
            archiveSummary = "已暂存待补传";
            archiveDetail = lastArchive.Detail ?? "数据库暂不可用，样本已写入本地暂存待补传";
        }
        else if (archive.LastArchivedTs is long || lastArchive?.Status == TagDiagnosticsArchiveStatus.Stored)
        {
            archiveStatus = TagDiagnosticsStageStatus.Ok;
            archiveSummary = "归档正常";
            archiveDetail = $"最近归档时间戳 {archive.LastArchivedTs ?? lastArchive?.ArchiveTs} · {tag.ArchiveMode}";
        }
        else if (lastArchive?.Status == TagDiagnosticsArchiveStatus.Buffered)
        {
            archiveStatus = TagDiagnosticsStageStatus.Waiting;
            archiveSummary = "等待落盘";
            archiveDetail = "样本已进入历史归档缓冲";
        }
        else if (lastArchive?.Status == TagDiagnosticsArchiveStatus.Skipped)
        {
            archiveStatus = TagDiagnosticsStageStatus.Skipped;
            archiveSummary = "本次未归档";
            archiveDetail = lastArchive.Detail ?? "未达到归档条件（死区/未变化/周期未到）";
        }
        else
        {
            archiveStatus = TagDiagnosticsStageStatus.Waiting;
            archiveSummary = "尚无归档记录";
            archiveDetail = $"归档方式 {tag.ArchiveMode}，满足条件时写入历史库";
        }
        stages.Add(new TagDiagnosticsStage(TagDiagnosticsStageKeys.HistoryArchive, archiveStatus, archiveSummary, archiveDetail, archiveTs));

        // 8. Web 实时推送
        string pushStatus, pushSummary; string? pushDetail;
        var lastPush = capture.LastPush;
        long? pushTs = lastPush?.PushTs ?? lastPush?.AtTs;
        if (lastPush?.Status == TagDiagnosticsPushStatus.Failed || latest?.PushStatus == TagDiagnosticsPushStatus.Failed)
        {
            pushStatus = TagDiagnosticsStageStatus.Error;
            pushSummary = "推送失败";
            pushDetail = lastPush?.Error ?? latest?.PushError ?? "实时推送失败";
        }
        else if (webSubscribers <= 0)
        {
            pushStatus = TagDiagnosticsStageStatus.Skipped;
            pushSummary = "未订阅";
            pushDetail = "当前没有 Web 客户端订阅该测点的实时推送";
        }
        else if (lastPush?.Status == TagDiagnosticsPushStatus.Pushed)
        {
            pushStatus = TagDiagnosticsStageStatus.Ok;
            pushSummary = "推送正常";
            pushDetail = $"已推送至 {lastPush.Subscribers} 个订阅连接";
        }
        else
        {
            pushStatus = TagDiagnosticsStageStatus.Waiting;
            pushSummary = "已订阅，等待推送";
            pushDetail = $"{webSubscribers} 个 Web 连接已订阅，等待下一个推送窗口";
        }
        stages.Add(new TagDiagnosticsStage(TagDiagnosticsStageKeys.WebPush, pushStatus, pushSummary, pushDetail, pushTs));

        // 9. 组态画面显示
        var screens = capture.ScreenRefs ?? [];
        var publishedScreens = screens.Where(x => x.Published).Select(x => x.Name).Distinct(StringComparer.Ordinal).ToArray();
        var draftScreens = screens.Where(x => !x.Published).Select(x => x.Name).Distinct(StringComparer.Ordinal).ToArray();
        string screenStatus, screenSummary; string? screenDetail;
        if (publishedScreens.Length > 0)
        {
            screenStatus = TagDiagnosticsStageStatus.Ok;
            screenSummary = "组态画面引用";
            screenDetail = $"已用于 {publishedScreens.Length} 个已发布画面：{JoinNames(publishedScreens)}";
        }
        else if (draftScreens.Length > 0)
        {
            screenStatus = TagDiagnosticsStageStatus.Warning;
            screenSummary = "仅在草稿画面引用";
            screenDetail = $"草稿画面：{JoinNames(draftScreens)}（尚未发布，现场画面看不到该测点）";
        }
        else
        {
            screenStatus = TagDiagnosticsStageStatus.Skipped;
            screenSummary = "未被组态画面引用";
            screenDetail = "暂无组态画面引用该测点（不影响实时缓存与历史）";
        }
        stages.Add(new TagDiagnosticsStage(TagDiagnosticsStageKeys.ScreenDisplay, screenStatus, screenSummary, screenDetail, now));

        return stages;
    }

    private static TagDiagnosticsFaultSummary BuildFaultSummary(
        Capture capture,
        TagDiagnosticsSample? latest,
        TagValue? cached,
        bool stale,
        long? ageMs,
        long staleAfterMs)
    {
        int comm = 0, conversion = 0, quality = 0, archive = 0, push = 0;
        foreach (var sample in capture.Samples)
        {
            switch (sample.Fault)
            {
                case TagDiagnosticsFaultKind.CommunicationFailure: comm++; break;
                case TagDiagnosticsFaultKind.ConversionFailure: conversion++; break;
                case TagDiagnosticsFaultKind.QualityAnomaly: quality++; break;
            }
            if (sample.ArchiveStatus == TagDiagnosticsArchiveStatus.Failed) archive++;
            if (sample.PushStatus == TagDiagnosticsPushStatus.Failed) push++;
        }

        var active = new List<TagDiagnosticsFaultItem>();
        if (latest is { Fault: not TagDiagnosticsFaultKind.None })
        {
            active.Add(new TagDiagnosticsFaultItem(
                latest.Fault,
                latest.FaultStage ?? TagDiagnosticsStageKeys.ProtocolRead,
                latest.Error ?? FaultDefaultMessage(latest.Fault),
                latest.Ts));
        }
        else if (cached is not null && cached.Quality != TagQuality.Good)
        {
            var kind = cached.Quality == TagQuality.CommFailure
                ? TagDiagnosticsFaultKind.CommunicationFailure
                : TagDiagnosticsFaultKind.QualityAnomaly;
            active.Add(new TagDiagnosticsFaultItem(
                kind,
                kind == TagDiagnosticsFaultKind.CommunicationFailure ? TagDiagnosticsStageKeys.ProtocolRead : TagDiagnosticsStageKeys.RealtimeCache,
                cached.Error ?? $"缓存质量为 {cached.Quality}",
                cached.Ts));
        }
        if (stale && cached is not null && latest?.Fault is null or TagDiagnosticsFaultKind.None)
        {
            active.Add(new TagDiagnosticsFaultItem(
                TagDiagnosticsFaultKind.QualityAnomaly,
                TagDiagnosticsStageKeys.RealtimeCache,
                $"数据已过期：已 {ageMs}ms 未更新（阈值 {staleAfterMs}ms）",
                cached.Ts));
        }
        if (capture.LastArchive?.Status == TagDiagnosticsArchiveStatus.Failed)
        {
            active.Add(new TagDiagnosticsFaultItem(
                TagDiagnosticsFaultKind.ArchiveFailure,
                TagDiagnosticsStageKeys.HistoryArchive,
                capture.LastArchive.Error ?? "历史归档失败",
                capture.LastArchive.Ts));
        }
        if (capture.LastPush?.Status == TagDiagnosticsPushStatus.Failed)
        {
            active.Add(new TagDiagnosticsFaultItem(
                TagDiagnosticsFaultKind.PushFailure,
                TagDiagnosticsStageKeys.WebPush,
                capture.LastPush.Error ?? "Web 实时推送失败",
                capture.LastPush.Ts));
        }
        return new TagDiagnosticsFaultSummary(comm, conversion, quality, archive, push, active);
    }

    public static TagDiagnosticsExport SanitizeForExport(TagDiagnosticsSnapshot snapshot, long exportedTs)
    {
        var sanitized = SanitizeSnapshot(snapshot);
        return new TagDiagnosticsExport(1, exportedTs, true, sanitized);
    }

    public static TagDiagnosticsSnapshot SanitizeSnapshot(TagDiagnosticsSnapshot s)
    {
        var secrets = new List<string>();
        void AddSecret(string? value)
        {
            if (!string.IsNullOrEmpty(value) && value != "***") secrets.Add(value);
        }
        AddSecret(s.RawText);
        AddSecret(s.Text);
        foreach (var sample in s.Samples)
        {
            AddSecret(sample.RawText);
            AddSecret(sample.Text);
        }
        string? MaskOccurrences(string? text)
        {
            if (text is null || secrets.Count == 0) return text;
            foreach (var secret in secrets.Distinct(StringComparer.Ordinal).OrderByDescending(x => x.Length))
                text = text.Replace(secret, "***", StringComparison.Ordinal);
            return text;
        }
        string? Clean(string? text) => text is null ? null : RedactText(MaskOccurrences(text)!);
        string? Mask(string? text) => text is null ? null : text.Length == 0 ? string.Empty : "***";

        var session = s.Session with { WatchSessionId = null };
        var webPush = s.WebPush with { LastError = Clean(s.WebPush.LastError) };
        var archive = s.Archive with { LastError = Clean(s.Archive.LastError) };
        var alarm = s.Alarm with { LatestMessage = Clean(s.Alarm.LatestMessage) };
        var stages = s.Stages
            .Select(stage => stage with { Summary = Clean(stage.Summary)!, Detail = Clean(stage.Detail) })
            .ToArray();
        var samples = s.Samples
            .Select(sample => sample with
            {
                RawText = Mask(sample.RawText),
                Text = Mask(sample.Text),
                Error = Clean(sample.Error),
                ArchiveError = Clean(sample.ArchiveError),
                ArchiveDetail = Clean(sample.ArchiveDetail),
                PushError = Clean(sample.PushError)
            })
            .ToArray();
        var faults = s.Faults with
        {
            Active = s.Faults.Active
                .Select(item => item with { Message = Clean(item.Message)! })
                .ToArray()
        };
        return s with
        {
            TagName = Clean(s.TagName)!,
            Description = Clean(s.Description),
            DeviceName = Clean(s.DeviceName),
            Address = Clean(s.Address),
            Expression = Clean(s.Expression),
            RawText = Mask(s.RawText),
            Text = Mask(s.Text),
            Error = Clean(s.Error),
            Session = session,
            WebPush = webPush,
            Archive = archive,
            Alarm = alarm,
            Stages = stages,
            Samples = samples,
            Faults = faults
        };
    }

    public static string RedactText(string text)
    {
        var result = DiagnosticService.Redact(text);
        result = Ipv4Pattern.Replace(result, "***.***.***.***");
        result = Ipv6Pattern.Replace(result, "****:****:****:****");
        return MacPattern.Replace(result, "**:**:**:**:**:**");
    }

    private static string FaultDefaultMessage(TagDiagnosticsFaultKind kind) => kind switch
    {
        TagDiagnosticsFaultKind.CommunicationFailure => "通信失败",
        TagDiagnosticsFaultKind.ConversionFailure => "转换失败",
        TagDiagnosticsFaultKind.QualityAnomaly => "质量异常",
        TagDiagnosticsFaultKind.ArchiveFailure => "归档失败",
        TagDiagnosticsFaultKind.PushFailure => "推送失败",
        _ => "正常"
    };

    private static string JoinNames(string[] names)
    {
        const int shown = 3;
        var listed = string.Join("、", names.Take(shown));
        return names.Length > shown ? $"{listed} 等 {names.Length} 个" : listed;
    }

    private static string FormatNumber(double? value, string format = "0.######") =>
        value is double number && double.IsFinite(number) ? number.ToString(format, CultureInfo.InvariantCulture) : "--";

    private static string RawText(TagDiagnosticsSample sample) =>
        sample.RawText is not null ? sample.RawText : FormatNumber(sample.RawValue);

    private static string? Trim(string? text, int max = 500) => text is null ? null : text.Length > max ? text[..max] : text;

    private static long StaleAfterMs(Tag tag, Device? device)
    {
        if (device is null)
            return Math.Max(3000L, Math.Max(tag.CalculationIntervalMs, 1) * 3L);
        var slowest = ScanCadence.SlowestEffective(device, [tag]);
        return Math.Max(3000L, Math.Max(slowest * 3L, slowest + device.TimeoutMs));
    }

    private Session GetOrCreateLocked(int tagId, long now)
    {
        if (_sessions.TryGetValue(tagId, out var existing) && PruneOrRemoveLocked(tagId, existing, now)) return existing;
        var session = new Session(now);
        _sessions[tagId] = session;
        return session;
    }

    private bool ActiveLocked(int tagId, long now, out Session session)
    {
        if (_sessions.TryGetValue(tagId, out session!) && PruneOrRemoveLocked(tagId, session, now)) return true;
        session = null!;
        return false;
    }

    private void ExpireLocked(long now)
    {
        if (_sessions.IsEmpty) return;
        foreach (var pair in _sessions.ToArray())
        {
            var hasExpiredWatcher = pair.Value.Watchers.Any(x => x.Value <= now);
            var hasExpiredTrack = pair.Value.TrackUntilTs is long until && until <= now;
            if (!hasExpiredWatcher && !hasExpiredTrack) continue;
            PruneOrRemoveLocked(pair.Key, pair.Value, now);
        }
    }

    private bool PruneOrRemoveLocked(int tagId, Session session, long now)
    {
        if (session.Watchers.Count > 0)
        {
            foreach (var expired in session.Watchers.Where(x => x.Value <= now).Select(x => x.Key).ToArray())
                session.Watchers.Remove(expired);
        }
        if (session.TrackUntilTs is long until && until <= now)
        {
            session.TrackUntilTs = null;
            session.TrackDurationSec = null;
        }
        var active = session.Watchers.Count > 0 || session.TrackUntilTs is not null;
        if (!active)
        {
            // 只删除仍是同一个实例的会话，避免误删并发新建的会话。
            if (_sessions.TryGetValue(tagId, out var current) && ReferenceEquals(current, session))
                _sessions.TryRemove(tagId, out _);
            session.Samples.Clear();
            return false;
        }
        return true;
    }

    private Capture CaptureLocked(int tagId, string? watchSessionId, IReadOnlyList<TagDiagnosticsScreenRef>? screensOverride, long now)
    {
        if (!_sessions.TryGetValue(tagId, out var session) || !PruneOrRemoveLocked(tagId, session, now))
        {
            return new Capture(
                false, false, false, false, null, 0, [], null, null, null, null, null,
                null, null, screensOverride ?? []);
        }
        var watching = session.Watchers.Count > 0;
        var tracking = session.TrackUntilTs is not null;
        var watchId = watchSessionId is not null && session.Watchers.ContainsKey(watchSessionId) ? watchSessionId : null;
        var samples = new List<TagDiagnosticsSample>(session.Samples.Count);
        for (var i = session.Samples.Count - 1; i >= 0; i--) samples.Add(session.Samples[i]);
        return new Capture(
            true,
            watching || tracking,
            watching,
            tracking,
            watchId,
            session.Watchers.Count,
            samples,
            session.OpenedAtTs,
            session.Watchers.Count > 0 ? session.Watchers.Values.Max() : null,
            session.TrackUntilTs,
            session.TrackDurationSec,
            session.LastSampleTs,
            session.LastArchive,
            session.LastPush,
            screensOverride ?? session.ScreenRefs ?? []);
    }

    private sealed class Session(long openedAtTs)
    {
        public long OpenedAtTs { get; } = openedAtTs;
        public Dictionary<string, long> Watchers { get; } = new(StringComparer.Ordinal);
        public long? TrackUntilTs { get; set; }
        public int? TrackDurationSec { get; set; }
        public long Sequence { get; set; }
        public List<TagDiagnosticsSample> Samples { get; } = [];
        public long? LastSampleTs { get; set; }
        public ArchiveEvent? LastArchive { get; set; }
        public PushEvent? LastPush { get; set; }
        public IReadOnlyList<TagDiagnosticsScreenRef>? ScreenRefs { get; set; }
    }

    private sealed record ArchiveEvent(long Ts, string Status, long? ArchiveTs, string? Error, string? Detail, long AtTs);

    private sealed record PushEvent(long Ts, string Status, int Subscribers, long? PushTs, string? Error, long AtTs);

    private sealed record Capture(
        bool Active,
        bool Recording,
        bool Watching,
        bool Tracking,
        string? WatchSessionId,
        int WatcherCount,
        IReadOnlyList<TagDiagnosticsSample> Samples,
        long? OpenedAtTs,
        long? WatchUntilTs,
        long? TrackUntilTs,
        int? TrackDurationSec,
        long? LastSampleTs,
        ArchiveEvent? LastArchive,
        PushEvent? LastPush,
        IReadOnlyList<TagDiagnosticsScreenRef> ScreenRefs);
}