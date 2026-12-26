using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Scada.Core.Models;

namespace Scada.Server.Ha;

public sealed record HaFaultDrillScenarioDefinition(string Id, string Name, string Category);

public static class HaFaultDrillMatrix
{
    public static readonly IReadOnlyList<HaFaultDrillScenarioDefinition> RequiredScenarios =
    [
        new("primary_power_loss", "主节点突然断电", "node"),
        new("primary_process_kill", "主节点进程被杀", "process"),
        new("primary_network_isolation", "主节点网络隔离", "network"),
        new("standby_network_isolation", "备节点网络隔离", "network"),
        new("both_nodes_unreachable", "两节点同时失联", "node"),
        new("witness_unavailable", "见证节点不可用", "witness"),
        new("clock_skew", "时钟偏移", "clock"),
        new("lease_timeout", "租约超时", "lease"),
        new("database_disconnect", "数据库连接断开", "database"),
        new("gateway_disconnect", "网关连接断开", "gateway"),
        new("network_rejoin", "网络恢复后重新加入", "network"),
        new("dual_primary_risk", "双主风险", "safety"),
        new("control_during_takeover", "接管期间控制请求", "control"),
        new("alarm_during_takeover", "接管期间报警事件", "alarm"),
        new("history_during_takeover", "接管期间历史写入", "history")
    ];

    public static readonly IReadOnlyList<(string Code, string Description)> RequiredAcceptance =
    [
        ("single_writer", "任意时刻只有一个节点获得写入资格"),
        ("takeover_state_visible", "接管过程有明确状态"),
        ("no_takeover_flapping", "接管失败后不会反复抖动"),
        ("old_primary_fenced", "网络恢复后旧主不能直接继续写入"),
        ("control_not_duplicated", "接管期间控制命令不会重复执行"),
        ("alarm_not_duplicated", "接管期间报警不会重复产生"),
        ("result_visible_log_api", "接管结果可通过日志和接口确认"),
        ("report_archived", "故障演练报告可归档并校验")
    ];

    public static IReadOnlyList<string> Validate(HaFaultDrillReport? report)
    {
        var problems = new List<string>();
        if (report is null) return ["报告为空"];
        if (report.Version != HaFaultDrillArchive.FormatVersion)
            problems.Add($"不支持的报告版本：{report.Version}");
        if (string.IsNullOrWhiteSpace(report.Id))
            problems.Add("缺少报告编号 Id");
        if (string.IsNullOrWhiteSpace(report.NodeId))
            problems.Add("缺少执行节点 NodeId");
        if (report.CompletedAt < report.StartedAt)
            problems.Add("CompletedAt 早于 StartedAt");
        if (report.DurationMs < 0)
            problems.Add("DurationMs 不能为负");
        var scenarios = report.Scenarios ?? [];
        var acceptance = report.Acceptance ?? [];
        if (scenarios.Count > 0)
        {
            var duplicate = scenarios.Where(x => x is not null).GroupBy(x => x.Id ?? "", StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault(g => g.Count() > 1);
            if (duplicate is not null) problems.Add($"场景重复：{duplicate.Key}");
            foreach (var scenario in scenarios)
            {
                if (scenario is null) { problems.Add("场景项为空"); continue; }
                if (string.IsNullOrWhiteSpace(scenario.Id)) problems.Add("场景缺少 Id");
                if (string.IsNullOrWhiteSpace(scenario.Name)) problems.Add($"场景 {scenario.Id} 缺少名称");
                var checks = scenario.Checks ?? [];
                if (scenario.Passed && checks.Any(x => x is null || !x.Passed))
                    problems.Add($"场景 {scenario.Id} 标记通过但包含失败检查项");
                if (scenario.DurationMs < 0) problems.Add($"场景 {scenario.Id} 耗时不能为负");
            }
        }
        else
        {
            problems.Add("报告至少需要一个故障场景");
        }

        if (acceptance.Count > 0)
        {
            var duplicate = acceptance.Where(x => x is not null).GroupBy(x => x.Code ?? "", StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault(g => g.Count() > 1);
            if (duplicate is not null) problems.Add($"验收项重复：{duplicate.Key}");
            foreach (var item in acceptance)
            {
                if (item is null) { problems.Add("验收项为空"); continue; }
                if (string.IsNullOrWhiteSpace(item.Code)) problems.Add("验收项缺少 Code");
                if (string.IsNullOrWhiteSpace(item.Description)) problems.Add($"验收项 {item.Code} 缺少说明");
            }
        }
        else
        {
            problems.Add("报告至少需要一个验收项");
        }
        if (report.Ok && scenarios.Any(x => !x.Passed))
            problems.Add("报告标记通过但存在失败场景");
        if (report.Ok && acceptance.Any(x => !x.Passed))
            problems.Add("报告标记通过但存在未通过验收项");
        return problems;
    }

    public static bool CoversFullMatrix(HaFaultDrillReport report)
    {
        var scenarioIds = (report.Scenarios ?? []).Where(x => x is not null && !string.IsNullOrWhiteSpace(x.Id))
            .Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var acceptanceCodes = (report.Acceptance ?? []).Where(x => x is not null && !string.IsNullOrWhiteSpace(x.Code))
            .Select(x => x.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return RequiredScenarios.All(x => scenarioIds.Contains(x.Id))
            && RequiredAcceptance.All(x => acceptanceCodes.Contains(x.Code));
    }

    public static IReadOnlyList<string> MissingForFullMatrix(HaFaultDrillReport report)
    {
        var scenarioIds = (report.Scenarios ?? []).Where(x => x is not null && !string.IsNullOrWhiteSpace(x.Id))
            .Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var acceptanceCodes = (report.Acceptance ?? []).Where(x => x is not null && !string.IsNullOrWhiteSpace(x.Code))
            .Select(x => x.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return RequiredScenarios.Where(x => !scenarioIds.Contains(x.Id)).Select(x => "scenario:" + x.Id)
            .Concat(RequiredAcceptance.Where(x => !acceptanceCodes.Contains(x.Code)).Select(x => "acceptance:" + x.Code))
            .ToArray();
    }
}

public sealed record HaFaultDrillCheck(
    string Code,
    string Description,
    bool Passed,
    string Detail);

public sealed record HaFaultDrillScenario(
    string Id,
    string Name,
    string Injection,
    string Outcome,
    bool Passed,
    long DurationMs,
    IReadOnlyList<HaFaultDrillCheck> Checks);

public sealed record HaFaultDrillAcceptance(
    string Code,
    string Description,
    bool Passed,
    string Evidence);

public sealed record HaFaultDrillReport
{
    public int Version { get; init; } = HaFaultDrillArchive.FormatVersion;
    public string Id { get; init; } = "";
    public string NodeId { get; init; } = "";
    public string ExecutedBy { get; init; } = "";
    public string Environment { get; init; } = "";
    public string Topology { get; init; } = "";
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset CompletedAt { get; init; }
    public long DurationMs { get; init; }
    public bool Ok { get; init; }
    public bool CoversFullMatrix { get; init; }
    public IReadOnlyList<HaFaultDrillScenario> Scenarios { get; init; } = [];
    public IReadOnlyList<HaFaultDrillAcceptance> Acceptance { get; init; } = [];
    public IReadOnlyList<string> Artifacts { get; init; } = [];
    public string? Summary { get; init; }
}

public sealed record HaFaultDrillArchiveEntry(
    string Id,
    string DirectoryName,
    string FileName,
    string MarkdownFileName,
    string ChecksumsFileName,
    string Sha256,
    string MarkdownSha256,
    long Bytes,
    DateTimeOffset ArchivedAt,
    bool Ok,
    int ScenarioCount,
    long DurationMs,
    bool CoversFullMatrix);

public sealed record HaFaultDrillArchiveVerification(
    string DirectoryName,
    bool Ok,
    IReadOnlyList<string> Problems);

/// <summary>
/// HA 故障演练报告归档：每次演练写入独立目录（report.json + report.md + checksums.sha256），
/// 采用临时目录生成后原子改名，重启后可查询、校验与下载。
/// </summary>
public sealed class HaFaultDrillArchive
{
    public const int FormatVersion = 1;
    public const int MaxReports = 100;
    internal const string JsonFileName = "ha-fault-drill.json";
    internal const string MarkdownFileName = "ha-fault-drill.md";
    internal const string ChecksumsFileName = "checksums.sha256";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    private static readonly UTF8Encoding Utf8 = new(false);
    private readonly object _gate = new();
    private readonly ILogger? _logger;

    public HaFaultDrillArchive(string root, ILogger? logger = null)
    {
        Root = Path.GetFullPath(root);
        _logger = logger;
    }

    public string Root { get; }

    public async Task<HaFaultDrillArchiveEntry> ArchiveAsync(
        HaFaultDrillReport report, CancellationToken cancellationToken = default)
    {
        var problems = HaFaultDrillMatrix.Validate(report);
        if (problems.Count > 0)
            throw new InvalidOperationException("故障演练报告无效：" + string.Join("；", problems));
        var normalized = report with { CoversFullMatrix = HaFaultDrillMatrix.CoversFullMatrix(report) };
        var safeId = SafeId(normalized.Id);
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var json = JsonSerializer.Serialize(normalized, Json);
        var jsonBytes = Utf8.GetBytes(json + "\n");
        var markdown = RenderMarkdown(normalized, jsonBytes);
        var markdownBytes = Utf8.GetBytes(markdown);
        var sha = Convert.ToHexString(SHA256.HashData(jsonBytes)).ToLowerInvariant();
        var mdSha = Convert.ToHexString(SHA256.HashData(markdownBytes)).ToLowerInvariant();
        lock (_gate)
        {
            Directory.CreateDirectory(Root);
            var baseName = "ha-fault-drill-" + stamp + "-" + safeId;
            for (var i = 2; Directory.Exists(Path.Combine(Root, baseName)); i++)
                baseName = "ha-fault-drill-" + stamp + "-" + safeId + "-" + i.ToString(CultureInfo.InvariantCulture);
            var destination = Path.Combine(Root, baseName);
            var staging = Path.Combine(Root, ".tmp-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            try
            {
                File.WriteAllBytes(Path.Combine(staging, JsonFileName), jsonBytes);
                File.WriteAllBytes(Path.Combine(staging, MarkdownFileName), markdownBytes);
                File.WriteAllText(Path.Combine(staging, ChecksumsFileName),
                    $"{sha}  {JsonFileName}\n{mdSha}  {MarkdownFileName}\n", Utf8);
                VerifyDirectory(staging, out var verifyProblems);
                if (verifyProblems.Count > 0)
                    throw new InvalidOperationException("演练报告归档自检失败：" + string.Join("；", verifyProblems));
                Directory.Move(staging, destination);
            }
            finally
            {
                try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { }
            }
            Prune();
            var entry = new HaFaultDrillArchiveEntry(
                normalized.Id,
                baseName,
                baseName + "/" + JsonFileName,
                baseName + "/" + MarkdownFileName,
                baseName + "/" + ChecksumsFileName,
                sha,
                mdSha,
                jsonBytes.LongLength,
                DateTimeOffset.UtcNow,
                normalized.Ok,
                normalized.Scenarios.Count,
                normalized.DurationMs,
                normalized.CoversFullMatrix);
            _logger?.LogInformation("HA 故障演练报告已归档：{Id} → {Dir}（{Bytes} 字节，SHA-256 {Sha}）",
                normalized.Id, destination, jsonBytes.LongLength, sha);
            return entry;
        }
    }

    public IReadOnlyList<HaFaultDrillArchiveEntry> List()
    {
        if (!Directory.Exists(Root)) return [];
        var entries = new List<HaFaultDrillArchiveEntry>();
        foreach (var directory in Directory.EnumerateDirectories(Root, "ha-fault-drill-*")
                     .OrderByDescending(x => Path.GetFileName(x), StringComparer.Ordinal))
        {
            var jsonPath = Path.Combine(directory, JsonFileName);
            var mdPath = Path.Combine(directory, MarkdownFileName);
            if (!File.Exists(jsonPath) || !File.Exists(mdPath)) continue;
            try
            {
                var report = JsonSerializer.Deserialize<HaFaultDrillReport>(File.ReadAllText(jsonPath), Json);
                if (report is null) continue;
                var bytes = File.ReadAllBytes(jsonPath);
                var mdBytes = File.ReadAllBytes(mdPath);
                entries.Add(new HaFaultDrillArchiveEntry(
                    report.Id,
                    Path.GetFileName(directory),
                    Path.GetFileName(directory) + "/" + JsonFileName,
                    Path.GetFileName(directory) + "/" + MarkdownFileName,
                    Path.GetFileName(directory) + "/" + ChecksumsFileName,
                    Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
                    Convert.ToHexString(SHA256.HashData(mdBytes)).ToLowerInvariant(),
                    bytes.LongLength,
                    new DateTimeOffset(Directory.GetCreationTimeUtc(directory), TimeSpan.Zero),
                    report.Ok,
                    report.Scenarios.Count,
                    report.DurationMs,
                    HaFaultDrillMatrix.CoversFullMatrix(report)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                _logger?.LogWarning(ex, "读取 HA 故障演练归档失败：{Directory}", directory);
            }
        }
        return entries;
    }

    public HaFaultDrillReport? Get(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var entry = List().FirstOrDefault(x =>
            string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase)
            || string.Equals(x.DirectoryName, id, StringComparison.OrdinalIgnoreCase));
        if (entry is null) return null;
        try
        {
            var root = Path.GetFullPath(Root) + Path.DirectorySeparatorChar;
            var path = Path.GetFullPath(Path.Combine(Root, entry.DirectoryName, JsonFileName));
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(path)) return null;
            return JsonSerializer.Deserialize<HaFaultDrillReport>(File.ReadAllText(path), Json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger?.LogWarning(ex, "读取 HA 故障演练报告失败：{Id}", id);
            return null;
        }
    }

    public HaFaultDrillArchiveVerification Verify(string idOrDirectory)
    {
        var entry = List().FirstOrDefault(x =>
            string.Equals(x.Id, idOrDirectory, StringComparison.OrdinalIgnoreCase)
            || string.Equals(x.DirectoryName, idOrDirectory, StringComparison.OrdinalIgnoreCase));
        if (entry is null) return new(idOrDirectory, false, ["归档不存在"]);
        var root = Path.GetFullPath(Root) + Path.DirectorySeparatorChar;
        var directory = Path.GetFullPath(Path.Combine(Root, entry.DirectoryName));
        if (!directory.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(directory))
            return new(entry.DirectoryName, false, ["归档目录越界或不存在"]);
        VerifyDirectory(directory, out var problems);
        return new(entry.DirectoryName, problems.Count == 0, problems);
    }

    private static void VerifyDirectory(string directory, out List<string> problems)
    {
        problems = [];
        var checksums = Path.Combine(directory, ChecksumsFileName);
        if (!File.Exists(checksums))
        {
            problems.Add("缺少 checksums.sha256");
            return;
        }
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in File.ReadAllLines(checksums))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (line.Length < 67 || line[64] != ' ')
            {
                problems.Add("checksums.sha256 行格式无效");
                continue;
            }
            var expected = line[..64];
            var file = line[65] is ' ' or '*' ? line[66..] : line[65..].TrimStart();
            if (string.IsNullOrWhiteSpace(file))
            {
                problems.Add("checksums.sha256 包含空路径");
                continue;
            }
            if (!seen.Add(file))
            {
                problems.Add($"checksums.sha256 包含重复路径：{file}");
                continue;
            }
            var path = Path.GetFullPath(Path.Combine(directory, file));
            if (!path.StartsWith(Path.GetFullPath(directory) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                problems.Add($"校验路径越界：{file}");
                continue;
            }
            if (!File.Exists(path))
            {
                problems.Add($"缺少归档文件：{file}");
                continue;
            }
            var actual = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                problems.Add($"摘要不符：{file}");
        }
        foreach (var required in new[] { JsonFileName, MarkdownFileName })
            if (!seen.Contains(required))
                problems.Add($"checksums.sha256 缺少条目：{required}");
    }

    private static string RenderMarkdown(HaFaultDrillReport report, byte[] jsonBytes)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# SCADA 主备故障演练报告");
        sb.AppendLine();
        sb.AppendLine($"- 报告编号：`{report.Id}`");
        sb.AppendLine($"- 结果：{(report.Ok ? "通过" : "失败")}");
        sb.AppendLine($"- 覆盖完整矩阵：{(HaFaultDrillMatrix.CoversFullMatrix(report) ? "是" : "否")}");
        sb.AppendLine($"- 执行节点：{report.NodeId}");
        sb.AppendLine($"- 执行人：{report.ExecutedBy}");
        sb.AppendLine($"- 拓扑：{report.Topology}");
        sb.AppendLine($"- 环境：{report.Environment}");
        sb.AppendLine($"- 开始：{report.StartedAt:O}");
        sb.AppendLine($"- 完成：{report.CompletedAt:O}");
        sb.AppendLine($"- 总耗时：{report.DurationMs} ms");
        sb.AppendLine($"- JSON SHA-256：`{Convert.ToHexString(SHA256.HashData(jsonBytes)).ToLowerInvariant()}`");
        if (!string.IsNullOrWhiteSpace(report.Summary)) sb.AppendLine($"- 摘要：{report.Summary}");
        sb.AppendLine();
        sb.AppendLine("## 故障场景");
        sb.AppendLine();
        sb.AppendLine("| 场景 | 类别 | 结果 | 耗时(ms) | 注入 | 结果说明 |");
        sb.AppendLine("|---|---|---|---:|---|---|");
        var definitions = HaFaultDrillMatrix.RequiredScenarios.ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var scenario in report.Scenarios)
        {
            var category = definitions.TryGetValue(scenario.Id, out var def) ? def.Category : "custom";
            sb.AppendLine($"| {Cell(scenario.Name)} | {category} | {(scenario.Passed ? "通过" : "失败")} | {scenario.DurationMs} | {Cell(scenario.Injection)} | {Cell(scenario.Outcome)} |");
        }
        sb.AppendLine();
        sb.AppendLine("## 验收标准");
        sb.AppendLine();
        sb.AppendLine("| 编号 | 标准 | 结果 | 证据 |");
        sb.AppendLine("|---|---|---|---|");
        foreach (var item in report.Acceptance)
            sb.AppendLine($"| {Cell(item.Code)} | {Cell(item.Description)} | {(item.Passed ? "通过" : "失败")} | {Cell(item.Evidence)} |");
        if (report.Artifacts.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## 证据文件");
            foreach (var artifact in report.Artifacts) sb.AppendLine($"- `{artifact}`");
        }
        return sb.ToString();
    }

    private static string Cell(string? value) => (value ?? "").Replace("|", "\\|", StringComparison.Ordinal).Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);

    private static string SafeId(string id)
    {
        var chars = id.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '-').ToArray();
        var result = new string(chars).Trim('-');
        return string.IsNullOrWhiteSpace(result) ? "drill" : result[..Math.Min(result.Length, 64)];
    }

    private void Prune()
    {
        try
        {
            var stale = Directory.EnumerateDirectories(Root, "ha-fault-drill-*")
                .OrderByDescending(x => Path.GetFileName(x), StringComparer.Ordinal)
                .Skip(MaxReports)
                .ToArray();
            foreach (var directory in stale)
            {
                var full = Path.GetFullPath(directory);
                if (!full.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
                Directory.Delete(full, true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger?.LogWarning(ex, "清理过期 HA 故障演练归档失败");
        }
    }
}
