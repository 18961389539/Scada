using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using Scada.Core.Interfaces;
using Scada.Core.Licensing;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Hubs;
using Microsoft.Extensions.Logging.Abstractions;

namespace Scada.Server.Services;

public sealed class SignalRRealtimeBroadcaster : BackgroundService
{
    private readonly IRealtimeBus _bus;
    private readonly IHubContext<RealtimeHub> _hub;
    private readonly RealtimeSubscriptionStore _subscriptions;
    private readonly IRealtimeCache _cache;
    private readonly ScadaSettings _settings;
    private readonly ILogger<SignalRRealtimeBroadcaster> _logger;
    private readonly IConfigSnapshot _configuration;
    private readonly AccessModelProvider _access;
    private readonly SessionRegistry _sessions;
    private readonly ILicenseEnforcement? _license;
    private readonly ITagDiagnosticsRecorder? _tagDiagnostics;
    private readonly RealtimeContinuityStore _continuity;
    private readonly RealtimeOutboundDispatcher _dispatcher;
    // 每个测点最近一次真正推送给界面的采样时间戳；周期校准时只补发缓存时间戳已推进的常值点。
    private readonly Dictionary<int, long> _lastSentTs = new();

    public SignalRRealtimeBroadcaster(
        IRealtimeBus bus,
        IHubContext<RealtimeHub> hub,
        RealtimeSubscriptionStore subscriptions,
        IRealtimeCache cache,
        IOptions<ScadaSettings> settings,
        ILogger<SignalRRealtimeBroadcaster> logger,
        IConfigSnapshot configuration,
        AccessModelProvider access,
        SessionRegistry sessions,
        ILicenseEnforcement? license = null,
        ITagDiagnosticsRecorder? tagDiagnostics = null,
        RealtimeContinuityStore? continuity = null,
        RealtimeOutboundDispatcher? dispatcher = null)
    {
        _tagDiagnostics = tagDiagnostics;
        _access = access;
        _sessions = sessions;
        _license = license;
        _bus = bus;
        _hub = hub;
        _subscriptions = subscriptions;
        _cache = cache;
        _settings = settings.Value;
        _logger = logger;
        _configuration = configuration;
        _continuity = continuity ?? new RealtimeContinuityStore(settings);
        _dispatcher = dispatcher ?? new RealtimeOutboundDispatcher(hub, _continuity, sessions,
            NullLogger<RealtimeOutboundDispatcher>.Instance);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // 界面通道允许合并中间值；真正每窗口只保留最新可显示样本由 BuildPayloadsAsync 再做一次。
        using var subscription = _bus.SubscribeUi(out var reader);
        var buffer = new List<TagValue>();
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(Math.Max(_settings.PushIntervalMs, 100)));
        var heartbeatMs = Math.Max(_settings.RealtimeHeartbeatMs, 0);
        var lastHeartbeat = Environment.TickCount64;

        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                while (reader.TryRead(out var value))
                {
                    buffer.Add(value);
                }

                var now = Environment.TickCount64;
                var heartbeatDue = heartbeatMs > 0 && now - lastHeartbeat >= heartbeatMs;
                if (heartbeatDue)
                {
                    lastHeartbeat = now;
                    CollectCalibration(buffer);
                }

                var serverTimestamp = ScadaTime.NowMs();
                if (buffer.Count > 0)
                {
                    var payloads = await BuildPayloadsAsync(buffer, stoppingToken);
                    var delivered = new ConcurrentDictionary<int, byte>();
                    var failed = new ConcurrentDictionary<int, string>();
                    foreach (var (connectionId, values) in payloads)
                    {
                        // 先把本窗口测点值写入逻辑会话的事件流（分配序号、记录补发缓冲），
                        // 再交给每连接有界出站泵异步发送：推送循环本身永不等待单个慢客户端。
                        var active = _continuity.IsActive(connectionId);
                        var events = _continuity.AppendValues(connectionId, values, serverTimestamp);
                        if (active)
                        {
                            _dispatcher.EnqueueValues(connectionId, events);
                            foreach (var value in values) delivered[value.TagId] = 0;
                        }
                    }
                    // 本轮心跳稍后与常值点校准一起入泵，保持帧顺序。
                    RecordPushOutcomes(buffer, delivered, failed);
                    foreach (var value in buffer) TrackSent(value);
                    buffer.Clear();
                    if (heartbeatDue) EnqueueHeartbeats(serverTimestamp);
                    continue;
                }

                if (heartbeatDue) EnqueueHeartbeats(serverTimestamp);
            }
        }
        catch (OperationCanceledException)
        {
            // normal shutdown
        }
        catch (Exception ex)
        {
            // 推送失败不能让后台服务异常冒泡停掉整个宿主。
            _logger.LogError(ex, "实时数据推送循环异常退出");
        }
    }

    private void EnqueueHeartbeats(long serverTimestamp)
    {
        // 每个活跃连接独立推送心跳（与是否有测点变化无关），客户端据此识别连接存活与数据新鲜度。
        foreach (var (connectionId, _) in _continuity.ActiveConnections())
        {
            var heartbeat = _continuity.BuildHeartbeatEvent(connectionId, _subscriptions.CountOf(connectionId), serverTimestamp);
            _dispatcher.EnqueueHeartbeat(connectionId, heartbeat);
        }
    }

    // 常值点周期校准：采样在持续（缓存时间戳在推进）但数值/质量没变时，总线上没有变更事件。
    // 按心跳周期把缓存里时间戳已推进的样本补进本窗口，让界面和重连快照之外的长连接也能刷新新鲜度；
    // 采样冻结后缓存时间戳不再推进，校准自然停止，客户端按 TagFreshness 的阈值标记过期。
    private void CollectCalibration(List<TagValue> buffer)
    {
        var pending = new HashSet<int>();
        foreach (var value in buffer) pending.Add(value.TagId);
        foreach (var (tagId, current) in _cache.Snapshot())
        {
            if (pending.Contains(tagId)) continue;
            if (_lastSentTs.TryGetValue(tagId, out var last) && current.Ts <= last) continue;
            buffer.Add(current);
        }
    }

    private void TrackSent(TagValue value)
    {
        if (!_lastSentTs.TryGetValue(value.TagId, out var last) || value.Ts > last)
            _lastSentTs[value.TagId] = value.Ts;
    }

    // 诊断旁路：窗口发送结束后按测点回填推送结果。没有活跃诊断会话时只做一次布尔判断。
    private void RecordPushOutcomes(
        IReadOnlyList<TagValue> buffer,
        IReadOnlyDictionary<int, byte> delivered,
        IReadOnlyDictionary<int, string> failed)
    {
        var recorder = _tagDiagnostics;
        if (recorder is null || !recorder.HasActiveSessions) return;
        var licenseDenied = _license is not null && !_license.Allows(LicenseCapability.Monitoring);
        var now = ScadaTime.NowMs();
        var seen = new HashSet<int>();
        for (var i = buffer.Count - 1; i >= 0; i--)
        {
            var value = buffer[i];
            if (!seen.Add(value.TagId)) continue;
            if (!recorder.IsRecording(value.TagId)) continue;
            var subscribers = _subscriptions.SubscribersOf(value.TagId).Count;
            try
            {
                if (licenseDenied)
                    recorder.RecordPush(value.TagId, value.Ts, TagDiagnosticsPushStatus.Failed, subscribers, now, "当前许可不允许监视推送");
                else if (failed.TryGetValue(value.TagId, out var error))
                    recorder.RecordPush(value.TagId, value.Ts, TagDiagnosticsPushStatus.Failed, subscribers, now, error);
                else if (delivered.ContainsKey(value.TagId))
                    recorder.RecordPush(value.TagId, value.Ts, TagDiagnosticsPushStatus.Pushed, subscribers, now, null);
                else
                    recorder.RecordPush(value.TagId, value.Ts, TagDiagnosticsPushStatus.NoSubscriber, subscribers, now, null);
            }
            catch
            {
                // 旁路观测，不能影响推送。
            }
        }
    }

    // 推送前按连接所属用户的当前授权逐条过滤：订阅后被降权、设备换区域，都会立即停止推送。
    // 用"测点 → 订阅连接"的反向索引组织，复杂度从 订阅者 × 变更点 降到 订阅关系数：
    // 原来的写法每个订阅者都要把整个变更集扫一遍，1000 连接 × 每周期 5000 个点就是 500 万次判断。
    internal async Task<Dictionary<string, List<TagValue>>> BuildPayloadsAsync(
        IReadOnlyList<TagValue> buffer,
        CancellationToken cancellationToken)
    {
        // 许可处置拒绝监视能力时停止推送（进入受限状态时 LicenseService 也会主动断开已建立的连接；这里是双保险）。
        if (_license is not null && !_license.Allows(LicenseCapability.Monitoring)) return new();

        var model = await _access.GetAsync(cancellationToken);

        // 画面只显示最新值，趋势走历史接口。一个推送窗口里同一测点只留最后一条可显示采样。
        var byTag = new Dictionary<int, TagValue>();
        foreach (var value in buffer)
        {
            if (CurrentValue(value) is not { } current) continue;
            byTag[value.TagId] = current;
        }
        if (byTag.Count == 0) return new();

        var payloads = new Dictionary<string, List<TagValue>>();
        var accessByUser = new Dictionary<int, AccessContext>();
        var unauthorized = new Dictionary<string, List<int>>();
        foreach (var (tagId, value) in byTag)
        {
            foreach (var connectionId in _subscriptions.SubscribersOf(tagId))
            {
                // 断线停放连接已从 SessionRegistry 注销，但逻辑会话仍保留用户与订阅，
                // 继续按最新权限过滤并把事件记入补发缓冲（不实际发送）。
                var userId = _sessions.UserOf(connectionId) ?? _continuity.UserIdFor(connectionId);
                if (userId is null) continue;
                if (!accessByUser.TryGetValue(userId.Value, out var access))
                    accessByUser[userId.Value] = access = model.For(userId.Value);
                if (!access.CanTag(Permission.View, tagId))
                {
                    // 运行中权限被撤销：不仅本次不推，还从服务端订阅表清除并推进订阅版本，
                    // 之后重连补发/按键过滤都不会再带上无权限测点。
                    if (!unauthorized.TryGetValue(connectionId, out var tags)) unauthorized[connectionId] = tags = [];
                    tags.Add(tagId);
                    continue;
                }
                if (!payloads.TryGetValue(connectionId, out var selected)) payloads[connectionId] = selected = [];
                selected.Add(value);
            }
        }
        foreach (var (connectionId, tagIds) in unauthorized)
        {
            var change = _subscriptions.Unsubscribe(connectionId, tagIds);
            if (change.Removed.Length > 0) _continuity.BumpSubscriptionVersion(connectionId, "unauthorized_cleanup");
        }

        return payloads;
    }

    private TagValue? CurrentValue(TagValue value)
    {
        if (!_configuration.TryGetTag(value.TagId, out var tag)) return null;
        if (tag.Kind != Core.Enums.TagKind.Calculated) return value;
        if (value.DefinitionRevision != tag.CalculationRevision || value.Ts <= _configuration.LoadedAt) return null;
        return tag.CalculationEnabled ? value : value with { Quality = Core.Enums.TagQuality.Uncertain, Error = "计算测点已停用" };
    }
}
