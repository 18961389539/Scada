using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;

namespace Scada.Server.Ai;

/// <summary>
/// AI 故障诊断闭环存储：诊断案例快照（不可变）与人工回填结果各存一份 JSON 文件，
/// 目录位于配置库同级的 ai-diagnosis/ 下，不进入配置库也不参与工程导出。
/// 预测快照写入后不再改写，回填只新增 outcome 文件；独立评测集（split=evaluation）不参与
/// 历史相似案例检索，避免闭环学习反过来污染评测指标。
/// </summary>
public sealed class AiDiagnosisCaseService(
    IDbContextFactory<ConfigDbContext> configFactory,
    IOptions<ScadaSettings> options,
    ILogger<AiDiagnosisCaseService>? logger = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public string Root => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(options.Value.ConfigDbPath))!, "ai-diagnosis");
    private string CasesRoot => Path.Combine(Root, "cases");
    private string OutcomesRoot => Path.Combine(Root, "outcomes");

    public async Task<AiDiagnosisCitationCheck> ValidateAsync(AiFaultDiagnosisReport report, CancellationToken ct)
    {
        await using var db = await configFactory.CreateDbContextAsync(ct);
        var tagIds = (await db.Tags.AsNoTracking().Select(x => x.Id).ToListAsync(ct)).ToHashSet();
        return AiDiagnosisCitationValidator.Validate(report, tagIds);
    }

    /// <summary>把一次诊断的预测快照校验后落库；引用不合规也照样保存，但把校验结果随快照写入供评测统计。</summary>
    public async Task<AiDiagnosisCase> RecordAsync(AiFaultDiagnosisReport report, AiFaultDiagnosisRequest request,
        string createdBy, CancellationToken ct)
    {
        var check = await ValidateAsync(report, ct);
        var now = ScadaTime.NowMs();
        var id = $"DC-{DateTimeOffset.FromUnixTimeMilliseconds(now):yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
        var normalizedRequest = request with { Kind = AiFaultDiagnosisKinds.Normalize(request.Kind) };
        var record = new AiDiagnosisCase(id, now, createdBy, AiDiagnosisCaseTargets.EngineVersion, normalizedRequest.Kind,
            normalizedRequest.Question ?? AiFaultDiagnosisKinds.Title(normalizedRequest.Kind), normalizedRequest, report, check,
            HashReport(report));
        WriteJson(Path.Combine(CasesRoot, id + ".json"), record);
        return record;
    }

    public async Task<AiDiagnosisOutcome> RecordOutcomeAsync(string caseId, AiDiagnosisOutcomeRequest request,
        string recordedBy, CancellationToken ct)
    {
        if (!request.Confirmed) throw new ArgumentException("回填结果必须经过人工确认（confirmed=true）");
        var code = (request.ActualRootCauseCode ?? string.Empty).Trim();
        var actual = (request.ActualRootCause ?? string.Empty).Trim();
        var solution = (request.Solution ?? string.Empty).Trim();
        if (code.Length == 0) throw new ArgumentException("请填写实际根因码");
        if (code.Length > 120) throw new ArgumentException("根因码长度不能超过 120 个字符");
        if (actual.Length == 0) throw new ArgumentException("请填写实际维修原因");
        if (solution.Length == 0) throw new ArgumentException("请填写最终解决方案");
        if (request.RepairMinutes is not int minutes || minutes < 0 || minutes > 60 * 24 * 30)
            throw new ArgumentException("维修耗时（分钟）须为 0 到 43200 之间的整数");
        var split = string.IsNullOrWhiteSpace(request.Split) ? AiDiagnosisCaseSplits.Training : request.Split.Trim().ToLowerInvariant();
        if (!AiDiagnosisCaseSplits.IsKnown(split)) throw new ArgumentException("split 只能是 training 或 evaluation");

        var stored = ReadJson<AiDiagnosisCase>(Path.Combine(CasesRoot, SafeId(caseId) + ".json"))
            ?? throw new KeyNotFoundException($"未找到诊断案例 {caseId}");
        if (File.Exists(OutcomePath(caseId))) throw new InvalidOperationException($"诊断案例 {caseId} 已回填，预测快照与回填结果均不可改写");

        var rank = AiDiagnosisCauseMatcher.MatchRank(stored.Report.PossibleCauses, code, actual);
        var recurrence = CountRecurrence(code, excludeCaseId: caseId) + 1;
        var outcome = new AiDiagnosisOutcome(stored.Id, code, actual, solution, minutes, request.Resolved, split,
            rank, rank == 1, rank is >= 1 and <= 3, recurrence,
            Trim(request.WorkOrderNumber), Trim(request.Notes), recordedBy, ScadaTime.NowMs());
        WriteJson(OutcomePath(caseId), outcome);
        logger?.LogInformation("诊断案例 {CaseId} 已回填：根因码 {Code}，命中排名 {Rank}，复发次数 {Recurrence}",
            stored.Id, code, rank, recurrence);
        return outcome;
    }

    public AiDiagnosisCaseView? Get(string caseId)
    {
        var stored = ReadJson<AiDiagnosisCase>(Path.Combine(CasesRoot, SafeId(caseId) + ".json"));
        return stored is null ? null : new AiDiagnosisCaseView(stored, ReadJson<AiDiagnosisOutcome>(OutcomePath(stored.Id)));
    }

    public IReadOnlyList<AiDiagnosisCaseView> List(int limit = 100, string? kind = null, bool? hasOutcome = null)
    {
        limit = Math.Clamp(limit, 1, 500);
        var outcomes = ReadAllOutcomes().ToDictionary(x => x.CaseId, StringComparer.Ordinal);
        var result = new List<AiDiagnosisCaseView>();
        foreach (var file in EnumerateJson(CasesRoot))
        {
            var stored = ReadJson<AiDiagnosisCase>(file);
            if (stored is null) continue;
            if (!string.IsNullOrWhiteSpace(kind) && !string.Equals(stored.Kind, kind, StringComparison.OrdinalIgnoreCase)) continue;
            outcomes.TryGetValue(stored.Id, out var outcome);
            if (hasOutcome is bool wanted && wanted != (outcome is not null)) continue;
            result.Add(new AiDiagnosisCaseView(stored, outcome));
        }
        return result.OrderByDescending(x => x.Case.CreatedTs).ThenByDescending(x => x.Case.Id, StringComparer.Ordinal).Take(limit).ToList();
    }

    public IReadOnlyList<AiDiagnosisOutcome> ListOutcomes()
    {
        var all = ReadAllOutcomes().OrderBy(x => x.RecordedTs).ThenBy(x => x.CaseId, StringComparer.Ordinal).ToList();
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var result = new List<AiDiagnosisOutcome>(all.Count);
        foreach (var outcome in all)
        {
            var key = AiDiagnosisCauseMatcher.Normalize(outcome.ActualRootCauseCode);
            seen[key] = seen.GetValueOrDefault(key) + 1;
            // 输出时给出截至当前的总复发次数，而不是回填当时的快照，便于页面看到最新累计。
            result.Add(outcome with { RecurrenceCount = seen[key] });
        }
        return result;
    }

    /// <summary>历史相似故障检索：同诊断类型、人工确认过、且不属于独立评测集；按文本二元组重合度排序。</summary>
    public IReadOnlyList<AiDiagnosisHistoricalCase> FindSimilar(AiFaultDiagnosisReport report, int limit = 5)
    {
        if (!Directory.Exists(OutcomesRoot)) return [];
        var cases = new Dictionary<string, AiDiagnosisCase>(StringComparer.Ordinal);
        foreach (var file in EnumerateJson(CasesRoot))
        {
            var stored = ReadJson<AiDiagnosisCase>(file);
            if (stored is not null) cases[stored.Id] = stored;
        }
        var outcomes = ReadAllOutcomes();
        if (outcomes.Count == 0) return [];
        var recurrenceByCode = outcomes
            .GroupBy(x => AiDiagnosisCauseMatcher.Normalize(x.ActualRootCauseCode))
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var query = QueryText(report);
        var scored = new List<(AiDiagnosisHistoricalCase Item, int Score, long Ts)>();
        foreach (var outcome in outcomes)
        {
            if (outcome.Split == AiDiagnosisCaseSplits.Evaluation) continue;
            if (!cases.TryGetValue(outcome.CaseId, out var stored)) continue;
            if (!string.Equals(stored.Kind, report.Diagnosis, StringComparison.OrdinalIgnoreCase)) continue;
            var score = BigramOverlap(query, Normalize($"{outcome.ActualRootCauseCode} {outcome.ActualRootCause} {outcome.Solution}"));
            if (score == 0) continue;
            var recurrence = recurrenceByCode.GetValueOrDefault(AiDiagnosisCauseMatcher.Normalize(outcome.ActualRootCauseCode));
            scored.Add((new AiDiagnosisHistoricalCase(outcome.CaseId, stored.Kind, outcome.ActualRootCauseCode, outcome.ActualRootCause,
                outcome.Solution, outcome.RepairMinutes, recurrence, outcome.RecordedTs), score, outcome.RecordedTs));
        }
        return scored.OrderByDescending(x => x.Score).ThenByDescending(x => x.Ts)
            .Take(Math.Clamp(limit, 1, 20)).Select(x => x.Item).ToList();
    }

    public IReadOnlyList<AiDiagnosisOutcome> ReadAllOutcomes()
    {
        var list = new List<AiDiagnosisOutcome>();
        foreach (var file in EnumerateJson(OutcomesRoot))
        {
            var outcome = ReadJson<AiDiagnosisOutcome>(file);
            if (outcome is not null) list.Add(outcome);
        }
        return list;
    }

    /// <summary>按存储的预测快照与回填结果计算验收指标；split 非空时只统计该分集（推荐 evaluation）。</summary>
    public AiDiagnosisEvaluation Evaluate(string? split = null)
    {
        var outcomes = ReadAllOutcomes();
        if (!string.IsNullOrWhiteSpace(split)) outcomes = outcomes.Where(x => x.Split == split.Trim().ToLowerInvariant()).ToList();
        var evaluated = new List<(AiDiagnosisCase Case, AiDiagnosisOutcome Outcome)>();
        foreach (var outcome in outcomes)
        {
            var stored = ReadJson<AiDiagnosisCase>(Path.Combine(CasesRoot, SafeId(outcome.CaseId) + ".json"));
            if (stored is not null) evaluated.Add((stored, outcome));
        }
        var totalCases = EnumerateJson(CasesRoot).Count();
        var top1 = evaluated.Count(x => x.Outcome.Top1Hit);
        var top3 = evaluated.Count(x => x.Outcome.Top3Hit);
        var badCitation = evaluated.Count(x => !x.Case.CitationCheck.Passed);
        var untraceableCauses = evaluated.Sum(x => x.Case.CitationCheck.Violations.Count(v => v.Code == AiDiagnosisCitationValidator.CauseWithoutEvidence));
        double? top1Rate = evaluated.Count == 0 ? null : Math.Round(top1 * 100.0 / evaluated.Count, 2);
        double? top3Rate = evaluated.Count == 0 ? null : Math.Round(top3 * 100.0 / evaluated.Count, 2);
        var traceability = evaluated.Count == 0 ? 0 : Math.Round((evaluated.Count - badCitation) * 100.0 / evaluated.Count, 2);
        var byKind = evaluated.GroupBy(x => x.Case.Kind, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => new AiDiagnosisKindMetrics(g.Count(), g.Count(x => x.Outcome.Top1Hit), g.Count(x => x.Outcome.Top3Hit),
                g.Count() == 0 ? null : Math.Round(g.Count(x => x.Outcome.Top1Hit) * 100.0 / g.Count(), 2),
                g.Count() == 0 ? null : Math.Round(g.Count(x => x.Outcome.Top3Hit) * 100.0 / g.Count(), 2)), StringComparer.OrdinalIgnoreCase);
        return new AiDiagnosisEvaluation(totalCases, evaluated.Count, top1, top3, top1Rate, top3Rate, badCitation, untraceableCauses,
            traceability, 0, AiDiagnosisCaseTargets.Top1Rate * 100, AiDiagnosisCaseTargets.Top3Rate * 100, AiDiagnosisCaseTargets.SampleSize,
            evaluated.Count >= AiDiagnosisCaseTargets.SampleSize && top1Rate >= AiDiagnosisCaseTargets.Top1Rate * 100,
            evaluated.Count >= AiDiagnosisCaseTargets.SampleSize && top3Rate >= AiDiagnosisCaseTargets.Top3Rate * 100,
            evaluated.Count >= AiDiagnosisCaseTargets.SampleSize,
            AiDiagnosisCaseTargets.EngineVersion, ScadaTime.NowMs(), byKind);
    }

    private int CountRecurrence(string code, string excludeCaseId)
    {
        var key = AiDiagnosisCauseMatcher.Normalize(code);
        if (key.Length == 0) return 0;
        return ReadAllOutcomes().Count(x => x.CaseId != excludeCaseId && AiDiagnosisCauseMatcher.Normalize(x.ActualRootCauseCode) == key);
    }

    private string OutcomePath(string caseId) => Path.Combine(OutcomesRoot, SafeId(caseId) + ".json");
    private static string SafeId(string caseId) => string.Concat(caseId.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_'));

    private static string HashReport(AiFaultDiagnosisReport report) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(report, Json)))).ToLowerInvariant();

    private static string Trim(string? value) => string.IsNullOrWhiteSpace(value) ? "" : value.Trim();

    private static string QueryText(AiFaultDiagnosisReport report)
    {
        var builder = new StringBuilder();
        builder.Append(report.Question).Append(' ').Append(report.Summary);
        foreach (var finding in report.Findings) builder.Append(' ').Append(finding.Title).Append(' ').Append(finding.Detail);
        foreach (var cause in report.PossibleCauses) builder.Append(' ').Append(cause.Cause);
        return Normalize(builder.ToString());
    }

    private static string Normalize(string text)
    {
        var builder = new StringBuilder();
        foreach (var ch in text) if (char.IsLetterOrDigit(ch)) builder.Append(char.ToLowerInvariant(ch));
        return builder.ToString();
    }

    private static int BigramOverlap(string left, string right)
    {
        if (left.Length < 2 || right.Length < 2) return 0;
        var grams = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < right.Length - 1; i++) grams.Add(right.Substring(i, 2));
        var overlap = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < left.Length - 1; i++)
        {
            var gram = left.Substring(i, 2);
            if (grams.Contains(gram)) overlap.Add(gram);
        }
        return overlap.Count;
    }

    private static IEnumerable<string> EnumerateJson(string directory)
    {
        if (!Directory.Exists(directory)) return [];
        return Directory.EnumerateFiles(directory, "*.json").OrderBy(x => x, StringComparer.Ordinal).ToList();
    }

    private T? ReadJson<T>(string path) where T : class
    {
        if (!File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json); }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "读取诊断闭环文件失败：{Path}", path);
            return null;
        }
    }

    private static void WriteJson<T>(string path, T value)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var temp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(value, Json));
        File.Move(temp, path, true);
    }
}
