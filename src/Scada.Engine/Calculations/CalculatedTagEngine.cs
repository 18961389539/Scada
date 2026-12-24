using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Scada.Core.Calculations;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Replay;

namespace Scada.Engine.Calculations;

public sealed class CalculatedTagEngine(IConfigSnapshot configuration, IRealtimeCache cache, IRealtimeBus bus, ILogger<CalculatedTagEngine> logger, CalculationExplanationStore? explanations = null, IReplayEventSink? replaySink = null) : BackgroundService
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<int, long> _due = new();
    // 本引擎实例的来源代次：重启/重建后换新代次，旧实例的迟到值不会覆盖当前值。
    private readonly long _generation = SourceGeneration.Next();
    // 每测点单调递增的样本序号：配置重载只清空到期表，不清空这里，避免序号回退被去重规则拒绝。
    private readonly Dictionary<int, long> _sequences = new();
    private long NextSequence(int tagId) => _sequences[tagId] = _sequences.GetValueOrDefault(tagId) + 1;
    private IReadOnlyList<CalculationNode> _plan = [];
    private IReadOnlyList<Tag> _tags = [];
    private int _version = -1;
    private string? _planError;
    private IReadOnlyDictionary<int, Tag> _tagMap = new Dictionary<int, Tag>();
    private IReadOnlyDictionary<int, Device> _devices = new Dictionary<int, Device>();
    public async Task TickAsync(long now, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var version = configuration.Version; var loadedAt = configuration.LoadedAt;
            if (version != _version)
            {
                var all = configuration.Tags.Select(x => x.Clone()).ToArray();
                if (version != configuration.Version) return;
                var tags = all.Where(x => x.Kind == TagKind.Calculated).ToArray();
                foreach (var removed in _tags.Where(x => tags.All(t => t.Id != x.Id))) cache.Remove(removed.Id);
                _tags = tags; _due.Clear(); _planError = null;
                _tagMap = all.ToDictionary(x => x.Id); _devices = configuration.Devices.ToDictionary(x => x.Id);
                if (version != configuration.Version) return;
                try { _plan = CalculationGraph.Compile(all); }
                catch (TagExpressionException ex) { _plan = []; _planError = ex.Message; logger.LogWarning("计算配置无效：{Reason}", ex.Message); }
                _version = version;
            }
            if (now <= loadedAt) return;
            if (_planError is not null)
            {
                foreach (var tag in _tags.Where(x => _due.GetValueOrDefault(x.Id) <= now))
                {
                    if (version != configuration.Version) return;
                    _due[tag.Id] = now + Math.Clamp(tag.CalculationIntervalMs, 100, 600000);
                    var failed = TagValueFactory.CalculatedPoint(tag, _generation, NextSequence(tag.Id),
                        cache.Get(tag.Id)?.Value ?? 0, TagQuality.Bad, now, error: _planError);
                    if (Publish(tag, failed))
                        explanations?.Record(new CalculationExplanation("calculated", tag.Id, tag.Name, tag.Name, tag.Unit,
                            tag.CalculationRevision, tag.Expression, now, double.IsFinite(failed.Value) ? failed.Value : null,
                            TagQuality.Bad, false, _planError, [], Source: failed.Source, SourceTs: failed.SourceTs));
                }
                return;
            }
            foreach (var node in _plan)
            {
                ct.ThrowIfCancellationRequested();
                if (version != configuration.Version) return;
                var tag = node.Tag;
                if (_due.GetValueOrDefault(tag.Id) > now) continue;
                _due[tag.Id] = now + tag.CalculationIntervalMs;
                var evaluation = CalculationEvaluator.EvaluateWithTrace(tag, node.Expression, _tagMap, _devices, cache.Get, now, loadedAt,
                    cache.Get(tag.Id), _generation, NextSequence(tag.Id), configVersion: version);
                if (version == configuration.Version)
                {
                    if (Publish(tag, evaluation.Value))
                        explanations?.Record(evaluation.Explanation with { ConfigVersion = version });
                }
            }
        }
        finally { _gate.Release(); }
    }
    private bool Publish(Tag tag, TagValue current)
    {
        var old = cache.Get(tag.Id);
        if (old is not null && old.Ts >= current.Ts) return false;
        if (!TagValueOrdering.ShouldAccept(old, current)) return false;
        cache.Set(current); bus.Publish(current);
        try
        {
            replaySink?.RecordCalculation(new ReplayCalcSample
            {
                TagId = tag.Id, Ts = current.Ts, Value = current.Value, Quality = current.Quality,
                Error = current.Error, Simulated = current.Simulated
            });
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "记录计算输出回放样本失败，测点 {TagId}", tag.Id);
        }
        return true;
    }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        try { while (await timer.WaitForNextTickAsync(stoppingToken)) await TickAsync(ScadaTime.NowMs(), stoppingToken); }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
