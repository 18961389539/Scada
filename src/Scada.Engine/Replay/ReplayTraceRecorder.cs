using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Replay;

namespace Scada.Engine.Replay;

public sealed class ReplayRecorderOptions
{
    public int MaxSamples { get; set; } = 500_000;
    public int MaxAlarmEvents { get; set; } = 50_000;
    public int MaxCalcSamples { get; set; } = 200_000;
}

/// <summary>
/// 有界现场录制器：只订阅历史只读通道，并通过 IReplayEventSink 旁路记录报警生命周期与计算输出。
/// 达到容量时淘汰最旧样本并留下明确的缓冲淘汰标记，不把截断片段伪装成连续现场数据。
/// </summary>
public sealed class ReplayTraceRecorder : BackgroundService, IReplayEventSink
{
    private readonly IRealtimeBus _bus;
    private readonly ReplayRecorderOptions _options;
    private readonly Func<long> _clock;
    private readonly object _gate = new();
    private readonly Queue<ReplaySample> _samples = new();
    private readonly Queue<ReplayAlarmEvent> _alarms = new();
    private readonly Queue<ReplayCalcSample> _calcs = new();
    private long _sequence;
    private long? _evictedFromTs;
    private long? _evictedToTs;
    private long _evictedCount;
    private long _rejectedAtStart = -1;

    public ReplayTraceRecorder(IRealtimeBus bus, ReplayRecorderOptions? options = null, Func<long>? clock = null)
    {
        _bus = bus;
        _options = options ?? new ReplayRecorderOptions();
        _clock = clock ?? ScadaTime.NowMs;
        _options.MaxSamples = Math.Max(2, _options.MaxSamples);
        _options.MaxAlarmEvents = Math.Max(2, _options.MaxAlarmEvents);
        _options.MaxCalcSamples = Math.Max(2, _options.MaxCalcSamples);
    }

    public long BufferedSamples { get { lock (_gate) return _samples.Count; } }
    public long EvictedSamples { get { lock (_gate) return _evictedCount; } }

    public void Record(TagValue value, long? arrivalTs = null)
    {
        lock (_gate)
        {
            var sample = new ReplaySample
            {
                Sequence = ++_sequence,
                TagId = value.TagId,
                Ts = value.Ts,
                SourceTs = value.SourceTs ?? value.Ts,
                ArrivalTs = arrivalTs ?? _clock(),
                Value = value.Value,
                Quality = value.Quality,
                Text = value.Text,
                Error = value.Error,
                Simulated = value.Simulated,
                Source = value.Source
            };
            _samples.Enqueue(sample);
            while (_samples.Count > _options.MaxSamples)
            {
                var dropped = _samples.Dequeue();
                _evictedFromTs ??= dropped.Ts;
                _evictedToTs = dropped.Ts;
                _evictedCount++;
            }
        }
    }

    public void RecordAlarm(ReplayAlarmEvent alarm)
    {
        lock (_gate)
        {
            _alarms.Enqueue(alarm);
            while (_alarms.Count > _options.MaxAlarmEvents) _alarms.Dequeue();
        }
    }

    public void RecordCalculation(ReplayCalcSample sample)
    {
        lock (_gate)
        {
            _calcs.Enqueue(sample);
            while (_calcs.Count > _options.MaxCalcSamples) _calcs.Dequeue();
        }
    }

    /// <summary>冻结窗口内快照。导出前请再调用 ReplaySanitizer；本方法返回的仍是本地原始数据。</summary>
    public ReplayPackage Capture(string packageId, ReplayConfiguration configuration, long fromTs, long toTs)
    {
        if (toTs <= fromTs) throw new ArgumentException("录制窗口结束时间必须晚于开始时间");
        var package = new ReplayPackage
        {
            Manifest = new ReplayManifest
            {
                PackageId = packageId,
                Kind = ReplayFormat.KindFieldCapture,
                CreatedAtUtcMs = _clock()
            },
            Configuration = configuration
        };
        lock (_gate)
        {
            var inputTagIds = configuration.Tags.Where(x => x.Kind != TagKind.Calculated).Select(x => x.Id).ToHashSet();
            package.Samples = _samples.Where(x => (inputTagIds.Count == 0 || inputTagIds.Contains(x.TagId))
                && x.ArrivalTs >= fromTs && x.ArrivalTs <= toTs).ToList();
            package.AlarmEvents = _alarms.Where(x => x.Ts >= fromTs && x.Ts <= toTs).ToList();
            package.CalcSamples = _calcs.Where(x => x.Ts >= fromTs && x.Ts <= toTs).ToList();
            if (_evictedToTs is long evictedTo && _evictedFromTs is long evictedFrom && evictedTo >= fromTs)
                package.Gaps.Add(new ReplayGap
                {
                    FromTs = Math.Max(fromTs, evictedFrom),
                    ToTs = Math.Min(toTs, evictedTo),
                    Reason = "recorder-buffer-evicted",
                    Detail = $"录制环形缓冲淘汰 {_evictedCount} 条样本，最早数据已不可恢复"
                });
            var rejected = _bus.HistoryRejected;
            var baseline = _rejectedAtStart < 0 ? 0 : _rejectedAtStart;
            if (rejected > baseline)
                package.Gaps.Add(new ReplayGap
                {
                    FromTs = fromTs,
                    ToTs = toTs,
                    Reason = "realtime-history-rejected",
                    Detail = $"历史订阅累计拒收 {rejected - baseline} 条样本，采集录制不完整"
                });
        }
        ReplayPackageCodec.Normalize(package);
        ReplayPackageCodec.Seal(package);
        return package;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var lease = _bus.SubscribeHistory(out ChannelReader<TagValue> reader);
        _rejectedAtStart = _bus.HistoryRejected;
        try
        {
            while (!stoppingToken.IsCancellationRequested && await reader.WaitToReadAsync(stoppingToken))
                while (reader.TryRead(out var value))
                    Record(value, _clock());
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
