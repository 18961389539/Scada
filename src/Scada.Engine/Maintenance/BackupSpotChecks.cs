using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Scada.Core.Entities;
using Scada.Core.Security;

namespace Scada.Engine.Maintenance;

// 备份恢复后的抽样核验：一张历史趋势、一份签批报告、一条完整 SN 链路，以及画面/权限计数。
// 没有样本（新站或功能未启用）时对应项为 null，不算失败；有样本但核验不过时写入 Problems。
public sealed record HistorySpotCheck(int TagId, long FromTs, long ToTs, int Points, bool Ok, string? Detail);

public sealed record ReportSpotCheck(
    long RunId, string TemplateName, string PeriodKey, int Version, string Status, int Approvals,
    bool FileHashOk, bool SignatureOk, bool ApprovalsOk, bool Ok, string? Detail);

public sealed record TraceabilitySpotCheck(
    string Sn, int JobId, long RecordId, int ScanEvents,
    bool AttemptOk, bool RecordOk, bool JobInConfig, bool ScanOk, bool Ok, string? Detail);

public sealed record RecoveryVerificationCheck(
    int Screens, int PublishedScreens, int Layouts, int PublishedLayouts,
    int Users, int Roles, int RoleAssignments, int OrphanAssignments, bool Ok, string? Detail);

public sealed record AlarmSpotCheck(
    int Rules, int Events, int? LatestEventId, string? LatestMessage,
    bool RuleLinkOk, bool TimeOk, bool Ok, string? Detail);

public sealed record BackupSpotChecks(
    HistorySpotCheck? History,
    ReportSpotCheck? Report,
    TraceabilitySpotCheck? Traceability,
    RecoveryVerificationCheck? Recovery = null,
    AlarmSpotCheck? Alarm = null);

public sealed record BackupSpotCheckResult(BackupSpotChecks Checks, IReadOnlyList<string> Problems, long? DataThroughTs);

public static class BackupSpotCheckRunner
{
    public static async Task<BackupSpotCheckResult> RunAsync(string restoredRoot, CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        var problems = new List<string>();
        var configDb = Path.Combine(restoredRoot, "scada.db");
        var runtimeDb = Path.Combine(restoredRoot, "runtime.db");
        var historyRoot = Path.Combine(restoredRoot, "history");
        var reportsRoot = Path.Combine(restoredRoot, "reports");

        var recovery = CheckRecovery(configDb, problems);
        var history = CheckHistory(historyRoot);
        if (history is { Ok: false }) problems.Add($"历史趋势抽查失败（测点 #{history.TagId}）：{history.Detail}");

        var report = CheckReport(runtimeDb, reportsRoot);
        if (report is { Ok: false }) problems.Add($"签批报告抽查失败（报表 #{report.RunId}）：{report.Detail}");

        var alarm = CheckAlarms(configDb, runtimeDb);
        if (alarm is { Ok: false }) problems.Add($"报警抽查失败：{alarm.Detail}");

        var traceability = CheckTraceability(runtimeDb, configDb);
        if (traceability is { Ok: false }) problems.Add($"SN 链路抽查失败（SN {traceability.Sn}）：{traceability.Detail}");

        cancellationToken.ThrowIfCancellationRequested();
        var checks = new BackupSpotChecks(history, report, traceability, recovery, alarm);
        return new BackupSpotCheckResult(checks, problems, FindLatestDataTs(restoredRoot));
    }

    // 恢复到的数据时间点：各还原库中最新一条历史采样 / 追溯记录 / 报警 / 审计 / 报表生成时间（UTC 毫秒）。
    public static long? FindLatestDataTs(string restoredRoot)
    {
        long? best = null;
        void Consider(long? value)
        {
            if (value is > 0 && (best is null || value > best)) best = value;
        }

        var historyRoot = Path.Combine(restoredRoot, "history");
        if (Directory.Exists(historyRoot))
        {
            foreach (var file in Directory.EnumerateFiles(historyRoot, "*.db"))
            {
                try
                {
                    using var conn = OpenReadOnly(file);
                    conn.Open();
                    var name = Path.GetFileName(file);
                    if (name.StartsWith("raw_", StringComparison.OrdinalIgnoreCase))
                        Consider(MaxTs(conn, "HistoryValue"));
                    else if (name.StartsWith("agg_", StringComparison.OrdinalIgnoreCase))
                    {
                        Consider(MaxTs(conn, "AggHour"));
                        Consider(MaxTs(conn, "Agg5Min"));
                    }
                }
                catch (SqliteException) { }
            }
        }

        var runtimeDb = Path.Combine(restoredRoot, "runtime.db");
        if (File.Exists(runtimeDb))
        {
            try
            {
                using var conn = OpenReadOnly(runtimeDb);
                conn.Open();
                Consider(MaxTs(conn, "TraceabilityRecord", "Ts"));
                Consider(MaxTs(conn, "AlarmEvent", "StartTs"));
                Consider(MaxTs(conn, "AlarmEvent", "EndTs"));
                Consider(MaxTs(conn, "OperationLog", "Ts"));
                Consider(MaxTs(conn, "ReportRuns", "GeneratedTs"));
            }
            catch (SqliteException) { }
        }

        return best;
    }

    private static long? MaxTs(SqliteConnection conn, string table, string column = "Ts")
    {
        if (!TableExists(conn, table) || !ColumnExists(conn, table, column)) return null;
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT MAX(\"{column}\") FROM \"{table}\"";
        var value = cmd.ExecuteScalar();
        return value is null or DBNull ? null : Convert.ToInt64(value);
    }

    private static RecoveryVerificationCheck? CheckRecovery(string configDb, List<string> problems)
    {
        if (!File.Exists(configDb)) return null;
        try
        {
            using var conn = OpenReadOnly(configDb);
            conn.Open();
            var screens = Count(conn, "ProcessScreen");
            var publishedScreens = ColumnExists(conn, "ProcessScreen", "PublishedRevision")
                ? CountWhere(conn, "ProcessScreen", "PublishedRevision IS NOT NULL OR PublishedJson IS NOT NULL")
                : 0;
            var layouts = Count(conn, "HmiLayout");
            var publishedLayouts = ColumnExists(conn, "HmiLayout", "PublishedRevision")
                ? CountWhere(conn, "HmiLayout", "PublishedRevision IS NOT NULL OR PublishedJson IS NOT NULL")
                : 0;
            var users = Count(conn, "User");
            var roles = Count(conn, "AccessRole");
            var assignments = Count(conn, "UserRoleAssignment");
            var orphanRoles = assignments == 0 ? 0
                : roles > 0 ? CountWhere(conn, "UserRoleAssignment", "RoleId NOT IN (SELECT Id FROM AccessRole)") : assignments;
            var orphanUsers = assignments == 0 ? 0
                : users > 0 ? CountWhere(conn, "UserRoleAssignment", "UserId NOT IN (SELECT Id FROM User)") : assignments;
            var orphans = orphanRoles + orphanUsers;

            var issues = new List<string>();
            if (users == 0) issues.Add("没有任何用户，无法登录");
            if (screens > 0 && publishedScreens == 0) issues.Add($"{screens} 个画面没有任何已发布版本，切换后无法显示画面");
            if (layouts > 0 && publishedLayouts == 0) issues.Add($"{layouts} 个运行布局没有任何已发布版本，工作站无法自动打开布局");
            if (orphans > 0) issues.Add($"{orphans} 条用户角色分配引用了不存在的用户或角色");
            foreach (var issue in issues) problems.Add($"还原出的配置库{issue}");

            var detail = issues.Count == 0
                ? $"画面 {publishedScreens}/{screens} 已发布，布局 {publishedLayouts}/{layouts} 已发布，用户 {users}，角色 {roles}，角色分配 {assignments}"
                : string.Join("；", issues);
            return new RecoveryVerificationCheck(screens, publishedScreens, layouts, publishedLayouts, users, roles, assignments, orphans, issues.Count == 0, detail);
        }
        catch (SqliteException)
        {
            return null;
        }
    }

    private static HistorySpotCheck? CheckHistory(string historyRoot)
    {
        if (!Directory.Exists(historyRoot)) return null;
        string? bestFile = null;
        long bestTs = long.MinValue;
        var bestTag = 0;
        foreach (var file in Directory.EnumerateFiles(historyRoot, "raw_*.db"))
        {
            try
            {
                using var conn = OpenReadOnly(file);
                conn.Open();
                if (!TableExists(conn, "HistoryValue") || !ColumnExists(conn, "HistoryValue", "TagId") || !ColumnExists(conn, "HistoryValue", "Ts"))
                    continue;
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT TagId, Ts FROM HistoryValue ORDER BY Ts DESC LIMIT 1";
                using var reader = cmd.ExecuteReader();
                if (!reader.Read()) continue;
                var tag = reader.GetInt32(0);
                var ts = reader.GetInt64(1);
                if (ts > bestTs) { bestTs = ts; bestTag = tag; bestFile = file; }
            }
            catch (SqliteException) { }
        }
        if (bestFile is null) return null;

        // 以最新采样点为终点回看 1 小时，确认趋势窗口能读出有效点（而不是只看元数据里的数量）。
        var from = bestTs - 3_600_000L;
        try
        {
            using var conn = OpenReadOnly(bestFile);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Ts, Value FROM HistoryValue WHERE TagId = $tag AND Ts >= $from AND Ts <= $to ORDER BY Ts LIMIT 2000";
            cmd.Parameters.AddWithValue("$tag", bestTag);
            cmd.Parameters.AddWithValue("$from", from);
            cmd.Parameters.AddWithValue("$to", bestTs);
            var points = 0;
            var nonFinite = false;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                points++;
                if (reader.IsDBNull(1) || !double.IsFinite(reader.GetDouble(1))) nonFinite = true;
            }
            var ok = points > 0 && !nonFinite;
            var detail = ok ? null : points == 0 ? "最新采样点前后 1 小时窗口内没有可读采样" : "趋势窗口内存在非有限数值";
            return new HistorySpotCheck(bestTag, from, bestTs, points, ok, detail);
        }
        catch (SqliteException ex)
        {
            return new HistorySpotCheck(bestTag, from, bestTs, 0, false, "读取趋势失败：" + ex.Message);
        }
    }

    /// <summary>报警抽查：配置库报警规则可读；运行库有报警事件样本时取最新事件，核对规则引用、起止时间与消息完整性。</summary>
    private static AlarmSpotCheck? CheckAlarms(string configDb, string runtimeDb)
    {
        if (!File.Exists(configDb)) return null;
        try
        {
            int rules;
            bool hasRuleTable;
            using (var config = OpenReadOnly(configDb))
            {
                config.Open();
                hasRuleTable = TableExists(config, "AlarmRule");
                rules = hasRuleTable ? Count(config, "AlarmRule") : 0;
            }
            if (!File.Exists(runtimeDb))
                return rules == 0 ? null : new AlarmSpotCheck(rules, 0, null, null, true, true, true, null);
            using var runtime = OpenReadOnly(runtimeDb);
            runtime.Open();
            if (!TableExists(runtime, "AlarmEvent") || !ColumnExists(runtime, "AlarmEvent", "StartTs"))
                return rules == 0 ? null : new AlarmSpotCheck(rules, 0, null, null, true, true, true, null);
            var events = Count(runtime, "AlarmEvent");
            if (events == 0)
                return rules == 0 ? null : new AlarmSpotCheck(rules, 0, null, null, true, true, true, null);

            using var cmd = runtime.CreateCommand();
            cmd.CommandText = "SELECT * FROM AlarmEvent ORDER BY StartTs DESC, Id DESC LIMIT 1";
            Dictionary<string, object?>? latest;
            using (var reader = cmd.ExecuteReader()) latest = reader.Read() ? ReadRow(reader) : null;
            if (latest is null) return new AlarmSpotCheck(rules, events, null, null, true, true, true, null);

            var id = (int)(Long(latest, "Id") ?? 0);
            var startTs = Long(latest, "StartTs") ?? 0;
            var endTs = Long(latest, "EndTs");
            var ruleId = ColumnExists(runtime, "AlarmEvent", "RuleId") ? Long(latest, "RuleId") : null;
            var message = Str(latest, "Message") ?? "";
            var issues = new List<string>();
            var timeOk = startTs > 0 && (endTs is null || endTs >= startTs);
            if (!timeOk) issues.Add($"最新报警 #{id} 时间非法（StartTs={startTs}, EndTs={endTs?.ToString() ?? "null"}）");
            var ruleLinkOk = true;
            if (ruleId is long rid)
            {
                if (!hasRuleTable) { ruleLinkOk = false; issues.Add($"最新报警 #{id} 引用了规则 #{rid}，但配置库缺少 AlarmRule"); }
                else
                {
                    using var config = OpenReadOnly(configDb);
                    config.Open();
                    using var check = config.CreateCommand();
                    check.CommandText = "SELECT 1 FROM AlarmRule WHERE Id = $id";
                    check.Parameters.AddWithValue("$id", rid);
                    if (check.ExecuteScalar() is null) { ruleLinkOk = false; issues.Add($"最新报警 #{id} 引用的规则 #{rid} 不在配置库中"); }
                }
            }
            if (ColumnExists(runtime, "AlarmEvent", "Message") && string.IsNullOrWhiteSpace(message))
                issues.Add($"最新报警 #{id} 消息为空");
            var ok = issues.Count == 0;
            return new AlarmSpotCheck(rules, events, id, message, ruleLinkOk, timeOk, ok, issues.Count == 0 ? null : string.Join("；", issues));
        }
        catch (SqliteException)
        {
            return null;
        }
    }

    private static ReportSpotCheck? CheckReport(string runtimeDb, string reportsRoot)
    {
        if (!File.Exists(runtimeDb)) return null;
        try
        {
            using var conn = OpenReadOnly(runtimeDb);
            conn.Open();
            if (!TableExists(conn, "ReportRuns")) return null;
            string[] required = ["Id", "TemplateName", "PeriodKey", "Version", "XlsxPath", "PdfPath", "XlsxSha256", "PdfSha256"];
            foreach (var column in required)
                if (!ColumnExists(conn, "ReportRuns", column)) return null;

            var hasPurged = ColumnExists(conn, "ReportRuns", "PurgedTs");
            var hasSignatures = ColumnExists(conn, "ReportRuns", "XlsxSignature") && ColumnExists(conn, "ReportRuns", "PdfSignature");
            var hasThumbprint = ColumnExists(conn, "ReportRuns", "SignerThumbprint");

            var runs = new List<Dictionary<string, object?>>();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT * FROM ReportRuns" + (hasPurged ? " WHERE PurgedTs IS NULL" : "") + " ORDER BY Id DESC LIMIT 200";
                using var reader = cmd.ExecuteReader();
                while (reader.Read()) runs.Add(ReadRow(reader));
            }
            if (runs.Count == 0) return null;

            var approvalsByRun = LoadApprovals(conn);
            static string StatusOf(IReadOnlyList<ReportApproval> list) =>
                list.Any(x => x.Decision == "rejected") ? "rejected"
                : list.Any(x => x.Step == "approve") ? "approved"
                : list.Any(x => x.Step == "review") ? "reviewed" : "none";

            // 优先抽查已批准的签批报告；没有时退到最近一份带签名或带审批记录的报表。
            var candidate = runs.FirstOrDefault(run => StatusOf(ApprovalsOf(approvalsByRun, run)) == "approved")
                ?? runs.FirstOrDefault(run => hasSignatures && (!string.IsNullOrEmpty(Str(run, "XlsxSignature")) || !string.IsNullOrEmpty(Str(run, "PdfSignature")))
                    || ApprovalsOf(approvalsByRun, run).Count > 0);
            if (candidate is null) return null;

            var id = Long(candidate, "Id") ?? 0;
            var templateName = Str(candidate, "TemplateName") ?? "";
            var periodKey = Str(candidate, "PeriodKey") ?? "";
            var version = (int)(Long(candidate, "Version") ?? 0);
            var xlsxSha = Str(candidate, "XlsxSha256") ?? "";
            var pdfSha = Str(candidate, "PdfSha256") ?? "";
            var thumbprint = hasThumbprint ? Str(candidate, "SignerThumbprint") : null;
            var approvals = ApprovalsOf(approvalsByRun, candidate);

            var fileHashOk = true;
            var signatureOk = true;
            var details = new List<string>();
            var formats = new List<(string Format, string Path, string Sha, string? Signature)>();
            if (!string.IsNullOrEmpty(Str(candidate, "XlsxPath")) || hasSignatures && !string.IsNullOrEmpty(Str(candidate, "XlsxSignature")))
                formats.Add(("xlsx", Str(candidate, "XlsxPath") ?? "", xlsxSha, hasSignatures ? Str(candidate, "XlsxSignature") : null));
            if (!string.IsNullOrEmpty(Str(candidate, "PdfPath")) || hasSignatures && !string.IsNullOrEmpty(Str(candidate, "PdfSignature")))
                formats.Add(("pdf", Str(candidate, "PdfPath") ?? "", pdfSha, hasSignatures ? Str(candidate, "PdfSignature") : null));
            if (formats.Count == 0)
            {
                fileHashOk = false; signatureOk = false; details.Add("没有归档文件路径");
            }

            foreach (var (format, stored, sha, signature) in formats)
            {
                var full = ReportArchivePaths.Resolve(reportsRoot, stored);
                if (string.IsNullOrWhiteSpace(stored) || !File.Exists(full))
                {
                    fileHashOk = false; signatureOk = false; details.Add($"{format} 归档文件缺失");
                    continue;
                }
                var bytes = File.ReadAllBytes(full);
                if (!string.IsNullOrWhiteSpace(sha) && !string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), sha, StringComparison.OrdinalIgnoreCase))
                {
                    fileHashOk = false; details.Add($"{format} 哈希不符");
                }
                var check = ReportSignatureVerifier.Verify(bytes, signature, thumbprint);
                if (!check.Valid)
                {
                    signatureOk = false; details.Add($"{format} 签名：{check.Error ?? "无效"}");
                }
            }

            var approvalsOk = true;
            var runEntity = new ReportRun
            {
                Id = id, TemplateName = templateName, PeriodKey = periodKey, Version = version, XlsxSha256 = xlsxSha, PdfSha256 = pdfSha
            };
            foreach (var approval in approvals)
            {
                if (!ReportApprovalManifest.Matches(approval, runEntity))
                {
                    approvalsOk = false; details.Add($"审批 #{approval.Id} 签名清单与报表记录不符");
                }
                var check = ReportSignatureVerifier.Verify(Encoding.UTF8.GetBytes(approval.ManifestJson), approval.Signature, approval.SignerThumbprint);
                if (!check.Valid)
                {
                    approvalsOk = false; details.Add($"审批 #{approval.Id} 签名：{check.Error ?? "无效"}");
                }
            }

            var ok = fileHashOk && signatureOk && approvalsOk;
            var detail = details.Count == 0 ? null : string.Join("；", details);
            return new ReportSpotCheck(id, templateName, periodKey, version, StatusOf(approvals), approvals.Count,
                fileHashOk, signatureOk, approvalsOk, ok, detail);
        }
        catch (SqliteException)
        {
            return null;
        }
    }

    private static List<ReportApproval> ApprovalsOf(Dictionary<long, List<ReportApproval>> map, Dictionary<string, object?> run) =>
        map.TryGetValue(Long(run, "Id") ?? -1, out var list) ? list : [];

    private static Dictionary<long, List<ReportApproval>> LoadApprovals(SqliteConnection conn)
    {
        var result = new Dictionary<long, List<ReportApproval>>();
        if (!TableExists(conn, "ReportApprovals")) return result;
        string[] required = ["Id", "RunId", "Step", "Decision", "UserId", "UserName", "DisplayName", "Reason", "Ts", "ManifestJson", "Signature", "SignerThumbprint"];
        foreach (var column in required)
            if (!ColumnExists(conn, "ReportApprovals", column)) return result;

        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM ReportApprovals ORDER BY Ts, Id";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var row = ReadRow(reader);
            var approval = new ReportApproval
            {
                Id = Long(row, "Id") ?? 0,
                RunId = Long(row, "RunId") ?? 0,
                Step = Str(row, "Step") ?? "",
                Decision = Str(row, "Decision") ?? "",
                UserId = (int)(Long(row, "UserId") ?? 0),
                UserName = Str(row, "UserName") ?? "",
                DisplayName = Str(row, "DisplayName"),
                Reason = Str(row, "Reason") ?? "",
                Ts = Long(row, "Ts") ?? 0,
                ManifestJson = Str(row, "ManifestJson") ?? "",
                Signature = Str(row, "Signature") ?? "",
                SignerThumbprint = Str(row, "SignerThumbprint") ?? ""
            };
            if (!result.TryGetValue(approval.RunId, out var list)) result[approval.RunId] = list = [];
            list.Add(approval);
        }
        return result;
    }

    private static TraceabilitySpotCheck? CheckTraceability(string runtimeDb, string configDb)
    {
        if (!File.Exists(runtimeDb)) return null;
        try
        {
            using var conn = OpenReadOnly(runtimeDb);
            conn.Open();
            if (!TableExists(conn, "TraceabilityRecord") || !TableExists(conn, "TraceabilityAttempt")) return null;
            string[] recordColumns = ["Id", "CycleId", "JobId", "Sn", "Ts", "ValuesJson", "Acknowledged", "Simulated", "SnSource"];
            foreach (var column in recordColumns)
                if (!ColumnExists(conn, "TraceabilityRecord", column)) return null;

            // 优先选已确认的正式记录；只有未确认记录时也抽样并如实报告链路不完整。
            var record = ReadLatestRecord(conn, "WHERE Sn IS NOT NULL AND Sn <> '' AND Simulated = 0 AND Acknowledged = 1")
                ?? ReadLatestRecord(conn, "WHERE Sn IS NOT NULL AND Sn <> ''");
            if (record is null) return null;

            var sn = Str(record, "Sn") ?? "";
            var jobId = (int)(Long(record, "JobId") ?? 0);
            var recordId = Long(record, "Id") ?? 0;
            var cycleId = ToGuid(record.GetValueOrDefault("CycleId"));
            var snSource = Long(record, "SnSource");
            var reasons = new List<string>();

            // 追溯记录：已确认，值快照是非空 JSON 数组。
            var recordOk = Bool(record, "Acknowledged");
            if (!recordOk) reasons.Add("追溯记录未确认（Acknowledged=false）");
            try
            {
                using var doc = JsonDocument.Parse(Str(record, "ValuesJson") ?? "");
                if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
                {
                    recordOk = false; reasons.Add("追溯记录的值快照为空或不是数组");
                }
            }
            catch (JsonException)
            {
                recordOk = false; reasons.Add("追溯记录的值快照无法解析");
            }

            // 追溯尝试：同一 CycleId，SN 一致，应答 2（成功），已确认且已关闭。
            Dictionary<string, object?>? attempt = null;
            if (TableExists(conn, "TraceabilityAttempt"))
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT * FROM TraceabilityAttempt WHERE JobId = $job ORDER BY StartedTs DESC LIMIT 500";
                cmd.Parameters.AddWithValue("$job", jobId);
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var row = ReadRow(reader);
                    if (cycleId is not null && ToGuid(row.GetValueOrDefault("Id")) == cycleId) { attempt = row; break; }
                }
            }
            var attemptOk = attempt is not null;
            if (attempt is null)
            {
                reasons.Add($"缺少 CycleId={cycleId} 的追溯尝试记录");
            }
            else
            {
                if (!string.Equals(Str(attempt, "Sn"), sn, StringComparison.Ordinal)) { attemptOk = false; reasons.Add("追溯尝试的 SN 与记录不一致"); }
                if ((Long(attempt, "Reply") ?? -1) != 2) { attemptOk = false; reasons.Add($"追溯尝试未成功应答（Reply={Long(attempt, "Reply")}）"); }
                if (!Bool(attempt, "Acknowledged")) { attemptOk = false; reasons.Add("追溯尝试未收到 PLC 确认"); }
                if (Long(attempt, "ClosedTs") is null) { attemptOk = false; reasons.Add("追溯尝试未关闭"); }
                if ((Long(attempt, "FailureKind") ?? 0) != 0) { attemptOk = false; reasons.Add($"追溯尝试失败类型为 {Long(attempt, "FailureKind")}"); }
            }

            // 组态闭环：任务必须仍在还原出的配置库里。
            var jobInConfig = false;
            if (File.Exists(configDb))
            {
                using var config = OpenReadOnly(configDb);
                config.Open();
                if (TableExists(config, "TraceabilityJob"))
                {
                    using var cmd = config.CreateCommand();
                    cmd.CommandText = "SELECT 1 FROM TraceabilityJob WHERE Id = $id";
                    cmd.Parameters.AddWithValue("$id", jobId);
                    jobInConfig = cmd.ExecuteScalar() is not null;
                }
            }
            if (!jobInConfig) reasons.Add($"追溯任务 #{jobId} 不在还原出的配置库中");

            // 扫码流水：扫码来源（WebScan/Tcp/Serial）必须有触发采集记录；PLC 读 SN 或旧记录不要求。
            var scanEvents = 0;
            var triggered = 0;
            if (TableExists(conn, "TraceabilityScanEvent")
                && ColumnExists(conn, "TraceabilityScanEvent", "JobId") && ColumnExists(conn, "TraceabilityScanEvent", "Sn") && ColumnExists(conn, "TraceabilityScanEvent", "Kind"))
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT COUNT(*), SUM(CASE WHEN Kind = 1 THEN 1 ELSE 0 END) FROM TraceabilityScanEvent WHERE JobId = $job AND Sn = $sn";
                cmd.Parameters.AddWithValue("$job", jobId);
                cmd.Parameters.AddWithValue("$sn", sn);
                using var reader = cmd.ExecuteReader();
                if (reader.Read())
                {
                    scanEvents = reader.GetInt32(0);
                    triggered = reader.IsDBNull(1) ? 0 : reader.GetInt32(1);
                }
            }
            var needsScan = snSource is 1 or 2 or 3;
            var scanOk = !needsScan || triggered > 0;
            if (!scanOk) reasons.Add($"扫码来源为 {(TraceabilitySnSource)snSource!.Value} 但缺少触发采集的扫码流水");

            var ok = recordOk && attemptOk && jobInConfig && scanOk;
            return new TraceabilitySpotCheck(sn, jobId, recordId, scanEvents, attemptOk, recordOk, jobInConfig, scanOk, ok,
                reasons.Count == 0 ? null : string.Join("；", reasons));
        }
        catch (SqliteException)
        {
            return null;
        }
    }

    private static Dictionary<string, object?>? ReadLatestRecord(SqliteConnection conn, string where)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT * FROM TraceabilityRecord {where} ORDER BY Ts DESC, Id DESC LIMIT 1";
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadRow(reader) : null;
    }

    private static Dictionary<string, object?> ReadRow(SqliteDataReader reader)
    {
        var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < reader.FieldCount; i++)
            row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
        return row;
    }

    private static Guid? ToGuid(object? value) => value switch
    {
        Guid guid => guid,
        byte[] bytes when bytes.Length == 16 => new Guid(bytes),
        string text when Guid.TryParse(text, out var parsed) => parsed,
        _ => null
    };

    private static string? Str(Dictionary<string, object?> row, string key) => row.GetValueOrDefault(key)?.ToString();

    private static long? Long(Dictionary<string, object?> row, string key)
    {
        var value = row.GetValueOrDefault(key);
        return value switch
        {
            null => null,
            long l => l,
            int i => i,
            short s => s,
            byte b => b,
            string text when long.TryParse(text, out var parsed) => parsed,
            _ => Convert.ToInt64(value)
        };
    }

    private static bool Bool(Dictionary<string, object?> row, string key) => (Long(row, key) ?? 0) != 0;

    private static SqliteConnection OpenReadOnly(string path) =>
        new(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());

    private static bool TableExists(SqliteConnection conn, string table)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = $name";
        cmd.Parameters.AddWithValue("$name", table);
        return cmd.ExecuteScalar() is not null;
    }

    private static bool ColumnExists(SqliteConnection conn, string table, string column)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info(\"{table}\")";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static int Count(SqliteConnection conn, string table) =>
        TableExists(conn, table) ? CountWhere(conn, table, "1 = 1") : 0;

    private static int CountWhere(SqliteConnection conn, string table, string where)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM \"{table}\" WHERE {where}";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }
}
