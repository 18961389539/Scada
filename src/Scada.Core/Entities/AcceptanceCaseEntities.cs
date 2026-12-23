namespace Scada.Core.Entities;

/// <summary>FAT/SAT 验收运行：绑定阶段、环境（FAT 模拟 / SAT 现场）与软件、配置版本。</summary>
public class AcceptanceCaseRun
{
    public string Id { get; set; } = "";
    public string Phase { get; set; } = "fat";
    public string Environment { get; set; } = "simulation";
    public string Status { get; set; } = "active";
    public bool Locked { get; set; }
    public string Title { get; set; } = "";
    public string Note { get; set; } = "";
    public string ProductVersion { get; set; } = "";
    public string ConfigVersion { get; set; } = "";
    public string ConfigContentHash { get; set; } = "";
    public string PlanSha256 { get; set; } = "";
    public string? AcceptanceReportId { get; set; }
    public string? ScanFileName { get; set; }
    public string? ScanContentType { get; set; }
    public string? ScanSha256 { get; set; }
    public byte[]? ScanContent { get; set; }
    public long? ScanUploadedTs { get; set; }
    public string? ScanUploadedBy { get; set; }
    public string CreatedBy { get; set; } = "";
    public long CreatedTs { get; set; }
    public string UpdatedBy { get; set; } = "";
    public long UpdatedTs { get; set; }
    public long? SignedTs { get; set; }
    public string? SignatureHash { get; set; }
    public long? LockedTs { get; set; }
}

/// <summary>验收运行中的单条用例执行记录。</summary>
public class AcceptanceCaseRecord
{
    public int Id { get; set; }
    public string RunId { get; set; } = "";
    public string CaseKey { get; set; } = "";
    public string Category { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string Kind { get; set; } = "readonly";
    public string Expected { get; set; } = "";
    public string Status { get; set; } = "not-executed";
    public string Actual { get; set; } = "";
    public string Note { get; set; } = "";
    public string? Executor { get; set; }
    public long? ExecutedTs { get; set; }
    public string? WriteTestId { get; set; }
}

/// <summary>用例证据：附件保存在库内，带 SHA-256 摘要；引用自动验收报告或写入测试时只保存来源编号与摘要。</summary>
public class AcceptanceCaseEvidence
{
    public int Id { get; set; }
    public string RunId { get; set; } = "";
    public int? CaseId { get; set; }
    public string Kind { get; set; } = "note";
    public string FileName { get; set; } = "";
    public string ContentType { get; set; } = "text/plain";
    public string Sha256 { get; set; } = "";
    public long SizeBytes { get; set; }
    public byte[]? Content { get; set; }
    public bool Simulated { get; set; }
    public string Summary { get; set; } = "";
    public string? SourceRecordId { get; set; }
    public string RecordedBy { get; set; } = "";
    public long RecordedTs { get; set; }
}

/// <summary>验收问题清单：P0/P1/P2 分级，闭环需经复验通过。</summary>
public class AcceptanceFinding
{
    public int Id { get; set; }
    public string RunId { get; set; } = "";
    public int? CaseId { get; set; }
    public string Severity { get; set; } = "P1";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string Status { get; set; } = "open";
    public string Owner { get; set; } = "";
    public string CreatedBy { get; set; } = "";
    public long CreatedTs { get; set; }
    public string? ClosedBy { get; set; }
    public long? ClosedTs { get; set; }
    public string? ResolutionNote { get; set; }
}

/// <summary>问题复验记录：每次复验追加一条，不覆盖历史。</summary>
public class AcceptanceRetest
{
    public int Id { get; set; }
    public string RunId { get; set; } = "";
    public int FindingId { get; set; }
    public int AttemptNo { get; set; }
    public string Result { get; set; } = "";
    public string Note { get; set; } = "";
    public string RetestedBy { get; set; } = "";
    public long RetestedTs { get; set; }
}

/// <summary>双签认记录：交付方与客户方各自签认，身份必须独立不同。</summary>
public class AcceptanceSignoff
{
    public int Id { get; set; }
    public string RunId { get; set; } = "";
    public string SignerRole { get; set; } = "";
    public string SignerName { get; set; } = "";
    public string SignerIdentity { get; set; } = "";
    public string SignatureNote { get; set; } = "";
    public string SignatureSha256 { get; set; } = "";
    public string RecordedBy { get; set; } = "";
    public long SignedTs { get; set; }
}
