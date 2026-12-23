namespace Scada.Server.Ai;

// 评审项 23 闭环（经验回流）：一次诊断的"预测快照"落库后不可变，
// 人工回填（实际原因、方案、耗时、是否解决）另存一份并自动计算命中排名，
// 由此得到可审计的 Top1/Top3 与引用合规指标；独立评测集标记为 evaluation，永不回流进检索候选。

public static class AiDiagnosisCaseSplits
{
    /// <summary>独立测试集：只用于评测，不作为历史相似案例返回给诊断。</summary>
    public const string Evaluation = "evaluation";
    /// <summary>训练/经验集：人工确认后可被检索为历史相似案例。</summary>
    public const string Training = "training";

    public static bool IsKnown(string? split) => split is Training or Evaluation;
}

/// <summary>评测接口可选分集：默认 evaluation（独立评测集），training 只看经验集，all 才汇总全部。</summary>
public static class AiDiagnosisEvaluationSplits
{
    public const string All = "all";

    public static string Normalize(string? split) =>
        string.IsNullOrWhiteSpace(split) ? AiDiagnosisCaseSplits.Evaluation : split.Trim().ToLowerInvariant();

    public static bool IsKnown(string? split) => split is AiDiagnosisCaseSplits.Training or AiDiagnosisCaseSplits.Evaluation or All;
}

public static class AiDiagnosisCaseTargets
{
    public const double Top1Rate = 0.65;
    public const double Top3Rate = 0.85;
    public const int SampleSize = 100;

    public static string EngineVersion => $"{Scada.Core.Versioning.ProductVersion.Current}+diag-v1";
}

/// <summary>诊断案例的不可变快照：保存 AI 当时的原始判断、证据、引用校验结果与报告指纹。</summary>
public sealed record AiDiagnosisCase(
    string Id,
    long CreatedTs,
    string CreatedBy,
    string EngineVersion,
    string Kind,
    string Question,
    AiFaultDiagnosisRequest Request,
    AiFaultDiagnosisReport Report,
    AiDiagnosisCitationCheck CitationCheck,
    string ReportSha256,
    AiDiagnosisCaseFeatures? Features = null);

/// <summary>
/// 案例创建时从配置库快照的结构化检索特征：设备类型/型号来自资产台账（无台账时设备类型回退为协议名），
/// 故障码来自诊断引擎给出的原因编码（如报警规则 Key / 停机原因编码），动作特征来自建议检查步骤。
/// </summary>
public sealed record AiDiagnosisCaseFeatures(
    IReadOnlyList<string> DeviceTypes,
    IReadOnlyList<string> DeviceModels,
    IReadOnlyList<string> FaultCodes,
    IReadOnlyList<string> ActionFeatures);

public sealed record AiDiagnosisCitationViolation(string Code, string Detail, string? EvidenceId = null, string? Owner = null);

/// <summary>引用合规校验结果：被引用的证据必须存在、可回查，且提到的测点必须真实存在。</summary>
public sealed record AiDiagnosisCitationCheck(bool Passed, int EvidenceCount, int ViolationCount, IReadOnlyList<AiDiagnosisCitationViolation> Violations);

/// <summary>
/// 人工回填结果。MatchedRank/Top1Hit/Top3Hit 由服务端按预测快照自动计算，回填请求里不接受人工指定。
/// RecurrenceCount 为回填时相同规范化根因码的历史发生次数（含本次）。
/// </summary>
public sealed record AiDiagnosisOutcome(
    string CaseId,
    string ActualRootCauseCode,
    string ActualRootCause,
    string Solution,
    int RepairMinutes,
    bool Resolved,
    string Split,
    int? MatchedRank,
    bool Top1Hit,
    bool Top3Hit,
    int RecurrenceCount,
    string? WorkOrderNumber,
    string? Notes,
    string RecordedBy,
    long RecordedTs,
    string? DeviceModel = null);

public sealed record AiDiagnosisCaseView(
    AiDiagnosisCase Case,
    AiDiagnosisOutcome? Outcome,
    AiDiagnosisRepairVerification? Verification = null);

/// <summary>维修后自动效果验证状态：scheduled 待观察期满；effective 未再观察到故障；not-effective 故障仍在；inconclusive 数据不足；failed 重跑失败。</summary>
public static class AiDiagnosisRepairVerificationStatuses
{
    public const string Scheduled = "scheduled";
    public const string Effective = "effective";
    public const string NotEffective = "not-effective";
    public const string Inconclusive = "inconclusive";
    public const string Failed = "failed";

    public static bool IsSettled(string? status) => status is Effective or NotEffective or Inconclusive or Failed;
}

/// <summary>
/// 维修结果回填后的自动效果验证：回填时登记观察窗口 [WindowFrom, WindowTo]，到期后由后台任务
/// 用同一诊断类型/范围只读重跑维修后窗口，对比原报告与重跑报告的征兆是否消失；只写验证记录，不触发任何控制。
/// </summary>
public sealed record AiDiagnosisRepairVerification(
    string CaseId,
    string Status,
    bool? Effective,
    long ScheduledTs,
    long WindowFrom,
    long WindowTo,
    long? VerifiedTs,
    string? PostVerdict = null,
    string? Summary = null,
    IReadOnlyList<string>? OriginalSymptomCodes = null,
    IReadOnlyList<string>? PersistedSymptomCodes = null,
    string? EngineVersion = null);

/// <summary>诊断报告里附带的历史相似故障（只列人工确认、且不在独立评测集里的案例）。</summary>
public sealed record AiDiagnosisHistoricalCase(
    string CaseId,
    string Kind,
    string ActualRootCauseCode,
    string ActualRootCause,
    string Solution,
    int RepairMinutes,
    int RecurrenceCount,
    long RecordedTs,
    int SimilarityScore = 0,
    IReadOnlyList<string>? MatchedFeatures = null,
    string? DeviceModel = null);

public sealed record AiDiagnosisKindMetrics(int Cases, int Top1Hits, int Top3Hits, double? Top1Rate, double? Top3Rate);

public sealed record AiDiagnosisEvaluation(
    int TotalCases,
    int EvaluatedCases,
    int Top1Hits,
    int Top3Hits,
    double? Top1Rate,
    double? Top3Rate,
    int CitationViolationCases,
    int UntraceableCauseCount,
    double TraceabilityRate,
    int ControlActionCount,
    double Top1Target,
    double Top3Target,
    int SampleTarget,
    bool MeetsTop1Target,
    bool MeetsTop3Target,
    bool MeetsSampleTarget,
    string EngineVersion,
    long DataAsOf,
    IReadOnlyDictionary<string, AiDiagnosisKindMetrics> ByKind,
    string Split = AiDiagnosisCaseSplits.Evaluation,
    int EvaluationLeakCount = 0,
    IReadOnlyDictionary<string, AiDiagnosisKindMetrics>? ByDeviceType = null,
    IReadOnlyDictionary<string, AiDiagnosisKindMetrics>? ByEngineVersion = null);

public sealed record AiDiagnosisCaseCreateRequest(
    string Kind,
    string? Question = null,
    int? LineId = null,
    int? AreaId = null,
    string? LineKeyword = null,
    string? From = null,
    string? To = null,
    string? Date = null,
    string? Shift = null,
    string? CompareShift = null,
    int? ShiftId = null,
    int? CompareShiftId = null,
    string? CompareFrom = null,
    string? CompareTo = null,
    int? DeviceId = null,
    int[]? TagIds = null,
    int? Top = null,
    int? BucketMinutes = null,
    string? DeviceModel = null);

public sealed record AiDiagnosisOutcomeRequest(
    string? ActualRootCauseCode,
    string? ActualRootCause,
    string? Solution,
    int? RepairMinutes,
    bool Resolved,
    bool Confirmed,
    string? Split = null,
    string? WorkOrderNumber = null,
    string? Notes = null,
    string? DeviceModel = null);

/// <summary>引用合规校验：只读纯函数，供落库前门禁与测试直接调用。</summary>
public static class AiDiagnosisCitationValidator
{
    public const string MissingEvidence = "missing-evidence";
    public const string EmptyEvidence = "empty-evidence";
    public const string DuplicateEvidenceId = "duplicate-evidence-id";
    public const string CauseWithoutEvidence = "cause-without-evidence";
    public const string UntraceableEvidence = "untraceable-evidence";
    public const string IncompleteRecordRef = "incomplete-record-ref";
    public const string UnknownTag = "unknown-tag";

    public static AiDiagnosisCitationCheck Validate(AiFaultDiagnosisReport report, IReadOnlySet<int>? knownTagIds = null)
    {
        var violations = new List<AiDiagnosisCitationViolation>();
        var evidenceIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var evidence in report.Evidence)
        {
            if (string.IsNullOrWhiteSpace(evidence.Id))
            {
                violations.Add(new(EmptyEvidence, "证据缺少编号", Owner: "evidence"));
                continue;
            }
            if (!evidenceIds.Add(evidence.Id))
                violations.Add(new(EmptyEvidence, $"证据编号重复：{evidence.Id}", evidence.Id, "evidence"));

            var hasRecord = !string.IsNullOrWhiteSpace(evidence.RecordType);
            var hasRecords = evidence.Records is { Count: > 0 };
            var hasPath = !string.IsNullOrWhiteSpace(evidence.UiPath) || !string.IsNullOrWhiteSpace(evidence.ApiPath);
            if (!hasRecord && !hasRecords && !hasPath)
                violations.Add(new(UntraceableEvidence, $"证据 {evidence.Id} 没有原始记录引用或回查入口：{evidence.Statement}", evidence.Id, "evidence"));

            // 引擎的聚合证据会用 RecordType 标明来源域（如 AlarmEvent）而把具体记录放在 Records 里，
            // 因此只在"缺类型却给了记录 ID"或明细记录不完整时判为不合规。
            if (!hasRecord && !string.IsNullOrWhiteSpace(evidence.RecordId))
                violations.Add(new(IncompleteRecordRef, $"证据 {evidence.Id} 有记录 ID {evidence.RecordId} 但缺少记录类型", evidence.Id, "evidence"));
            CheckTag(evidence.RecordType, evidence.RecordId, evidence.Id, knownTagIds, violations);
            if (evidence.Records is null) continue;
            foreach (var record in evidence.Records)
            {
                if (string.IsNullOrWhiteSpace(record.RecordType) || string.IsNullOrWhiteSpace(record.RecordId))
                {
                    violations.Add(new(IncompleteRecordRef, $"证据 {evidence.Id} 的明细记录缺少类型或 ID：{record.Label}", evidence.Id, "records"));
                    continue;
                }
                CheckTag(record.RecordType, record.RecordId, evidence.Id, knownTagIds, violations);
            }
        }

        void CheckRefs(IEnumerable<string> ids, string owner)
        {
            foreach (var id in ids)
            {
                if (string.IsNullOrWhiteSpace(id) || !evidenceIds.Contains(id))
                    violations.Add(new(MissingEvidence, $"{owner} 引用了不存在的证据 {id}", id, owner));
            }
        }

        foreach (var finding in report.Findings) CheckRefs(finding.EvidenceIds, "finding");
        foreach (var cause in report.PossibleCauses)
        {
            CheckRefs(cause.EvidenceIds, $"cause#{cause.Rank}");
            if (cause.EvidenceIds.Count == 0)
                violations.Add(new(CauseWithoutEvidence, $"可能原因 #{cause.Rank}「{cause.Cause}」没有引用任何证据", Owner: $"cause#{cause.Rank}"));
        }
        foreach (var confirmation in report.Confirmations) CheckRefs(confirmation.EvidenceIds, "confirmation");
        foreach (var step in report.CheckSteps) CheckRefs(step.EvidenceIds, $"step#{step.Order}");

        return new AiDiagnosisCitationCheck(violations.Count == 0, evidenceIds.Count, violations.Count, violations);
    }

    private static void CheckTag(string? recordType, string? recordId, string evidenceId, IReadOnlySet<int>? knownTagIds, List<AiDiagnosisCitationViolation> violations)
    {
        if (knownTagIds is null || string.IsNullOrWhiteSpace(recordType) || string.IsNullOrWhiteSpace(recordId)) return;
        if (!IsTagRecord(recordType)) return;
        if (int.TryParse(recordId, out var tagId) && knownTagIds.Contains(tagId)) return;
        violations.Add(new(UnknownTag, $"证据 {evidenceId} 引用了不存在的测点 {recordId}", evidenceId, "record-ref"));
    }

    private static bool IsTagRecord(string recordType) =>
        string.Equals(recordType, "tag", StringComparison.OrdinalIgnoreCase);
}

/// <summary>预测原因与人工确认根因的自动比对：只按规范化文本匹配，不调用模型、不接受人工指定排名。</summary>
public static class AiDiagnosisCauseMatcher
{
    public static int? MatchRank(IReadOnlyList<AiFaultDiagnosisCause> causes, string? rootCauseCode, string? actualRootCause)
    {
        var code = Normalize(rootCauseCode);
        var text = Normalize(actualRootCause);
        if (code.Length == 0 && text.Length == 0) return null;
        foreach (var cause in causes.OrderBy(x => x.Rank))
        {
            var predictedCode = Normalize(cause.Code);
            var predicted = Normalize(cause.Cause);
            if (code.Length > 0 && predictedCode.Length > 0 && predictedCode == code) return cause.Rank;
            if (code.Length >= 2 && predicted.Contains(code, StringComparison.Ordinal)) return cause.Rank;
            if (text.Length >= 2 && (predicted.Contains(text, StringComparison.Ordinal) || text.Contains(predicted, StringComparison.Ordinal) && predicted.Length >= 2))
                return cause.Rank;
        }
        return null;
    }

    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var chars = value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray();
        return new string(chars);
    }
}
