namespace Scada.Server.Services;

public sealed record AcceptanceCaseDefinition(string Key, string Phase, string Category, string Title, string Description,
    string Kind, string Expected);

/// <summary>FAT/SAT 分层验收用例目录：FAT 要求模拟环境，SAT 要求现场环境，两套用例与证据互不通用。</summary>
public static class AcceptanceCaseCatalog
{
    public const string PhaseFat = "fat";
    public const string PhaseSat = "sat";
    public const string EnvironmentSimulation = "simulation";
    public const string EnvironmentSite = "site";
    public const string KindReadonly = "readonly";
    public const string KindRealAction = "real-action";

    public static readonly IReadOnlyList<AcceptanceCaseDefinition> Cases =
    [
        new("FAT-01", PhaseFat, "画面与导航", "画面发布与导航检查", "检查画面已发布、导航与按钮权限显示符合预期。", KindReadonly, "画面可打开，导航与权限一致"),
        new("FAT-02", PhaseFat, "采集与质量", "模拟设备采集与质量检查", "检查模拟环境下启用设备在线、测点值与质量时间戳更新。", KindReadonly, "启用设备在线，测点质量良好"),
        new("FAT-03", PhaseFat, "报警", "报警触发与确认测试", "模拟超限触发报警并确认，检查恢复与状态。", KindReadonly, "报警产生、确认与恢复状态正确"),
        new("FAT-04", PhaseFat, "配方", "配方模板与参数校验", "检查配方模板可读取、参数上下限校验生效。", KindReadonly, "模板可读取，非法参数被提示"),
        new("FAT-05", PhaseFat, "设备动作", "模拟设备写入与回读", "通过既有写入测试验证可写测点，需一次性独立授权与现场条件确认。", KindRealAction, "授权、现场确认、写入与回读一致"),
        new("FAT-06", PhaseFat, "历史与报表", "历史归档与报表输出", "检查历史数据可查询、报表生成与导出正常。", KindReadonly, "历史可查、报表可导出"),
        new("FAT-07", PhaseFat, "权限与审计", "角色权限与审计检查", "检查越权操作被拒绝并写入审计。", KindReadonly, "越权被拒绝并记录审计"),
        new("FAT-08", PhaseFat, "备份与恢复", "备份与恢复校验", "检查备份任务成功、备份摘要可校验。", KindReadonly, "备份完整且摘要一致"),
        new("SAT-01", PhaseSat, "现场通信", "现场设备通信检查", "现场检查设备在线状态与通信失败计数。", KindReadonly, "设备在线、无持续通信失败"),
        new("SAT-02", PhaseSat, "现场测点", "现场测点抽查", "现场抽查测点实测值与质量状态。", KindReadonly, "抽查值一致且质量良好"),
        new("SAT-03", PhaseSat, "现场报警", "现场报警触发与联动", "现场触发报警，检查声光/通知与确认流程。", KindReadonly, "报警触发、联动与确认正常"),
        new("SAT-04", PhaseSat, "现场动作", "现场写入与回读", "现场可写测点写入测试，必须走既有控制会话、一次性独立授权并提交现场条件确认。", KindRealAction, "双人独立身份、授权与现场确认，结果一致"),
        new("SAT-05", PhaseSat, "断电恢复", "断电重启恢复验证", "模拟断电重启，检查配置、历史与运行恢复且无重复命令。", KindReadonly, "重启后数据完整，无重复执行"),
        new("SAT-06", PhaseSat, "权限与复核", "现场权限与双人复核", "检查现场账号权限边界与双人复核流程。", KindReadonly, "双人复核生效，越权被拒绝"),
        new("SAT-07", PhaseSat, "备份与回退", "现场备份与版本回退", "现场检查备份可恢复、配置可回退到已验收版本。", KindReadonly, "可回退到已验收版本"),
        new("SAT-08", PhaseSat, "培训与移交", "操作培训与资料移交", "确认操作人员已培训、手册与资料已移交。", KindReadonly, "培训记录与移交资料完整"),
    ];

    public static string NormalizePhase(string? phase)
    {
        if (string.IsNullOrWhiteSpace(phase)) throw new ArgumentException("必须指定验收阶段（fat 或 sat）");
        var value = phase.Trim().ToLowerInvariant();
        return value is PhaseFat or PhaseSat
            ? value
            : throw new ArgumentException($"未知的验收阶段：{phase}（仅支持 fat、sat）");
    }

    public static string EnvironmentForPhase(string phase) =>
        phase == PhaseFat ? EnvironmentSimulation : EnvironmentSite;

    public static string PhaseLabel(string phase) => phase == PhaseFat ? "工厂验收（FAT）" : "现场验收（SAT）";

    public static IReadOnlyList<AcceptanceCaseDefinition> ForPhase(string phase) =>
        Cases.Where(item => item.Phase == phase).ToList();

    public static AcceptanceCaseDefinition? Find(string phase, string key) =>
        Cases.FirstOrDefault(item => item.Phase == phase && string.Equals(item.Key, key, StringComparison.OrdinalIgnoreCase));
}

public sealed record AcceptanceRunCreateRequest(string? Phase, string? Environment, string? Title, string? Note,
    string? AcceptanceReportId = null);

public sealed record AcceptanceCaseRecordRequest(string? Status, string? Actual, string? Note, string? WriteTestId = null);

public sealed record AcceptanceEvidenceRequest(string? Kind, string? FileName, string? ContentType,
    string? ContentBase64, string? Summary, bool Simulated = false, string? SourceRecordId = null);

public sealed record AcceptanceFindingCreateRequest(int? CaseId, string? Severity, string? Title, string? Description,
    string? Owner);

public sealed record AcceptanceRetestCreateRequest(string? Result, string? Note);

public sealed record AcceptanceSignoffCreateRequest(string? SignerRole, string? SignerName, string? SignerIdentity,
    string? SignatureNote);

public sealed record AcceptanceScanUploadRequest(string? FileName, string? ContentType, string? ContentBase64);

public sealed record AcceptanceCaseDefinitionView(string Key, string Phase, string Category, string Title,
    string Description, string Kind, string Expected);

public sealed record AcceptanceEvidenceView(int Id, string RunId, int? CaseId, string? CaseKey, string Kind,
    string FileName, string ContentType, string Sha256, long SizeBytes, bool HasContent, bool Simulated,
    string Summary, string? SourceRecordId, string RecordedBy, long RecordedTs);

public sealed record AcceptanceRetestView(int Id, int FindingId, int AttemptNo, string Result, string Note,
    string RetestedBy, long RetestedTs);

public sealed record AcceptanceFindingView(int Id, string RunId, int? CaseId, string Severity, string Title,
    string Description, string Status, string Owner, string CreatedBy, long CreatedTs, string? ClosedBy,
    long? ClosedTs, string? ResolutionNote, IReadOnlyList<AcceptanceRetestView> Retests);

public sealed record AcceptanceSignoffView(int Id, string RunId, string SignerRole, string SignerName,
    string SignerIdentity, string SignatureNote, string SignatureSha256, string RecordedBy, long SignedTs);

public sealed record AcceptanceRunReadinessView(bool Ready, IReadOnlyList<string> Blockers);

public sealed record AcceptanceRunCountsView(int TotalCases, int Passed, int Failed, int NotExecuted,
    int PendingVerification, int NotApplicable, int Findings, int OpenFindings, int Evidence,
    int Signoffs);

public sealed record AcceptanceCaseItemView(int Id, string CaseKey, string Category, string Title, string Description,
    string Kind, string Phase, string Environment, string Expected, string Status, string Actual, string Note,
    string? Executor, long? ExecutedTs, string? WriteTestId, IReadOnlyList<AcceptanceEvidenceView> Evidence,
    IReadOnlyList<AcceptanceFindingView> Findings);

public sealed record AcceptanceCaseRunView(string Id, string Phase, string Environment, string Status, bool Locked,
    string Title, string Note, string ProductVersion, string ConfigVersion, string ConfigContentHash,
    string PlanSha256, string? AcceptanceReportId, string CreatedBy, long CreatedTs, string UpdatedBy,
    long UpdatedTs, long? SignedTs, string? SignatureHash, long? LockedTs, string? ScanFileName,
    string? ScanContentType, string? ScanSha256, long? ScanUploadedTs, string? ScanUploadedBy, bool HasScan,
    AcceptanceRunReadinessView Readiness, AcceptanceRunCountsView Counts,
    IReadOnlyList<AcceptanceCaseItemView> Cases, IReadOnlyList<AcceptanceFindingView> Findings,
    IReadOnlyList<AcceptanceSignoffView> Signoffs);

public sealed record AcceptanceCaseRunSummary(string Id, string Phase, string Environment, string Status, bool Locked,
    string Title, string ProductVersion, string ConfigVersion, string CreatedBy, long CreatedTs, long? SignedTs,
    int TotalCases, int Passed, int Failed, int NotExecuted, int OpenFindings);

public sealed record AcceptanceArchiveResult(byte[] Bytes, string FileName, string ManifestSha256, string ArchiveSha256);
