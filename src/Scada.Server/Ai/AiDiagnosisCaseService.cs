using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Security;
using Scada.Data;

namespace Scada.Server.Ai;

/// <summary>
/// AI 故障诊断闭环存储：诊断案例快照（不可变）、人工回填结果与维修后自动效果验证各存一份 JSON 文件，
/// 目录位于配置库同级的 ai-diagnosis/ 下，不进入配置库也不参与工程导出；同一目录维护可重建的 SQLite 索引
/// （index.db：结构化特征列 + FTS5 全文索引），列表/检索/评测优先走索引而不是逐文件遍历。
/// 预测快照写入后不再改写，回填只新增 outcome 文件；独立评测集（split=evaluation）不参与
/// 历史相似案例检索，也不计入任何复发次数统计，避免闭环学习反过来污染评测指标。
/// </summary>
public sealed class AiDiagnosisCaseService(
    IDbContextFactory<ConfigDbContext> configFactory,
    IOptions<ScadaSettings> options,
    ILogger<AiDiagnosisCaseService>? logger = null,
    IOptions<AiOptions>? aiOptions = null,
    IServiceProvider? services = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly object _syncLock = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly AiDiagnosisCaseIndex _index = new(
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(options.Value.ConfigDbPath))!, "ai-diagnosis", "index.db"), Json, logger);
    private bool _indexReady;

    public string Root => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(options.Value.ConfigDbPath))!, "ai-diagnosis");
    private string CasesRoot => Path.Combine(Root, "cases");
    private string OutcomesRoot => Path.Combine(Root, "outcomes");
    private string VerificationsRoot => Path.Combine(Root, "verifications");

    private long VerificationWindowMs => Math.Max(0, aiOptions?.Value.RepairVerifyWindowMinutes ?? 30) * 60_000L;

    public async Task<AiDiagnosisCitationCheck> ValidateAsync(AiFaultDiagnosisReport report, CancellationToken ct)
    {
        await using var db = await configFactory.CreateDbContextAsync(ct);
        var tagIds = (await db.Tags.AsNoTracking().Select(x => x.Id).ToListAsync(ct)).ToHashSet();
        return AiDiagnosisCitationValidator.Validate(report, tagIds);
    }

    /// <summary>把一次诊断的预测快照校验后落库；引用不合规也照样保存，但把校验结果随快照写入供评测统计。</summary>
    public async Task<AiDiagnosisCase> RecordAsync(AiFaultDiagnosisReport report, AiFaultDiagnosisRequest request,
        string createdBy, CancellationToken ct, string? deviceModel = null)
    {
        var check = await ValidateAsync(report, ct);
        var features = await AiDiagnosisFeatureExtractor.ExtractAsync(report, request.DeviceId, deviceModel, configFactory, ct);
        var now = ScadaTime.NowMs();
        var id = $"DC-{DateTimeOffset.FromUnixTimeMilliseconds(now):yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
        var normalizedRequest = request with { Kind = AiFaultDiagnosisKinds.Normalize(request.Kind) };
        var record = new AiDiagnosisCase(id, now, createdBy, AiDiagnosisCaseTargets.EngineVersion, normalizedRequest.Kind,
            normalizedRequest.Question ?? AiFaultDiagnosisKinds.Title(normalizedRequest.Kind), normalizedRequest, report, check,
            HashReport(report), features);
        EnsureIndex();
        await _writeLock.WaitAsync(ct);
        try
        {
            WriteJson(Path.Combine(CasesRoot, id + ".json"), record);
            _index.UpsertCase(record);
        }
        finally { _writeLock.Release(); }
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

        EnsureIndex();
        await _writeLock.WaitAsync(ct);
        try
        {
            var view = _index.GetCaseView(caseId) ?? throw new KeyNotFoundException($"未找到诊断案例 {caseId}");
            var stored = view.Case;
            if (view.Outcome is not null || File.Exists(OutcomePath(caseId)))
                throw new InvalidOperationException($"诊断案例 {caseId} 已回填，预测快照与回填结果均不可改写");

            var rank = AiDiagnosisCauseMatcher.MatchRank(stored.Report.PossibleCauses, code, actual);
            // 复发统计只累计 training 经验集；独立评测集既不参与他人计数，自己的复发次数也不含本次评测记录。
            var recurrence = _index.CountTrainingRecurrence(AiDiagnosisCauseMatcher.Normalize(code), excludeCaseId: caseId)
                + (split == AiDiagnosisCaseSplits.Training ? 1 : 0);
            var deviceModel = Trim(request.DeviceModel);
            var outcome = new AiDiagnosisOutcome(stored.Id, code, actual, solution, minutes, request.Resolved, split,
                rank, rank == 1, rank is >= 1 and <= 3, recurrence,
                TrimOrNull(request.WorkOrderNumber), TrimOrNull(request.Notes), recordedBy, ScadaTime.NowMs(),
                deviceModel.Length == 0 ? null : deviceModel);
            WriteJson(OutcomePath(caseId), outcome);
            _index.UpsertOutcome(outcome, stored);

            var scheduled = new AiDiagnosisRepairVerification(stored.Id, AiDiagnosisRepairVerificationStatuses.Scheduled, null,
                outcome.RecordedTs, outcome.RecordedTs, outcome.RecordedTs + VerificationWindowMs, null,
                OriginalSymptomCodes: SymptomCodes(stored.Report), EngineVersion: AiDiagnosisCaseTargets.EngineVersion);
            WriteJson(VerificationPath(stored.Id), scheduled);
            _index.UpsertVerification(scheduled);
            logger?.LogInformation("诊断案例 {CaseId} 已回填：根因码 {Code}，命中排名 {Rank}，复发次数 {Recurrence}，已登记维修效果验证",
                stored.Id, code, rank, recurrence);
            return outcome;
        }
        finally { _writeLock.Release(); }
    }

    public AiDiagnosisCaseView? Get(string caseId)
    {
        EnsureIndex();
        return _index.GetCaseView(caseId);
    }

    public IReadOnlyList<AiDiagnosisCaseView> List(int limit = 100, string? kind = null, bool? hasOutcome = null)
    {
        EnsureIndex();
        return _index.ListCases(Math.Clamp(limit, 1, 500), kind, hasOutcome);
    }

    /// <summary>FTS5 全文检索案例（问题、证据、原因、检查步骤、回填原因与解决方案），返回按相关度排序的案例视图。</summary>
    public IReadOnlyList<AiDiagnosisCaseView> Search(string query, int limit = 20, string? kind = null)
    {
        var normalized = Normalize(query);
        if (normalized.Length == 0) return [];
        EnsureIndex();
        return _index.SearchCases(BuildFtsMatch(normalized), normalized, Math.Clamp(limit, 1, 100), kind);
    }

    public IReadOnlyList<AiDiagnosisOutcome> ListOutcomes()
    {
        EnsureIndex();
        var all = _index.ListOutcomes().OrderBy(x => x.RecordedTs).ThenBy(x => x.CaseId, StringComparer.Ordinal).ToList();
        var trainingTotals = all.Where(x => x.Split != AiDiagnosisCaseSplits.Evaluation)
            .GroupBy(x => AiDiagnosisCauseMatcher.Normalize(x.ActualRootCauseCode), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var result = new List<AiDiagnosisOutcome>(all.Count);
        foreach (var outcome in all)
        {
            var key = AiDiagnosisCauseMatcher.Normalize(outcome.ActualRootCauseCode);
            if (outcome.Split == AiDiagnosisCaseSplits.Evaluation)
            {
                // 输出时给出截至当前的 training 复发总数，独立评测记录不进入统计。
                result.Add(outcome with { RecurrenceCount = trainingTotals.GetValueOrDefault(key) });
                continue;
            }
            seen[key] = seen.GetValueOrDefault(key) + 1;
            result.Add(outcome with { RecurrenceCount = seen[key] });
        }
        return result;
    }

    /// <summary>
    /// 历史相似故障检索：同诊断类型、人工确认过、且不属于独立评测集；先经 FTS5 取候选，
    /// 再按“文本二元组重合度 + 故障码匹配 + 设备型号匹配 + 动作特征匹配”加权排序。
    /// </summary>
    public IReadOnlyList<AiDiagnosisHistoricalCase> FindSimilar(AiFaultDiagnosisReport report, int limit = 5)
    {
        EnsureIndex();
        var queryFeatures = AiDiagnosisFeatureExtractor.ExtractForReport(report, configFactory);
        var queryText = QueryText(report);
        var candidates = _index.SimilarCandidates(report.Diagnosis, BuildFtsMatch(queryText), 3000);
        if (candidates.Count == 0) return [];
        var recurrenceByCode = _index.TrainingRecurrenceByCode();
        var scored = new List<(AiDiagnosisHistoricalCase Item, int Score, long Ts)>();
        foreach (var (stored, outcome) in candidates)
        {
            // 双保险：独立评测集永不进入检索候选。
            if (outcome.Split != AiDiagnosisCaseSplits.Training) continue;
            var (score, matched) = ScoreSimilarity(queryText, queryFeatures, stored, outcome);
            if (score <= 0) continue;
            var features = stored.Features ?? AiDiagnosisFeatureExtractor.ExtractFromReport(stored.Report);
            var recurrence = recurrenceByCode.GetValueOrDefault(AiDiagnosisCauseMatcher.Normalize(outcome.ActualRootCauseCode));
            var deviceModel = outcome.DeviceModel ?? features.DeviceModels.FirstOrDefault();
            scored.Add((new AiDiagnosisHistoricalCase(outcome.CaseId, stored.Kind, outcome.ActualRootCauseCode, outcome.ActualRootCause,
                outcome.Solution, outcome.RepairMinutes, recurrence, outcome.RecordedTs, score, matched, deviceModel), score, outcome.RecordedTs));
        }
        return scored.OrderByDescending(x => x.Score).ThenByDescending(x => x.Ts)
            .Take(Math.Clamp(limit, 1, 20)).Select(x => x.Item).ToList();
    }

    /// <summary>相似度评分：文本二元组重合度打底，故障码 +40、设备型号 +25、动作特征 +15，并返回命中特征便于前端解释。</summary>
    public static (int Score, IReadOnlyList<string> MatchedFeatures) ScoreSimilarity(
        string queryText, AiDiagnosisCaseFeatures query, AiDiagnosisCase stored, AiDiagnosisOutcome outcome)
    {
        var score = AiDiagnosisFeatureExtractor.BigramOverlap(queryText,
            Normalize($"{outcome.ActualRootCauseCode} {outcome.ActualRootCause} {outcome.Solution}"));
        var matched = new List<string>();
        var storedFeatures = stored.Features ?? AiDiagnosisFeatureExtractor.ExtractFromReport(stored.Report);

        var storedCodes = new HashSet<string>(storedFeatures.FaultCodes.Select(AiDiagnosisCauseMatcher.Normalize)
            .Where(x => x.Length > 0), StringComparer.Ordinal);
        var actualKey = AiDiagnosisCauseMatcher.Normalize(outcome.ActualRootCauseCode);
        if (actualKey.Length > 0) storedCodes.Add(actualKey);
        foreach (var code in query.FaultCodes)
        {
            var key = AiDiagnosisCauseMatcher.Normalize(code);
            if (key.Length > 0 && storedCodes.Contains(key))
            {
                score += 40;
                matched.Add("fault-code:" + code.Trim());
            }
        }

        var storedModels = new HashSet<string>(storedFeatures.DeviceModels.Select(AiDiagnosisCauseMatcher.Normalize)
            .Where(x => x.Length > 0), StringComparer.Ordinal);
        var outcomeModelKey = AiDiagnosisCauseMatcher.Normalize(outcome.DeviceModel);
        if (outcomeModelKey.Length > 0) storedModels.Add(outcomeModelKey);
        foreach (var model in query.DeviceModels)
        {
            var key = AiDiagnosisCauseMatcher.Normalize(model);
            if (key.Length > 0 && storedModels.Contains(key))
            {
                score += 25;
                matched.Add("device-model:" + model.Trim());
            }
        }

        var storedActions = storedFeatures.ActionFeatures.ToList();
        if (!string.IsNullOrWhiteSpace(outcome.Solution)) storedActions.Add(outcome.Solution);
        foreach (var action in query.ActionFeatures)
        {
            if (!storedActions.Any(x => AiDiagnosisFeatureExtractor.ActionMatches(action, x))) continue;
            score += 15;
            matched.Add("action:" + action.Trim());
        }
        return (score, matched.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    public IReadOnlyList<AiDiagnosisOutcome> ReadAllOutcomes()
    {
        EnsureIndex();
        return _index.ListOutcomes();
    }

    /// <summary>
    /// 按存储的预测快照与回填结果计算验收指标。split 缺省为 evaluation（独立评测集）；
    /// 需要看经验集传 training，只有显式传 all 才汇总全部回填结果。
    /// </summary>
    public AiDiagnosisEvaluation Evaluate(string? split = null)
    {
        var normalizedSplit = AiDiagnosisEvaluationSplits.Normalize(split);
        if (!AiDiagnosisEvaluationSplits.IsKnown(normalizedSplit))
            throw new ArgumentException("split 只能是 evaluation、training 或 all");
        EnsureIndex();
        var rows = _index.ListCaseOutcomes();
        var evaluated = normalizedSplit == AiDiagnosisEvaluationSplits.All
            ? rows
            : rows.Where(x => x.Outcome.Split == normalizedSplit).ToList();
        var totalCases = _index.CountCases();
        var top1 = evaluated.Count(x => x.Outcome.Top1Hit);
        var top3 = evaluated.Count(x => x.Outcome.Top3Hit);
        var badCitation = evaluated.Count(x => !x.Case.CitationCheck.Passed);
        var untraceableCauses = evaluated.Sum(x => x.Case.CitationCheck.Violations.Count(v => v.Code == AiDiagnosisCitationValidator.CauseWithoutEvidence));
        double? top1Rate = evaluated.Count == 0 ? null : Math.Round(top1 * 100.0 / evaluated.Count, 2);
        double? top3Rate = evaluated.Count == 0 ? null : Math.Round(top3 * 100.0 / evaluated.Count, 2);
        var traceability = evaluated.Count == 0 ? 0 : Math.Round((evaluated.Count - badCitation) * 100.0 / evaluated.Count, 2);
        static AiDiagnosisKindMetrics Metrics(IReadOnlyList<AiDiagnosisCaseOutcomeRow> group)
        {
            var cases = group.Count;
            var hits1 = group.Count(x => x.Outcome.Top1Hit);
            var hits3 = group.Count(x => x.Outcome.Top3Hit);
            return new AiDiagnosisKindMetrics(cases, hits1, hits3,
                cases == 0 ? null : Math.Round(hits1 * 100.0 / cases, 2),
                cases == 0 ? null : Math.Round(hits3 * 100.0 / cases, 2));
        }
        Dictionary<string, AiDiagnosisKindMetrics> GroupBy(Func<AiDiagnosisCaseOutcomeRow, string> key) =>
            evaluated.GroupBy(x => string.IsNullOrWhiteSpace(key(x)) ? "unknown" : key(x), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => Metrics(g.ToList()), StringComparer.OrdinalIgnoreCase);
        var byKind = GroupBy(x => x.Case.Kind);
        var byDeviceType = GroupBy(x => x.DeviceType);
        var byEngineVersion = GroupBy(x => x.EngineVersion);
        return new AiDiagnosisEvaluation(totalCases, evaluated.Count, top1, top3, top1Rate, top3Rate, badCitation, untraceableCauses,
            traceability, 0, AiDiagnosisCaseTargets.Top1Rate * 100, AiDiagnosisCaseTargets.Top3Rate * 100, AiDiagnosisCaseTargets.SampleSize,
            evaluated.Count >= AiDiagnosisCaseTargets.SampleSize && top1Rate >= AiDiagnosisCaseTargets.Top1Rate * 100,
            evaluated.Count >= AiDiagnosisCaseTargets.SampleSize && top3Rate >= AiDiagnosisCaseTargets.Top3Rate * 100,
            evaluated.Count >= AiDiagnosisCaseTargets.SampleSize,
            AiDiagnosisCaseTargets.EngineVersion, ScadaTime.NowMs(), byKind, normalizedSplit,
            _index.CountEvaluationLeaks(), byDeviceType, byEngineVersion);
    }

    public AiDiagnosisRepairVerification? GetRepairVerification(string caseId)
    {
        EnsureIndex();
        return _index.GetCaseView(caseId)?.Verification;
    }

    /// <summary>到期需要自动执行效果验证的案例（由后台任务轮询调用）。</summary>
    public IReadOnlyList<string> ListDueRepairVerifications(long now, int limit = 20)
    {
        if (!Directory.Exists(Root)) return [];
        EnsureIndex();
        return _index.DueVerificationCaseIds(now, Math.Clamp(limit, 1, 100));
    }

    /// <summary>
    /// 执行维修后效果验证：以回填时刻为起点、按同一诊断类型与范围重跑维修后观察窗口，判断原故障征兆是否消失。
    /// dueOnly=true 供后台任务使用（未到观察期末或已有结论时只返回现状）；手动立即验证传 false。
    /// 全程只读诊断，只写验证记录，不产生任何控制请求或网关命令。
    /// </summary>
    public async Task<AiDiagnosisRepairVerification> VerifyRepairAsync(string caseId, CancellationToken ct, bool dueOnly = false)
    {
        EnsureIndex();
        var view = _index.GetCaseView(caseId) ?? throw new KeyNotFoundException($"未找到诊断案例 {caseId}");
        var stored = view.Case;
        var outcome = view.Outcome ?? throw new InvalidOperationException("该诊断案例尚未回填维修结果，无法验证维修效果");
        var verification = view.Verification;
        if (verification is null)
        {
            verification = new AiDiagnosisRepairVerification(stored.Id, AiDiagnosisRepairVerificationStatuses.Scheduled, null,
                outcome.RecordedTs, outcome.RecordedTs, outcome.RecordedTs + VerificationWindowMs, null,
                OriginalSymptomCodes: SymptomCodes(stored.Report), EngineVersion: AiDiagnosisCaseTargets.EngineVersion);
            await PersistVerificationAsync(verification, ct);
        }
        var now = ScadaTime.NowMs();
        if (dueOnly && (now < verification.WindowTo || AiDiagnosisRepairVerificationStatuses.IsSettled(verification.Status)))
            return verification;
        if (services is null || services.GetService<AccessModelProvider>() is not { } accessModels)
            throw new InvalidOperationException("未配置诊断服务，无法执行维修效果验证");

        var to = dueOnly ? verification.WindowTo : Math.Min(now, verification.WindowTo);
        if (to <= verification.WindowFrom) to = Math.Max(now, verification.WindowFrom + 1);
        var postRequest = stored.Request with
        {
            Kind = stored.Kind,
            From = verification.WindowFrom.ToString(CultureInfo.InvariantCulture),
            To = to.ToString(CultureInfo.InvariantCulture),
            Date = null, Shift = null, CompareShift = null, ShiftId = null, CompareShiftId = null, CompareFrom = null, CompareTo = null
        };
        AiDiagnosisRepairVerification updated;
        try
        {
            var model = await accessModels.GetAsync(ct);
            var access = new AccessContext(null, [new AccessGrant(Permission.View, null)], model);
            var result = await AiFaultDiagnosis.RunAsync(postRequest, access, services, ct);
            if (result.Report is not { } postReport)
            {
                updated = verification with
                {
                    Status = AiDiagnosisRepairVerificationStatuses.Failed, Effective = null, VerifiedTs = now,
                    PostVerdict = null, Summary = result.Error ?? "诊断重跑失败", PersistedSymptomCodes = []
                };
            }
            else
            {
                var (status, effective, summary, persisted) = ClassifyRepairEffect(postReport);
                updated = verification with
                {
                    Status = status, Effective = effective, VerifiedTs = now, PostVerdict = postReport.Verdict,
                    Summary = summary, PersistedSymptomCodes = persisted
                };
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "AI 诊断案例 {CaseId} 维修效果验证失败", caseId);
            updated = verification with
            {
                Status = AiDiagnosisRepairVerificationStatuses.Failed, Effective = null, VerifiedTs = now,
                Summary = "维修效果验证执行失败：" + ex.Message, PersistedSymptomCodes = []
            };
        }
        await PersistVerificationAsync(updated, ct);
        logger?.LogInformation("AI 诊断案例 {CaseId} 维修效果验证完成：{Status}", caseId, updated.Status);
        return updated;
    }

    private async Task PersistVerificationAsync(AiDiagnosisRepairVerification verification, CancellationToken ct)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            WriteJson(VerificationPath(verification.CaseId), verification);
            _index.UpsertVerification(verification);
        }
        finally { _writeLock.Release(); }
    }

    private static (string Status, bool? Effective, string Summary, IReadOnlyList<string> Persisted) ClassifyRepairEffect(AiFaultDiagnosisReport post)
    {
        var symptoms = post.Findings.Where(f => f.Severity is "critical" or "warning")
            .Select(f => f.Code).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (post.Verdict == "answered")
        {
            if (symptoms.Count == 0)
                return (AiDiagnosisRepairVerificationStatuses.Effective, true,
                    "维修后观察窗口内未再出现严重/警告类故障征兆。" + post.Summary, []);
            return (AiDiagnosisRepairVerificationStatuses.NotEffective, false,
                $"维修后观察窗口内仍存在故障征兆：{string.Join("、", symptoms)}。" + post.Summary, symptoms);
        }
        if (post.Verdict == "insufficient_data")
        {
            if (post.Findings.Any(f => string.Equals(f.Code, "no_alarms", StringComparison.OrdinalIgnoreCase)))
                return (AiDiagnosisRepairVerificationStatuses.Effective, true,
                    "维修后观察窗口内没有报警记录（no_alarms），未观察到原报警复发；若报警规则或采集缺失，该结论可能偏乐观。", []);
            return (AiDiagnosisRepairVerificationStatuses.Inconclusive, null,
                "维修后观察窗口数据不足，无法判定维修效果：" + post.Summary, []);
        }
        return (AiDiagnosisRepairVerificationStatuses.Inconclusive, null,
            "维修后观察窗口无法判定维修效果：" + post.Summary, []);
    }

    private static List<string> SymptomCodes(AiFaultDiagnosisReport report) =>
        report.Findings.Where(f => f.Severity is "critical" or "warning")
            .Select(f => f.Code).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private void EnsureIndex()
    {
        if (_indexReady) return;
        lock (_syncLock)
        {
            if (_indexReady) return;
            _index.EnsureSchema();
            var caseFiles = EnumerateJson(CasesRoot).ToList();
            var outcomeFiles = EnumerateJson(OutcomesRoot).ToList();
            var verificationFiles = EnumerateJson(VerificationsRoot).ToList();
            if (_index.NeedsRebuild(caseFiles.Count, outcomeFiles.Count, verificationFiles.Count))
            {
                var cases = caseFiles.Select(file => ReadJson<AiDiagnosisCase>(file)).Where(x => x is not null)
                    .Select(x => x!.Features is null ? x with { Features = AiDiagnosisFeatureExtractor.ExtractFromReport(x.Report) } : x).ToList();
                var outcomes = outcomeFiles.Select(file => ReadJson<AiDiagnosisOutcome>(file)).Where(x => x is not null).Select(x => x!).ToList();
                var verifications = verificationFiles.Select(file => ReadJson<AiDiagnosisRepairVerification>(file)).Where(x => x is not null).Select(x => x!).ToList();
                _index.Rebuild(cases, outcomes, verifications);
                logger?.LogInformation("AI 诊断索引已从 JSON 案例重建：案例 {Cases}，回填 {Outcomes}，验证 {Verifications}",
                    cases.Count, outcomes.Count, verifications.Count);
            }
            _indexReady = true;
        }
    }

    private string VerificationPath(string caseId) => Path.Combine(VerificationsRoot, SafeId(caseId) + ".json");
    private string OutcomePath(string caseId) => Path.Combine(OutcomesRoot, SafeId(caseId) + ".json");
    private static string SafeId(string caseId) => string.Concat(caseId.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_'));

    private static string HashReport(AiFaultDiagnosisReport report) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(report, Json)))).ToLowerInvariant();

    private static string Trim(string? value) => string.IsNullOrWhiteSpace(value) ? "" : value.Trim();
    private static string? TrimOrNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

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
        var builder = new StringBuilder(text.Length);
        foreach (var ch in text) if (char.IsLetterOrDigit(ch)) builder.Append(char.ToLowerInvariant(ch));
        return builder.ToString();
    }

    /// <summary>把规范化文本拆成去重三元组，拼成 FTS5 trigram 可用的 OR 短语查询；少于 3 字符返回 null 走 LIKE。</summary>
    internal static string? BuildFtsMatch(string normalizedText)
    {
        if (normalizedText.Length < 3) return null;
        var grams = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i + 3 <= normalizedText.Length && grams.Count < 24; i++)
        {
            var gram = normalizedText.Substring(i, 3);
            if (seen.Add(gram)) grams.Add(gram);
        }
        return grams.Count == 0 ? null : string.Join(" OR ", grams.Select(g => "\"" + g + "\""));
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