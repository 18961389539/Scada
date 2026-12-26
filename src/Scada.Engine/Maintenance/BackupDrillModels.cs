using Scada.Core.Models;

namespace Scada.Engine.Maintenance;

public static class BackupDrillKinds
{
    public const string Verify = "verify";
    public const string IsolatedRestore = "isolated-restore";
}

public static class BackupIssueTicketStatuses
{
    public const string Open = "Open";
    public const string Acknowledged = "Acknowledged";
}

/// <summary>备份加密口令恢复检查结果：识别当前口令/上一口令哪个能打开加密包，不写回也不记录口令明文。</summary>
public sealed record BackupKeyCheck(
    bool Encrypted,
    bool CurrentPasswordConfigured,
    bool PreviousPasswordConfigured,
    bool CurrentKeyWorks,
    bool PreviousKeyWorks,
    bool Ok,
    string Detail);

/// <summary>离线归档副本：完整备份加密包写入离线目录并保留 SHA-256 索引，供空白机/隔离环境恢复使用。</summary>
public sealed record BackupOfflineCopy(
    string FileName,
    string SourcePath,
    string OfflinePath,
    long Bytes,
    string Sha256,
    DateTimeOffset CopiedAt,
    bool Ok,
    string? Error = null,
    DateTimeOffset? VerifiedAt = null);

public sealed record BackupOfflineVerification(
    string FileName,
    string Sha256,
    long Bytes,
    bool Ok,
    DateTimeOffset CheckedAt,
    IReadOnlyList<string> Problems,
    BackupVerification? Verification = null,
    BackupKeyCheck? KeyCheck = null);

/// <summary>一次定期备份完整性校验或隔离环境恢复演练记录（持久化在 backup-drill-runs.json）。</summary>
public sealed record BackupDrillRun(
    string Id,
    string Kind,
    string Trigger,
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    long DurationMs,
    string? FileName,
    long? BackupBytes,
    DateTimeOffset? BackupCreatedAt,
    bool Ok,
    string? Error,
    IReadOnlyList<string> Problems,
    long? DataThroughTs,
    double? RpoSeconds,
    double? RtoSeconds,
    BackupDrill? Drill = null,
    BackupVerification? Verification = null,
    BackupOfflineVerification? OfflineVerification = null,
    BackupKeyCheck? KeyCheck = null,
    string? TicketId = null,
    string? ReportPath = null);

/// <summary>恢复/校验失败自动生成的问题单（backup-issue-tickets.json），可由运维确认关闭。</summary>
public sealed record BackupIssueTicket(
    string Id,
    DateTimeOffset CreatedAt,
    string Kind,
    string Status,
    string? BackupFile,
    string Summary,
    IReadOnlyList<string> Problems,
    IReadOnlyList<string> RecoveryPath,
    string? ReportPath = null,
    double? RpoSeconds = null,
    double? RtoSeconds = null,
    DateTimeOffset? AcknowledgedAt = null,
    string? AcknowledgedBy = null);

public sealed record BackupRpoRtoSummary(
    int SampleCount,
    double? RpoSecondsLast,
    double? RpoSecondsMin,
    double? RpoSecondsMax,
    double? RpoSecondsAverage,
    double? RtoSecondsLast,
    double? RtoSecondsMin,
    double? RtoSecondsMax,
    double? RtoSecondsAverage,
    int RpoTargetMinutes,
    int RtoTargetMinutes,
    bool? LastWithinTargets);

public sealed record BackupDrillStatusView(
    DateTimeOffset GeneratedAt,
    DateTimeOffset? LastVerifyAt,
    bool? LastVerifyOk,
    DateTimeOffset? NextVerifyDueAt,
    DateTimeOffset? LastIsolatedRestoreAt,
    bool? LastRestoreOk,
    DateTimeOffset? NextRestoreDueAt,
    BackupRpoRtoSummary RpoRto,
    IReadOnlyList<BackupDrillRun> RecentRuns,
    IReadOnlyList<BackupIssueTicket> OpenTickets,
    BackupOfflineCopy? OfflineLatest,
    IReadOnlyList<string> Warnings);

/// <summary>问题单存储（JSON 原子写，最多保留 500 条）。</summary>
public sealed class BackupIssueTicketStore
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = new(System.Text.Json.JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly object _gate = new();
    private readonly string _path;

    public BackupIssueTicketStore(string path) => _path = Path.GetFullPath(path);

    public string FilePath => _path;

    public IReadOnlyList<BackupIssueTicket> List()
    {
        lock (_gate)
        {
            try
            {
                return File.Exists(_path)
                    ? System.Text.Json.JsonSerializer.Deserialize<List<BackupIssueTicket>>(File.ReadAllText(_path), Json) ?? []
                    : [];
            }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or IOException or UnauthorizedAccessException) { return []; }
        }
    }

    public BackupIssueTicket Create(string kind, string? backupFile, string summary, IReadOnlyList<string> problems,
        IReadOnlyList<string> recoveryPath, string? reportPath = null, double? rpoSeconds = null, double? rtoSeconds = null,
        DateTimeOffset? now = null)
    {
        var ticket = new BackupIssueTicket(
            "BT-" + (now ?? DateTimeOffset.UtcNow).ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6],
            now ?? DateTimeOffset.UtcNow,
            kind,
            BackupIssueTicketStatuses.Open,
            backupFile,
            summary,
            problems.ToArray(),
            recoveryPath.ToArray(),
            reportPath,
            rpoSeconds,
            rtoSeconds);
        lock (_gate)
        {
            var list = List().ToList();
            list.Insert(0, ticket);
            if (list.Count > 500) list.RemoveRange(500, list.Count - 500);
            Write(list);
        }
        return ticket;
    }

    public BackupIssueTicket? Acknowledge(string id, string by, DateTimeOffset? now = null)
    {
        lock (_gate)
        {
            var list = List().ToList();
            var index = list.FindIndex(x => string.Equals(x.Id, id, StringComparison.Ordinal));
            if (index < 0) return null;
            var updated = list[index] with
            {
                Status = BackupIssueTicketStatuses.Acknowledged,
                AcknowledgedAt = now ?? DateTimeOffset.UtcNow,
                AcknowledgedBy = string.IsNullOrWhiteSpace(by) ? "system" : by.Trim()
            };
            list[index] = updated;
            Write(list);
            return updated;
        }
    }

    public int OpenCount() => List().Count(x => x.Status == BackupIssueTicketStatuses.Open);

    private void Write(List<BackupIssueTicket> list)
    {
        try
        {
            var dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, System.Text.Json.JsonSerializer.Serialize(list, Json));
            File.Move(temp, _path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 问题单落盘失败不掩盖主流程结果 */ }
    }
}
