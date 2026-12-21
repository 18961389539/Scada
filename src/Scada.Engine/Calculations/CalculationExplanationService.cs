using Microsoft.EntityFrameworkCore;
using Scada.Core.Calculations;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Data;

namespace Scada.Engine.Calculations;

/// <summary>
/// 计算结果解释服务：优先返回引擎实际求值时记录的快照（含公式版本、每个输入的时间/单位/质量/仿真状态），
/// 并沿依赖链补齐上游节点；引擎尚未求值（如刚启动）时按当前缓存与配置现场构造。
/// </summary>
public sealed class CalculationExplanationService(
    CalculationExplanationStore store,
    IConfigSnapshot snapshot,
    IRealtimeCache cache,
    IDbContextFactory<ConfigDbContext> factory,
    IFactoryCalendar? calendar = null)
{
    public async Task<IReadOnlyList<CalculationExplanation>> ListAsync(CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var tags = await db.Tags.AsNoTracking()
            .Where(x => x.Kind == TagKind.Calculated || (x.Kind == TagKind.Derived && x.JobId != null))
            .OrderBy(x => x.Id).ToListAsync(ct);
        var result = new List<CalculationExplanation>(tags.Count);
        foreach (var tag in tags)
        {
            var explanation = store.Latest(tag.Id) ?? await BuildNowAsync(tag, ct);
            if (explanation is not null) result.Add(explanation);
        }
        return result;
    }

    public async Task<CalculationExplanationDetail?> GetAsync(int tagId, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var tag = await db.Tags.AsNoTracking().SingleOrDefaultAsync(x => x.Id == tagId, ct);
        if (tag is null || tag.Kind != TagKind.Calculated && !(tag.Kind == TagKind.Derived && tag.JobId != null)) return null;
        var explanation = store.Latest(tagId) ?? await BuildNowAsync(tag, ct);
        if (explanation is null) return null;
        var versions = store.Versions(tagId);
        if (versions.Count == 0) versions = [explanation];
        long? currentVersion = tag.Kind == TagKind.Calculated
            ? tag.CalculationRevision
            : tag.JobId is int jobId ? await CurrentJobVersionAsync(db, jobId, ct) : null;
        return new CalculationExplanationDetail(WithChain(explanation), versions, currentVersion);
    }

    public async Task<IReadOnlyList<CalculationExplanation>> VersionsAsync(int tagId, CancellationToken ct)
    {
        var latest = store.Latest(tagId);
        var versions = store.Versions(tagId);
        if (versions.Count > 0) return versions;
        if (latest is not null) return [latest];
        var detail = await GetAsync(tagId, ct);
        return detail is null ? [] : detail.Versions;
    }

    private static async Task<long?> CurrentJobVersionAsync(ConfigDbContext db, int jobId, CancellationToken ct)
    {
        var job = await db.CalcJobs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == jobId, ct);
        return job is null ? null : CalculationExplanationBuilder.JobFormulaVersion(job);
    }

    private CalculationExplanation WithChain(CalculationExplanation root)
    {
        var chain = new List<CalculationNodeTrace>();
        var visited = new HashSet<int>();
        void Visit(CalculationExplanation explanation, int depth)
        {
            if (depth > 64 || !visited.Add(explanation.TagId)) return;
            chain.Add(ToNode(explanation));
            foreach (var input in explanation.Inputs)
            {
                var upstream = store.Latest(input.TagId);
                if (upstream is not null) Visit(upstream, depth + 1);
            }
        }
        Visit(root, 0);
        return root with { Chain = chain };
    }

    private static CalculationNodeTrace ToNode(CalculationExplanation explanation) => new(
        explanation.TagId, explanation.Name, explanation.Formula, explanation.FormulaVersion,
        explanation.EvaluatedAtTs, explanation.Value, explanation.Quality, explanation.Simulated,
        explanation.Error, explanation.Inputs);

    private async Task<CalculationExplanation?> BuildNowAsync(Tag tag, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var now = ScadaTime.NowMs();
        if (tag.Kind == TagKind.Calculated)
        {
            var tags = snapshot.Tags.ToDictionary(x => x.Id);
            var devices = snapshot.Devices.ToDictionary(x => x.Id);
            if (!tags.ContainsKey(tag.Id))
            {
                tags = await db.Tags.AsNoTracking().ToDictionaryAsync(x => x.Id, ct);
                devices = await db.Devices.AsNoTracking().ToDictionaryAsync(x => x.Id, ct);
            }
            TagExpression expression;
            try { expression = TagExpression.Compile(tag.Expression); }
            catch (TagExpressionException ex)
            {
                var old = cache.Get(tag.Id);
                return new CalculationExplanation("calculated", tag.Id, tag.Name, tag.Name, tag.Unit,
                    tag.CalculationRevision, tag.Expression, now, old is not null && double.IsFinite(old.Value) ? old.Value : null,
                    TagQuality.Bad, old?.Simulated ?? false, ex.Message, [], ConfigVersion: snapshot.Version);
            }
            var evaluation = CalculationEvaluator.EvaluateWithTrace(tag, expression, tags, devices, cache.Get, now,
                snapshot.LoadedAt, cache.Get(tag.Id), configVersion: snapshot.Version);
            return evaluation.Explanation;
        }
        if (tag.Kind != TagKind.Derived || tag.JobId is not int jobId) return null;
        var job = await db.CalcJobs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == jobId, ct);
        if (job is null) return null;
        CalcJobPublishedSync.UsePublished(job);
        var maxAge = Math.Max(1, job.MaxGapSec) * 1000;
        IReadOnlyList<int> ids;
        try
        {
            ids = job.IsScript ? CalcScript.ParseIds(job.ReadTags).Order().ToArray() : job.InputTagId is int input ? [input] : [];
        }
        catch (TagExpressionException) { ids = []; }
        var allTags = snapshot.Tags.ToDictionary(x => x.Id);
        var traces = new List<CalculationInputTrace>(ids.Count);
        foreach (var id in ids)
        {
            if (!allTags.TryGetValue(id, out var inputTag))
            {
                var found = await db.Tags.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
                if (found is not null) { allTags[id] = found; inputTag = found; }
            }
            var value = cache.Get(id);
            string? treatment = null;
            if (!job.IsScript)
            {
                var good = value is not null && value.Quality == TagQuality.Good && double.IsFinite(value.Value) && now - value.Ts <= maxAge;
                treatment = good ? "Measured" : job.BadQuality switch { BadQualityPolicy.Hold => "Hold", BadQualityPolicy.Zero => "Zero", _ => "Skip" };
            }
            traces.Add(CalculationExplanationBuilder.Input(id, inputTag, value, now, maxAge, treatment));
        }
        var current = cache.Get(tag.Id);
        var zoneId = calendar?.Zone.Id ?? TimeZoneInfo.Local.Id;
        return CalculationExplanationBuilder.ForJob(job, tag.Id, tag, tag.JobOutput ?? tag.Name, traces,
            current is not null && double.IsFinite(current.Value) ? current.Value : null,
            current?.Quality ?? TagQuality.Uncertain, current?.Simulated ?? traces.Any(x => x.Simulated), current?.Error,
            now, zoneId, calendar?.CalendarVersion, null, snapshot.Version);
    }
}
