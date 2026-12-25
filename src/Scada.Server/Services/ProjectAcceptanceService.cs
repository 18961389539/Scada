using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Security;
using Scada.Core.Versioning;
using Scada.Data;
using Scada.Data.Auditing;
using Scada.Engine.Control;
using Scada.Engine.History;
using Scada.Engine.Maintenance;
using Scada.Engine.Realtime;
using Scada.Server.Desktop;
using Scada.Server.Ha;
using Scada.Server.Screens;

namespace Scada.Server.Services;

/// <summary>
/// 项目交付验收中心：捕获配置 + 运行数据快照，按 11 大类 36 条只读规则评估并归档报告。
/// 默认验收全程不向现场设备写任何值；涉及设备动作的测试（如写入测试）必须先在
/// <see cref="IssueAuthorizationAsync"/> 取得独立授权，并在执行时提交现场条件确认，
/// 未执行的动作测试在报告中记为 not-executed，不能自动判为通过。
/// 同一快照可重复评估（重检未通过项），评估器不读取实时状态，结果保持一致。
/// </summary>
public sealed partial class ProjectAcceptanceService
{
    public const int MaxStoredReports = 50;
    public const int MaxStoredWriteTests = 50;
    public const int MaxStoredAuthorizations = 200;
    public const string WriteTestSource = "项目交付验收·独立写入测试";
    public const string ConfigVersionEmpty = "未建立";
    public const string PhaseFat = "fat";
    public const string PhaseSat = "sat";
    public const string PhasePrecheck = "precheck";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    private static readonly JsonSerializerOptions ScreenJson = new(JsonSerializerDefaults.Web);

    private readonly IDbContextFactory<ConfigDbContext> _configFactory;
    private readonly IDbContextFactory<RuntimeDbContext> _runtimeFactory;
    private readonly IOptions<ScadaSettings> _options;
    private readonly ICollectorControl _collector;
    private readonly HistoryWriterService _historyWriter;
    private readonly HistorySpool _historySpool;
    private readonly HistoryLossLog _historyLossLog;
    private readonly HistoryQuarantineStore _quarantineStore;
    private readonly HistoryQueryService _historyQuery;
    private readonly IRealtimeCache _realtime;
    private readonly BackupService _backups;
    private readonly BackupScheduler _backupScheduler;
    private readonly GatewayCenterService _gateways;
    private readonly DesktopClientRegistry _desktopClients;
    private readonly ControlCommandService _commands;
    private readonly HaCoordinator _ha;
    private readonly AuditOutboxHealthState _auditOutbox;
    private readonly TimeProvider _clock;
    private readonly IProjectAcceptanceSystemProbe _systemProbe;
    private readonly BusinessScenarioService? _scenarios;
    private readonly ILogger<ProjectAcceptanceService>? _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ProjectAcceptanceService(
        IDbContextFactory<ConfigDbContext> configFactory,
        IDbContextFactory<RuntimeDbContext> runtimeFactory,
        IOptions<ScadaSettings> options,
        ICollectorControl collector,
        HistoryWriterService historyWriter,
        HistorySpool historySpool,
        HistoryLossLog historyLossLog,
        HistoryQuarantineStore quarantineStore,
        HistoryQueryService historyQuery,
        IRealtimeCache realtime,
        BackupService backups,
        BackupScheduler backupScheduler,
        GatewayCenterService gateways,
        DesktopClientRegistry desktopClients,
        ControlCommandService commands,
        HaCoordinator ha,
        AuditOutboxHealthState auditOutbox,
        TimeProvider clock,
        IProjectAcceptanceSystemProbe systemProbe,
        BusinessScenarioService? scenarios = null,
        ILogger<ProjectAcceptanceService>? logger = null)
    {
        _configFactory = configFactory;
        _runtimeFactory = runtimeFactory;
        _options = options;
        _collector = collector;
        _historyWriter = historyWriter;
        _historySpool = historySpool;
        _historyLossLog = historyLossLog;
        _quarantineStore = quarantineStore;
        _historyQuery = historyQuery;
        _realtime = realtime;
        _backups = backups;
        _backupScheduler = backupScheduler;
        _gateways = gateways;
        _desktopClients = desktopClients;
        _commands = commands;
        _ha = ha;
        _auditOutbox = auditOutbox;
        _clock = clock;
        _systemProbe = systemProbe;
        _scenarios = scenarios;
        _logger = logger;
    }

    public string Root => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_options.Value.ConfigDbPath))!, "acceptance");
    private string WriteTestsRoot => Path.Combine(Root, "write-tests");
    private string AuthorizationsRoot => Path.Combine(Root, "device-action-authorizations");

    /// <summary>验收阶段：fat=工厂验收，sat=现场验收，precheck=只读预检（不计入设备动作项）。</summary>
    public static string NormalizePhase(string? phase)
    {
        if (string.IsNullOrWhiteSpace(phase)) return PhaseFat;
        var value = phase.Trim().ToLowerInvariant();
        return value is PhaseFat or PhaseSat or PhasePrecheck
            ? value
            : throw new ArgumentException($"未知的验收阶段：{phase}（支持 fat、sat、precheck）");
    }

    public static string PhaseLabel(string? phase) => phase switch
    {
        PhaseSat => "现场验收（SAT）",
        PhasePrecheck => "只读预检",
        _ => "工厂验收（FAT）"
    };

    // -----------------------------------------------------------------------
    // 执行验收 / 重检 / 查询 / 对比
    // -----------------------------------------------------------------------

    public async Task<ProjectAcceptanceReport> RunAsync(string checkedBy, CancellationToken ct = default, string? phase = null)
    {
        var normalizedPhase = NormalizePhase(phase);
        var watch = Stopwatch.StartNew();
        var snapshot = await CaptureSnapshotAsync(ct);
        IReadOnlyList<ProjectAcceptanceDeviceAction> actions = [];
        if (normalizedPhase != PhasePrecheck)
        {
            var writeTests = await ReadAllWriteTestsAsync(ct);
            actions = BuildDeviceActions(snapshot, writeTests);
        }
        var (categories, summary) = ProjectAcceptanceEvaluator.Evaluate(snapshot, actions);
        var report = BuildReport(snapshot, categories, summary, "acceptance", snapshot.CapturedTs,
            watch.ElapsedMilliseconds, checkedBy, null, [], normalizedPhase, actions);
        await StoreReportAsync(report, snapshot, ct);
        _logger?.LogInformation(
            "Project acceptance {ReportId} ({Phase}) finished: {Status} ({Failed} failed, {Warnings} warnings, {NotExecuted} not-executed)",
            report.Id, normalizedPhase, summary.Status, summary.Failed, summary.Warnings, summary.NotExecuted);
        return report;
    }

    /// <summary>只重检未通过（失败/警告/未执行）的检查项，或重检调用方指定的检查项；始终基于原报告快照。</summary>
    public async Task<ProjectAcceptanceReport> RecheckAsync(string reportId, IReadOnlyCollection<string>? ruleKeys,
        string checkedBy, CancellationToken ct = default)
    {
        var watch = Stopwatch.StartNew();
        var stored = await LoadStoredAsync(reportId, ct)
            ?? throw new KeyNotFoundException($"未找到验收报告 {reportId}");
        var snapshot = stored.Snapshot
            ?? throw new InvalidOperationException("该报告没有保存数据快照，无法按同一快照重检");

        var existingChecks = stored.Report.Categories.SelectMany(category => category.Checks)
            .ToDictionary(check => check.RuleKey, StringComparer.Ordinal);
        if (ProjectAcceptanceRuleCatalog.Rules.Any(rule => !existingChecks.ContainsKey(rule.Key)))
            throw new ArgumentException("该报告由旧版验收规则生成，请重新执行验收");
        static bool IsRecheckable(string status) => status is ProjectAcceptanceStatus.Fail or ProjectAcceptanceStatus.Warning
            or ProjectAcceptanceStatus.NotExecuted;

        var targets = new List<string>();
        if (ruleKeys is { Count: > 0 })
        {
            foreach (var key in ruleKeys.Distinct(StringComparer.Ordinal))
            {
                if (ProjectAcceptanceRuleCatalog.Find(key) is null)
                    throw new ArgumentException($"未知的验收检查项：{key}");
                if (!existingChecks.TryGetValue(key, out var check))
                    throw new ArgumentException($"验收报告不包含检查项：{key}");
                if (!IsRecheckable(check.Status))
                    throw new ArgumentException("只能重新检查未通过的检查项");
                targets.Add(key);
            }
        }
        else
        {
            targets.AddRange(stored.Report.Categories.SelectMany(category => category.Checks)
                .Where(check => IsRecheckable(check.Status))
                .Select(check => check.RuleKey));
            if (targets.Count == 0)
                throw new ArgumentException("所有检查项均已通过或为不适用，没有需要重新检查的失败项");
        }

        var targetSet = targets.ToHashSet(StringComparer.Ordinal);
        var reevaluated = targets.Select(key => ProjectAcceptanceEvaluator.EvaluateRule(snapshot, key))
            .ToDictionary(check => check.RuleKey, StringComparer.Ordinal);

        var categories = new List<ProjectAcceptanceCategoryResult>();
        foreach (var definition in ProjectAcceptanceRuleCatalog.Categories)
        {
            var checks = new List<ProjectAcceptanceCheckResult>();
            foreach (var rule in definition.Rules)
            {
                checks.Add(targetSet.Contains(rule.Key) && reevaluated.TryGetValue(rule.Key, out var fresh)
                    ? fresh : existingChecks[rule.Key]);
            }
            var categoryStatus = ProjectAcceptanceStatus.NotApplicable;
            foreach (var check in checks)
                categoryStatus = ProjectAcceptanceStatus.Worst(categoryStatus, check.Status);
            categories.Add(new ProjectAcceptanceCategoryResult(definition.Key, definition.Name, definition.Description,
                categoryStatus, checks.Count(c => c.Status == ProjectAcceptanceStatus.Pass),
                checks.Count(c => c.Status == ProjectAcceptanceStatus.Warning),
                checks.Count(c => c.Status == ProjectAcceptanceStatus.Fail), checks,
                checks.Count(c => c.Status == ProjectAcceptanceStatus.NotExecuted),
                checks.Count(c => c.Status == ProjectAcceptanceStatus.NotApplicable)));
        }
        var actions = stored.Report.DeviceActions ?? [];
        var summary = Summarize(categories, actions);
        var orderedTargets = ProjectAcceptanceRuleCatalog.Rules.Select(rule => rule.Key)
            .Where(targetSet.Contains).ToList();
        var report = BuildReport(snapshot, categories, summary, "recheck", NowMs(),
            watch.ElapsedMilliseconds, checkedBy, stored.Report.Id, orderedTargets,
            string.IsNullOrWhiteSpace(stored.Report.Phase) ? PhaseFat : stored.Report.Phase, actions);
        await StoreReportAsync(report, snapshot, ct);
        return report;
    }

    private static ProjectAcceptanceSummary Summarize(IReadOnlyList<ProjectAcceptanceCategoryResult> categories,
        IReadOnlyList<ProjectAcceptanceDeviceAction> actions)
    {
        int passed = 0, warnings = 0, failed = 0, notExecuted = 0, notApplicable = 0, errors = 0, warningFindings = 0;
        var overall = ProjectAcceptanceStatus.Pass;
        foreach (var category in categories)
        {
            foreach (var check in category.Checks)
            {
                if (check.Status == ProjectAcceptanceStatus.Fail) failed++;
                else if (check.Status == ProjectAcceptanceStatus.Warning) warnings++;
                else if (check.Status == ProjectAcceptanceStatus.NotExecuted) notExecuted++;
                else if (check.Status == ProjectAcceptanceStatus.NotApplicable) notApplicable++;
                else if (check.Status == ProjectAcceptanceStatus.Pass) passed++;
                else failed++; // 未知状态不得归入通过：计入不能签收的失败数，原码经 Worst 保留在汇总状态中
                foreach (var finding in check.Findings)
                {
                    if (finding.Severity == ProjectAcceptanceSeverity.Error) errors++;
                    else warningFindings++;
                }
                if (check.Status != ProjectAcceptanceStatus.NotApplicable)
                    overall = ProjectAcceptanceStatus.Worst(overall, check.Status);
            }
        }
        var actionPassed = actions.Count(action => action.Status == ProjectAcceptanceStatus.Pass);
        var actionFailed = actions.Count(action => action.Status == ProjectAcceptanceStatus.Fail);
        var actionNotExecuted = actions.Count(action => action.Status == ProjectAcceptanceStatus.NotExecuted);
        var actionNotApplicable = actions.Count(action => action.Status == ProjectAcceptanceStatus.NotApplicable);
        foreach (var action in actions)
        {
            if (action.Status == ProjectAcceptanceStatus.Fail) errors++;
            if (action.Status != ProjectAcceptanceStatus.Pass && action.Status != ProjectAcceptanceStatus.NotApplicable)
                overall = ProjectAcceptanceStatus.Worst(overall, action.Status);
        }
        return new ProjectAcceptanceSummary(overall, ProjectAcceptanceStatus.ResultText(overall), categories.Count,
            passed + warnings + failed + notExecuted + notApplicable, passed, warnings, failed, errors, warningFindings,
            notExecuted, notApplicable, actions.Count, actionPassed, actionFailed, actionNotExecuted, actionNotApplicable);
    }

    private ProjectAcceptanceReport BuildReport(ProjectAcceptanceSnapshot snapshot,
        IReadOnlyList<ProjectAcceptanceCategoryResult> categories, ProjectAcceptanceSummary summary,
        string kind, long checkedTs, long durationMs, string checkedBy, string? previousReportId,
        IReadOnlyList<string> recheckedRuleKeys, string phase, IReadOnlyList<ProjectAcceptanceDeviceAction> deviceActions)
    {
        var configHash = Sha256Hex(JsonSerializer.SerializeToUtf8Bytes(snapshot.Config, Json));
        var dataHash = Sha256Hex(JsonSerializer.SerializeToUtf8Bytes(new
        {
            snapshot.CapturedTs, snapshot.Runtime, snapshot.Realtime, snapshot.Alarms, snapshot.History, snapshot.Backup,
            snapshot.Gateways, snapshot.Ha, snapshot.Database, snapshot.Audit, snapshot.System, snapshot.Versions,
            snapshot.ConfigVersion, snapshot.ConfigContentHash
        }, Json));
        var snapshotHash = Sha256Hex(Encoding.UTF8.GetBytes($"{configHash}:{dataHash}"));
        var resultHash = Sha256Hex(JsonSerializer.SerializeToUtf8Bytes(new { categories, deviceActions }, Json));
        var sequence = NextReportSequenceLocked();
        var id = $"AR{sequence:D4}-{Guid.NewGuid().ToString("N")[..6]}";
        var binding = new ProjectAcceptanceBinding(snapshot.ServerVersion, snapshot.ConfigVersion,
            snapshot.ConfigContentHash, configHash, snapshotHash, dataHash, resultHash);
        return new ProjectAcceptanceReport(id, sequence, kind, snapshot.ProjectName, snapshot.ServerVersion,
            snapshot.ConfigVersion, checkedTs, durationMs, checkedBy, snapshotHash, configHash, dataHash,
            resultHash, true, summary, categories, recheckedRuleKeys, previousReportId,
            string.IsNullOrWhiteSpace(phase) ? PhaseFat : phase, snapshot.ConfigContentHash, binding, deviceActions);
    }

    private static IReadOnlyList<ProjectAcceptanceDeviceAction> BuildDeviceActions(ProjectAcceptanceSnapshot snapshot,
        IReadOnlyList<ProjectAcceptanceWriteTestReport> writeTests)
    {
        var enabledDeviceIds = snapshot.Config.Devices.Where(device => device.Enabled)
            .Select(device => device.Id).ToHashSet();
        var candidates = snapshot.Config.Tags
            .Where(tag => tag.Kind == "Physical" && tag.Writable && tag.DataType != "String"
                && tag.DeviceId is int deviceId && enabledDeviceIds.Contains(deviceId))
            .OrderBy(tag => tag.Id).ToList();
        if (candidates.Count == 0) return [];
        var actions = new List<ProjectAcceptanceDeviceAction>();
        foreach (var tag in candidates)
        {
            var targetId = tag.Id.ToString(CultureInfo.InvariantCulture);
            var matching = writeTests
                .Where(record => record.TagId == tag.Id
                    && string.Equals(record.ProductVersion, snapshot.ServerVersion, StringComparison.Ordinal)
                    && string.Equals(record.ConfigVersion, snapshot.ConfigVersion, StringComparison.Ordinal)
                    && !string.IsNullOrWhiteSpace(record.AuthorizationId)
                    && !string.IsNullOrWhiteSpace(record.AuthorizedBy)
                    && record.SiteConditionsConfirmed
                    && !string.IsNullOrWhiteSpace(record.SiteConfirmedBy))
                .OrderByDescending(record => record.CheckedTs).ThenByDescending(record => record.Id, StringComparer.Ordinal)
                .FirstOrDefault();
            if (matching is null)
            {
                actions.Add(new ProjectAcceptanceDeviceAction($"write-test:tag:{tag.Id}", "write-test",
                    $"设备写入测试·{tag.Name}", "tag", targetId, tag.Name, ProjectAcceptanceStatus.NotExecuted,
                    "未执行经独立授权与现场条件确认的写入测试", null, null, null, null, null, null,
                    snapshot.ServerVersion, snapshot.ConfigVersion));
                continue;
            }
            actions.Add(new ProjectAcceptanceDeviceAction($"write-test:tag:{tag.Id}", "write-test",
                $"设备写入测试·{tag.Name}", "tag", targetId, tag.Name,
                matching.Success ? ProjectAcceptanceStatus.Pass : ProjectAcceptanceStatus.Fail,
                matching.Message, matching.Id, matching.AuthorizationId, matching.AuthorizedBy,
                matching.SiteConfirmedBy, matching.CheckedTs, matching.CheckedBy,
                matching.ProductVersion, matching.ConfigVersion));
        }
        return actions;
    }

    public async Task<IReadOnlyList<ProjectAcceptanceReportSummary>> ListAsync(int limit = 30)
    {
        var stored = await ReadAllStoredAsync();
        return stored.OrderByDescending(item => item.Report.Sequence).Take(Math.Clamp(limit, 1, 200))
            .Select(item => ToSummary(item.Report)).ToList();
    }

    public async Task<ProjectAcceptanceReport?> GetAsync(string id) => (await LoadStoredAsync(id))?.Report;

    /// <summary>读取归档报告及快照，供客户交付材料导出使用。</summary>
    public async Task<ProjectAcceptanceStoredReport?> GetStoredAsync(string id, CancellationToken ct = default) =>
        await LoadStoredAsync(id, ct);

    public async Task<ProjectAcceptanceReport?> GetLatestAsync()
    {
        var stored = await ReadAllStoredAsync();
        return stored.OrderByDescending(item => item.Report.Sequence).FirstOrDefault()?.Report;
    }

    public async Task<ProjectAcceptanceComparison> CompareAsync(string? fromId, string? toId)
    {
        var stored = (await ReadAllStoredAsync()).OrderBy(item => item.Report.Sequence).ToList();
        if (stored.Count == 0) throw new ArgumentException("尚无验收报告，无法对比");
        ProjectAcceptanceStoredReport to;
        if (string.IsNullOrWhiteSpace(toId))
        {
            to = stored[^1];
        }
        else
        {
            to = stored.FirstOrDefault(item => string.Equals(item.Report.Id, toId, StringComparison.Ordinal))
                ?? throw new KeyNotFoundException($"未找到验收报告 {toId}");
        }
        ProjectAcceptanceStoredReport from;
        if (string.IsNullOrWhiteSpace(fromId))
        {
            var index = stored.IndexOf(to);
            if (index <= 0) throw new ArgumentException("至少需要两份验收报告才能进行版本对比");
            from = stored[index - 1];
        }
        else
        {
            from = stored.FirstOrDefault(item => string.Equals(item.Report.Id, fromId, StringComparison.Ordinal))
                ?? throw new KeyNotFoundException($"未找到验收报告 {fromId}");
        }
        if (string.Equals(from.Report.Id, to.Report.Id, StringComparison.Ordinal))
            throw new ArgumentException("对比的两份报告不能相同");
        return ProjectAcceptanceEvaluator.Compare(from.Report, to.Report);
    }

    // -----------------------------------------------------------------------
    // 独立设备动作测试：独立授权 + 现场条件确认（只由显式入口调用，默认验收不触碰）
    // -----------------------------------------------------------------------

    public async Task<ProjectAcceptanceDeviceActionAuthorization> IssueAuthorizationAsync(
        string kind, int? tagId, string requestedBy, string authorizedBy, string? reason, int? validMinutes,
        CancellationToken ct = default)
    {
        if (!string.Equals(kind, "write-test", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"未知的设备动作测试类型：{kind}");
        if (string.IsNullOrWhiteSpace(authorizedBy))
            throw new ArgumentException("必须填写独立授权人");
        if (string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException("必须填写设备动作测试的授权原因");
        if (validMinutes is < 1 or > 1440)
            throw new ArgumentException("授权有效期必须在 1–1440 分钟之间");
        if (tagId is not int id)
            throw new ArgumentException("写入测试授权必须指定测点编号");
        await using var configDb = await _configFactory.CreateDbContextAsync(ct);
        var tag = await configDb.Tags.AsNoTracking().FirstOrDefaultAsync(item => item.Id == id, ct)
            ?? throw new KeyNotFoundException($"未找到测点 {id}");
        if (tag.Kind != TagKind.Physical || !tag.Writable || tag.DataType == TagDataType.String)
            throw new ArgumentException("只有可写的数值采集测点才能申请写入测试授权");
        if (tag.DeviceId is not int deviceId)
            throw new ArgumentException("测点未绑定采集设备");
        var device = await configDb.Devices.AsNoTracking().FirstOrDefaultAsync(item => item.Id == deviceId, ct)
            ?? throw new ArgumentException($"测点绑定的设备 #{deviceId} 不存在");
        if (!device.Enabled)
            throw new ArgumentException("设备未启用，不能申请写入测试授权");
        var now = NowMs();
        var authorization = new ProjectAcceptanceDeviceActionAuthorization(
            $"DA-{DateTimeOffset.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid().ToString("N")[..6]}",
            "write-test", "tag", id.ToString(CultureInfo.InvariantCulture), tag.Name,
            requestedBy, authorizedBy.Trim(), reason.Trim(), now, now + (validMinutes ?? 30) * 60_000L, "active");
        await StoreAuthorizationAsync(authorization, ct);
        return authorization;
    }

    public async Task<IReadOnlyList<ProjectAcceptanceDeviceActionAuthorization>> ListAuthorizationsAsync(int limit = 50)
    {
        EnsureRoot();
        if (!Directory.Exists(AuthorizationsRoot)) return [];
        var items = new List<ProjectAcceptanceDeviceActionAuthorization>();
        foreach (var file in Directory.GetFiles(AuthorizationsRoot, "*.json"))
        {
            try
            {
                var stored = JsonSerializer.Deserialize<ProjectAcceptanceDeviceActionAuthorizationStored>(
                    await File.ReadAllTextAsync(file), Json);
                if (stored?.Authorization is { } authorization && !string.IsNullOrWhiteSpace(authorization.Id))
                    items.Add(NormalizeAuthorization(authorization));
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                _logger?.LogWarning(ex, "跳过无法读取的设备动作授权 {File}", file);
            }
        }
        return items.OrderByDescending(item => item.CreatedTs).Take(Math.Clamp(limit, 1, MaxStoredAuthorizations)).ToList();
    }

    private ProjectAcceptanceDeviceActionAuthorization NormalizeAuthorization(ProjectAcceptanceDeviceActionAuthorization authorization) =>
        authorization.Status == "active" && authorization.ExpiresTs <= NowMs()
            ? authorization with { Status = "expired" }
            : authorization;

    private async Task<ProjectAcceptanceDeviceActionAuthorization?> LoadAuthorizationAsync(string id, CancellationToken ct)
    {
        if (!IsSafeId(id)) return null;
        var path = Path.Combine(AuthorizationsRoot, id + ".json");
        if (!File.Exists(path)) return null;
        try
        {
            var stored = JsonSerializer.Deserialize<ProjectAcceptanceDeviceActionAuthorizationStored>(
                await File.ReadAllTextAsync(path, ct), Json);
            return stored?.Authorization is { } authorization ? NormalizeAuthorization(authorization) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _logger?.LogWarning(ex, "读取设备动作授权失败 {Id}", id);
            return null;
        }
    }

    private async Task StoreAuthorizationAsync(ProjectAcceptanceDeviceActionAuthorization authorization, CancellationToken ct)
    {
        EnsureRoot();
        Directory.CreateDirectory(AuthorizationsRoot);
        await _gate.WaitAsync(ct);
        try
        {
            var path = Path.Combine(AuthorizationsRoot, authorization.Id + ".json");
            await File.WriteAllTextAsync(path,
                JsonSerializer.Serialize(new ProjectAcceptanceDeviceActionAuthorizationStored { Authorization = authorization }, Json), ct);
            PruneDirectory(AuthorizationsRoot, MaxStoredAuthorizations);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task MarkAuthorizationConsumedAsync(string id, string consumedBy, string recordId, CancellationToken ct)
    {
        var existing = await LoadAuthorizationAsync(id, ct);
        if (existing is null || existing.Status != "active") return;
        var consumed = existing with
        {
            Status = "consumed", ConsumedTs = NowMs(), ConsumedBy = consumedBy, ConsumedByRecordId = recordId
        };
        await StoreAuthorizationAsync(consumed, ct);
    }

    public async Task<ProjectAcceptanceWriteTestReport> RunWriteTestAsync(int tagId, double value, bool confirm,
        ControlActor actor, string? authorizationId = null, ProjectAcceptanceSiteConditions? siteConditions = null,
        CancellationToken ct = default)
    {
        if (!confirm)
            throw new ArgumentException("请确认已了解写入测试会操作现场设备");
        // 涉及设备动作：必须先完成独立授权与现场条件确认，二者缺一不可。
        if (siteConditions is null)
            throw new ArgumentException("设备动作测试必须提交现场条件确认");
        if (!siteConditions.FieldPersonnelPresent || !siteConditions.EquipmentInSafeState || !siteConditions.SiteConditionsChecked)
            throw new ArgumentException("现场条件未全部确认（现场人员、设备安全状态、现场条件核对），不能执行设备动作测试");
        if (string.IsNullOrWhiteSpace(siteConditions.ConfirmedBy))
            throw new ArgumentException("必须填写现场条件确认人");
        if (string.IsNullOrWhiteSpace(authorizationId))
            throw new ArgumentException("设备动作测试必须提供独立授权编号");

        var watch = Stopwatch.StartNew();
        var authorization = await LoadAuthorizationAsync(authorizationId, ct)
            ?? throw new KeyNotFoundException($"未找到设备动作授权 {authorizationId}");
        if (authorization.Status != "active")
            throw new ArgumentException("设备动作授权已失效、已使用或已被撤销，请重新申请独立授权");
        if (authorization.ExpiresTs <= NowMs())
            throw new ArgumentException("设备动作授权已过期，请重新申请独立授权");
        if (authorization.Kind != "write-test"
            || !string.Equals(authorization.TargetId, tagId.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
            throw new ArgumentException("设备动作授权与本次测试目标不匹配");

        await using var configDb = await _configFactory.CreateDbContextAsync(ct);
        var tag = await configDb.Tags.AsNoTracking().FirstOrDefaultAsync(item => item.Id == tagId, ct)
            ?? throw new KeyNotFoundException($"未找到测点 {tagId}");
        if (tag.Kind != TagKind.Physical || !tag.Writable)
            throw new ArgumentException("只有可写的采集测点才能执行写入测试");
        if (tag.DataType == TagDataType.String)
            throw new ArgumentException("写入测试只支持数值测点，文本测点请使用正式控制流程");
        if (tag.DeviceId is not int deviceId)
            throw new ArgumentException("测点未绑定采集设备");
        var device = await configDb.Devices.AsNoTracking().FirstOrDefaultAsync(item => item.Id == deviceId, ct);
        var deviceName = device?.Name ?? $"设备 #{deviceId}";
        var latestConfigVersion = await configDb.ConfigVersions.AsNoTracking().OrderByDescending(item => item.Id)
            .Select(item => new { item.Id, item.ContentSha256 }).FirstOrDefaultAsync(ct);
        var configVersion = latestConfigVersion is null ? ConfigVersionEmpty : $"v{latestConfigVersion.Id}";
        var configContentHash = latestConfigVersion?.ContentSha256 ?? "";
        var checkedTs = NowMs();
        var source = WriteTestSource;
        var confirmedBy = siteConditions.ConfirmedBy.Trim();
        var note = string.IsNullOrWhiteSpace(siteConditions.Note) ? null : siteConditions.Note.Trim();

        ProjectAcceptanceWriteTestReport Finish(bool success, double? readBack, string message, string? sourceText = null) =>
            new(NewWriteTestId(), _options.Value.SiteName, ProductVersion.Current, checkedTs,
                actor.UserName, deviceId, deviceName, tag.Id, tag.Name, value, success, readBack,
                message, Math.Max(watch.ElapsedMilliseconds, 1), sourceText ?? source,
                configVersion, configContentHash, authorization.Id, authorization.AuthorizedBy,
                true, confirmedBy, note);

        async Task<ProjectAcceptanceWriteTestReport> CompleteAsync(ProjectAcceptanceWriteTestReport report, CancellationToken token)
        {
            await StoreWriteTestAsync(report, token);
            await MarkAuthorizationConsumedAsync(authorization.Id, actor.UserName, report.Id, token);
            return report;
        }

        var check = await _commands.CheckAndGrantAsync(tagId, value, actor, ct);
        if (check is null)
            throw new KeyNotFoundException($"未找到测点 {tagId}");
        if (check.Refusals.Count > 0)
        {
            var refused = Finish(false, null, string.Join("；", check.Refusals));
            return await CompleteAsync(refused, ct);
        }
        if (check.DualApproval)
        {
            var dual = Finish(false, null, "该测点要求双人复核，不能通过独立写入测试直接下发，请使用控制页正式流程");
            return await CompleteAsync(dual, ct);
        }

        var result = await _commands.SubmitAsync(new ControlSubmission(
            tagId, value, actor, ControlOrigin.Operator, source, Confirmed: true, RequestId: Guid.NewGuid()), ct);
        var report = Finish(result.Success, result.ReadBack, string.IsNullOrWhiteSpace(result.Message)
            ? (result.Success ? "写入测试成功" : "写入测试失败") : result.Message);
        return await CompleteAsync(report, ct);
    }

    public async Task<IReadOnlyList<ProjectAcceptanceWriteTestReport>> ListWriteTestsAsync(int limit = 20)
    {
        var items = await ReadAllWriteTestsAsync(CancellationToken.None);
        return items.OrderByDescending(item => item.CheckedTs).Take(Math.Clamp(limit, 1, 200)).ToList();
    }

    /// <summary>按编号读取单条写入测试记录，供分层验收用例校验真实动作证据的版本、授权与双人身份。</summary>
    public async Task<ProjectAcceptanceWriteTestReport?> GetWriteTestAsync(string id, CancellationToken ct = default)
    {
        if (!IsSafeId(id)) return null;
        EnsureRoot();
        var path = Path.Combine(WriteTestsRoot, id + ".json");
        if (!File.Exists(path)) return null;
        try
        {
            var stored = JsonSerializer.Deserialize<ProjectAcceptanceWriteTestStored>(await File.ReadAllTextAsync(path, ct), Json);
            return stored?.Report;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _logger?.LogWarning(ex, "读取写入测试记录失败 {Id}", id);
            return null;
        }
    }

    private async Task<List<ProjectAcceptanceWriteTestReport>> ReadAllWriteTestsAsync(CancellationToken ct)
    {
        EnsureRoot();
        if (!Directory.Exists(WriteTestsRoot)) return [];
        var items = new List<ProjectAcceptanceWriteTestReport>();
        foreach (var file in Directory.GetFiles(WriteTestsRoot, "*.json"))
        {
            try
            {
                var stored = JsonSerializer.Deserialize<ProjectAcceptanceWriteTestStored>(await File.ReadAllTextAsync(file, ct), Json);
                if (stored?.Report is { } report && !string.IsNullOrWhiteSpace(report.Id)) items.Add(report);
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                _logger?.LogWarning(ex, "跳过无法读取的写入测试记录 {File}", file);
            }
        }
        return items;
    }

    private async Task StoreWriteTestAsync(ProjectAcceptanceWriteTestReport report, CancellationToken ct)
    {
        EnsureRoot();
        Directory.CreateDirectory(WriteTestsRoot);
        await _gate.WaitAsync(ct);
        try
        {
            var path = Path.Combine(WriteTestsRoot, report.Id + ".json");
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new ProjectAcceptanceWriteTestStored { Report = report }, Json), ct);
            PruneDirectory(WriteTestsRoot, MaxStoredWriteTests);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string NewWriteTestId() => $"WT-{DateTimeOffset.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid().ToString("N")[..6]}";

    // -----------------------------------------------------------------------
    // 报告归档
    // -----------------------------------------------------------------------

    private void EnsureRoot() => Directory.CreateDirectory(Root);

    private async Task StoreReportAsync(ProjectAcceptanceReport report, ProjectAcceptanceSnapshot snapshot, CancellationToken ct)
    {
        EnsureRoot();
        await _gate.WaitAsync(ct);
        try
        {
            var stored = new ProjectAcceptanceStoredReport { Report = report, Snapshot = snapshot };
            var path = Path.Combine(Root, report.Id + ".json");
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(stored, Json), ct);
            PruneDirectory(Root, MaxStoredReports);
        }
        finally
        {
            _gate.Release();
        }
    }

    private void PruneDirectory(string directory, int keep)
    {
        var files = Directory.GetFiles(directory, "*.json")
            .Select(path => new FileInfo(path))
            .OrderByDescending(info => info.LastWriteTimeUtc)
            .Skip(keep)
            .ToList();
        foreach (var file in files)
        {
            try { file.Delete(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger?.LogWarning(ex, "清理旧验收归档失败 {File}", file.FullName);
            }
        }
    }

    private int NextReportSequenceLocked()
    {
        EnsureRoot();
        var max = 0;
        foreach (var file in Directory.GetFiles(Root, "*.json"))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                if (doc.RootElement.TryGetProperty("report", out var report)
                    && report.TryGetProperty("sequence", out var sequence)
                    && sequence.TryGetInt32(out var value))
                    max = Math.Max(max, value);
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                // 损坏的旧归档不影响新报告编号。
            }
        }
        return max + 1;
    }

    private async Task<ProjectAcceptanceStoredReport?> LoadStoredAsync(string id, CancellationToken ct = default)
    {
        if (!IsSafeId(id)) return null;
        var path = Path.Combine(Root, id + ".json");
        if (!File.Exists(path)) return null;
        try
        {
            return JsonSerializer.Deserialize<ProjectAcceptanceStoredReport>(await File.ReadAllTextAsync(path, ct), Json);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _logger?.LogWarning(ex, "读取验收报告失败 {Id}", id);
            return null;
        }
    }

    private async Task<List<ProjectAcceptanceStoredReport>> ReadAllStoredAsync()
    {
        EnsureRoot();
        var list = new List<ProjectAcceptanceStoredReport>();
        foreach (var file in Directory.GetFiles(Root, "*.json"))
        {
            try
            {
                var stored = JsonSerializer.Deserialize<ProjectAcceptanceStoredReport>(await File.ReadAllTextAsync(file), Json);
                if (stored?.Report is { } report && !string.IsNullOrWhiteSpace(report.Id)) list.Add(stored);
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                _logger?.LogWarning(ex, "跳过无法读取的验收报告 {File}", file);
            }
        }
        return list;
    }

    private static bool IsSafeId(string? id) =>
        !string.IsNullOrWhiteSpace(id) && id.Length <= 80
        && id.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_');

    private static ProjectAcceptanceReportSummary ToSummary(ProjectAcceptanceReport report) => new(
        report.Id, report.Sequence, report.Kind, report.ProjectName, report.ProductVersion, report.ConfigVersion,
        report.CheckedTs, report.CheckedBy, report.SnapshotHash, report.ResultHash,
        report.Summary.Status, report.Summary.ResultText, report.Summary.Passed, report.Summary.Warnings,
        report.Summary.Failed, report.Summary.Errors, report.Summary.WarningFindings,
        report.PreviousReportId, report.RecheckedRuleKeys,
        string.IsNullOrWhiteSpace(report.Phase) ? PhaseFat : report.Phase,
        report.Summary.NotExecuted, report.Summary.NotApplicable,
        report.Summary.DeviceActionsFailed + report.Summary.DeviceActionsNotExecuted);

    // -----------------------------------------------------------------------
    // 快照捕获
    // -----------------------------------------------------------------------

    public async Task<ProjectAcceptanceSnapshot> CaptureSnapshotAsync(CancellationToken ct = default)
    {
        var settings = _options.Value;
        var now = NowMs();
        await using var db = await _configFactory.CreateDbContextAsync(ct);
        await using var runtime = await _runtimeFactory.CreateDbContextAsync(ct);

        var devices = await db.Devices.AsNoTracking().OrderBy(item => item.Id).ToListAsync(ct);
        var channels = await db.Channels.AsNoTracking().OrderBy(item => item.Id).ToListAsync(ct);
        var gatewayConfigs = await db.Gateways.AsNoTracking().OrderBy(item => item.Id).ToListAsync(ct);
        var tags = await db.Tags.AsNoTracking().OrderBy(item => item.Id).ToListAsync(ct);
        var alarmRules = await db.AlarmRules.AsNoTracking().OrderBy(item => item.Id).ToListAsync(ct);
        var dependencies = await db.TagDependencies.AsNoTracking().OrderBy(item => item.TagId).ThenBy(item => item.InputTagId).ToListAsync(ct);
        var controlPoints = await db.ControlPoints.AsNoTracking().OrderBy(item => item.Id).ToListAsync(ct);
        var sequences = await db.ControlSequences.AsNoTracking().OrderBy(item => item.Id).ToListAsync(ct);
        var screens = await db.ProcessScreens.AsNoTracking().OrderBy(item => item.Id).ToListAsync(ct);
        var users = await db.Users.AsNoTracking().OrderBy(item => item.Id).ToListAsync(ct);
        var roles = await db.AccessRoles.AsNoTracking().OrderBy(item => item.Id).ToListAsync(ct);
        var assignments = await db.UserRoleAssignments.AsNoTracking().OrderBy(item => item.Id).ToListAsync(ct);
        var areas = await db.Areas.AsNoTracking().OrderBy(item => item.Id).ToListAsync(ct);
        var latestConfigVersion = await db.ConfigVersions.AsNoTracking().OrderByDescending(item => item.Id)
            .Select(item => new { item.Id, item.ContentSha256 }).FirstOrDefaultAsync(ct);

        var configVersion = latestConfigVersion is null ? ConfigVersionEmpty : $"v{latestConfigVersion.Id}";
        var configContentHash = latestConfigVersion?.ContentSha256 ?? "";
        var tagNames = tags.ToDictionary(tag => tag.Id, tag => tag.Name);
        var deviceNames = devices.ToDictionary(device => device.Id, device => device.Name);
        var channelMap = channels.ToDictionary(channel => channel.Id);
        var gatewayConfigMap = gatewayConfigs.ToDictionary(gateway => gateway.Id);
        var tagMap = tags.ToDictionary(tag => tag.Id);
        var publishedIds = screens.Where(screen => !string.IsNullOrWhiteSpace(screen.PublishedJson))
            .Select(screen => screen.Id).ToHashSet();

        var config = new ProjectAcceptanceConfigSnapshot
        {
            Devices = devices.Select(device =>
            {
                var validationIssues = ConfigurationValidator.DeviceIssues(device, settings).Select(issue => issue.Message).ToList();
                var optionsValid = true;
                var optionsError = "";
                if (!string.IsNullOrWhiteSpace(device.ProtocolOptions))
                {
                    try { using var _ = JsonDocument.Parse(device.ProtocolOptions); }
                    catch (JsonException ex) { optionsValid = false; optionsError = ex.Message; }
                }
                var endpointKind = ChannelProtocols.UsesSerial(device.Protocol) ? "serial"
                    : ChannelProtocols.UsesHostPort(device.Protocol) ? "tcp" : "other";
                return new AcceptanceDevice
                {
                    Id = device.Id, Name = device.Name, AreaId = device.AreaId, Enabled = device.Enabled,
                    Critical = device.Critical, Simulation = device.SimulationEnabled, Protocol = device.Protocol.ToString(),
                    EndpointKind = endpointKind, Host = device.Host, Port = device.Port, SerialPort = device.SerialPort,
                    TimeoutMs = device.TimeoutMs, PollIntervalMs = device.PollIntervalMs, GatewayId = device.GatewayId,
                    ChannelId = device.ChannelId, ChannelExists = device.ChannelId is int cid && channelMap.ContainsKey(cid),
                    ChannelEnabled = device.ChannelId is int ce && channelMap.TryGetValue(ce, out var ch) && ch.Enabled,
                    GatewayExists = device.GatewayId is int gid && gatewayConfigMap.ContainsKey(gid),
                    GatewayEnabled = device.GatewayId is int ge && gatewayConfigMap.TryGetValue(ge, out var gw) && gw.Enabled,
                    ProtocolOptionsValid = optionsValid, ProtocolOptionsError = optionsError,
                    ValidationIssues = validationIssues
                };
            }).ToList(),
            Channels = channels.Select(channel => new AcceptanceChannel
            {
                Id = channel.Id, Name = channel.Name, Enabled = channel.Enabled, Protocol = channel.Protocol.ToString(),
                Host = channel.Host, Port = channel.Port, SerialPort = channel.SerialPort, TimeoutMs = channel.TimeoutMs
            }).ToList(),
            Gateways = gatewayConfigs.Select(gateway => new AcceptanceGatewayConfig
            {
                Id = gateway.Id, Name = gateway.Name, Enabled = gateway.Enabled
            }).ToList(),
            Tags = tags.Select(tag =>
            {
                var deviceArea = tag.DeviceId is int did && devices.FirstOrDefault(device => device.Id == did) is { } dev ? dev.AreaId : (int?)null;
                return new AcceptanceTag
                {
                    Id = tag.Id, Name = tag.Name, DeviceId = tag.DeviceId,
                    DeviceName = tag.DeviceId is int id && deviceNames.TryGetValue(id, out var name) ? name : null,
                    AreaId = tag.AreaId ?? deviceArea, Kind = tag.Kind.ToString(), Expression = tag.Expression,
                    CalculationEnabled = tag.CalculationEnabled, JobId = tag.JobId, JobOutput = tag.JobOutput,
                    Area = tag.Area.ToString(), Address = tag.Address, DbNumber = tag.DbNumber, BitOffset = tag.BitOffset,
                    DataType = tag.DataType.ToString(), TextLength = tag.TextLength, Writable = tag.Writable,
                    ArchiveMode = tag.ArchiveMode.ToString(), ArchivePeriodSec = tag.ArchivePeriodSec,
                    MinValue = tag.MinValue, MaxValue = tag.MaxValue, Unit = tag.Unit
                };
            }).ToList(),
            AlarmRules = alarmRules.Select(rule => new AcceptanceAlarmRule
            {
                Id = rule.Id, Key = rule.Key, TagId = rule.TagId,
                TagName = tagNames.TryGetValue(rule.TagId, out var tagName) ? tagName : "",
                Type = rule.Type.ToString(), ActiveWhen = rule.ActiveWhen.ToString(), Threshold = rule.Threshold,
                Level = rule.Level.ToString(), DelaySec = rule.DelaySec, RecoverDeadband = rule.RecoverDeadband,
                Enabled = rule.Enabled, OutOfService = rule.OutOfService,
                OutOfServiceReason = rule.OutOfServiceReason ?? "", OffDelaySec = rule.OffDelaySec,
                ResponseTimeSec = rule.ResponseTimeSec,
                BitIndex = rule.BitIndex, Expression = rule.Expression ?? "", SuppressTagId = rule.SuppressTagId,
                TagExists = tagMap.ContainsKey(rule.TagId),
                SuppressTagExists = rule.SuppressTagId is int sid && tagMap.ContainsKey(sid),
                TagMin = rule.TagId is int tid && tagMap.TryGetValue(tid, out var targetTag) ? targetTag.MinValue : null,
                TagMax = rule.TagId is int tmax && tagMap.TryGetValue(tmax, out var maxTag) ? maxTag.MaxValue : null,
                TagDataType = rule.TagId is int tdt && tagMap.TryGetValue(tdt, out var dtTag) ? dtTag.DataType.ToString() : "",
                ExpressionTagIds = ExtractTagIds(rule.Expression)
            }).ToList(),
            TagDependencies = dependencies.Select(item => new AcceptanceTagDependency { TagId = item.TagId, InputTagId = item.InputTagId }).ToList(),
            ControlPoints = controlPoints.Select(point => new AcceptanceControlPoint
            {
                Id = point.Id, TagId = point.TagId, DualApproval = point.DualApproval, RequireConfirm = point.RequireConfirm,
                LimitMin = point.LimitMin, LimitMax = point.LimitMax, MaxStep = point.MaxStep,
                PermitExpression = point.PermitExpression, FeedbackExpression = point.FeedbackExpression,
                FeedbackTimeoutMs = point.FeedbackTimeoutMs,
                ReferencedTagIds = ExtractTagIds(point.PermitExpression).Concat(ExtractTagIds(point.FeedbackExpression)).Distinct().Order().ToList()
            }).ToList(),
            Sequences = sequences.Select(sequence => BuildSequenceSnapshot(sequence)).ToList(),
            Screens = await BuildScreenSnapshotsAsync(db, screens, tagMap, publishedIds, ct),
            Users = users.Select(user => new AcceptanceUser
            {
                Id = user.Id, UserName = user.UserName, DisplayName = user.DisplayName,
                Role = user.Role.ToString(), Enabled = user.Enabled, MustChangePassword = user.MustChangePassword
            }).ToList(),
            Roles = roles.Select(role => new AcceptanceRole
            {
                Id = role.Id, Name = role.Name, Permissions = Permissions.Names(role.Permissions).ToList()
            }).ToList(),
            RoleAssignments = assignments.Select(item => new AcceptanceRoleAssignment
            {
                Id = item.Id, UserId = item.UserId, RoleId = item.RoleId, AreaId = item.AreaId
            }).ToList(),
            Areas = areas.Select(area => new AcceptanceArea { Id = area.Id, Name = area.Name }).ToList()
        };

        // ---- 运行态 ----
        var statuses = _collector.GetStatuses().OrderBy(item => item.DeviceId).Select(status => new AcceptanceDeviceStatus
        {
            DeviceId = status.DeviceId, Online = status.Online, Error = status.Error, LastPollTs = status.LastPollTs,
            LastCycleMs = status.LastCycleMs, CommFailures = status.CommFailures, ErrorCause = status.ErrorCause.ToString()
        }).ToList();
        var controlRequests = await runtime.ControlRequests.AsNoTracking()
            .Where(item => item.Status == ControlRequestStatus.Pending || item.Status == ControlRequestStatus.Executing)
            .OrderBy(item => item.RequestedTs).ThenBy(item => item.Id).ToListAsync(ct);
        var localCommands = await runtime.LocalControlCommands.AsNoTracking()
            .Where(item => item.State == "Running" || item.State == "Pending" || item.State == "Unknown")
            .OrderBy(item => item.CreatedTs).ThenBy(item => item.Id).ToListAsync(ct);
        var gatewayCommands = await runtime.GatewayCommands.AsNoTracking()
            .Where(item => item.State == "Queued" || item.State == "Reserved" || item.State == "Authorized")
            .OrderBy(item => item.CreatedTs).ThenBy(item => item.Id).ToListAsync(ct);
        var sequenceRuns = await runtime.ControlSequenceRuns.AsNoTracking()
            .Where(item => item.Status == ControlRunStatus.Running)
            .OrderBy(item => item.StartedTs).ThenBy(item => item.Id).ToListAsync(ct);
        var recipeDownloads = await runtime.RecipeDownloads.AsNoTracking()
            .Where(item => item.Status == RecipeDownloadStatus.Pending || item.Status == RecipeDownloadStatus.Running)
            .OrderBy(item => item.CreatedTs).ThenBy(item => item.Id).ToListAsync(ct);
        var leases = await runtime.MomentaryLeases.AsNoTracking().OrderBy(item => item.CreatedTs).ThenBy(item => item.Id).ToListAsync(ct);
        var lockouts = await runtime.ControlLockouts.AsNoTracking()
            .Where(item => item.RemovedTs == null).OrderBy(item => item.PlacedTs).ThenBy(item => item.Id).ToListAsync(ct);
        var localModes = await runtime.DeviceControlStates.AsNoTracking()
            .Where(item => item.Mode == DeviceControlMode.Local).OrderBy(item => item.DeviceId).ToListAsync(ct);

        var runtimeSnapshot = new ProjectAcceptanceRuntimeSnapshot
        {
            DeviceStatuses = statuses,
            ControlRequests = controlRequests.Select(item => new AcceptanceControlRequest
            {
                Id = item.Id, Kind = item.Kind, Status = item.Status.ToString(), TagId = item.TagId,
                SequenceId = item.SequenceId, RequestedBy = item.RequestedBy, RequestedTs = item.RequestedTs,
                ExpiresTs = item.ExpiresTs, Source = item.Source
            }).ToList(),
            LocalCommands = localCommands.Select(item => new AcceptanceCommand
            {
                Id = item.Id, DeviceId = item.DeviceId, TagId = item.TagId, State = item.State,
                CreatedTs = item.CreatedTs, ExpiresTs = 0
            }).ToList(),
            GatewayCommands = gatewayCommands.Select(item => new AcceptanceCommand
            {
                Id = item.Id, GatewayId = item.GatewayId, DeviceId = item.DeviceId, TagId = item.TagId,
                State = item.State, CreatedTs = item.CreatedTs, ExpiresTs = item.ExpiresTs
            }).ToList(),
            SequenceRuns = sequenceRuns.Select(item => new AcceptanceSequenceRun
            {
                Id = item.Id, SequenceId = item.SequenceId, SequenceName = item.SequenceName,
                AreaId = item.AreaId, Status = item.Status.ToString(), StartedTs = item.StartedTs
            }).ToList(),
            RecipeDownloads = recipeDownloads.Select(item => new AcceptanceRecipeDownload
            {
                Id = item.Id, RecipeName = item.RecipeName, Status = item.Status.ToString(), CreatedTs = item.CreatedTs
            }).ToList(),
            MomentaryLeases = leases.Select(item => new AcceptanceMomentaryLease
            {
                Id = item.Id, TagId = item.TagId,
                TagName = tagNames.TryGetValue(item.TagId, out var leaseTag) ? leaseTag : $"测点 #{item.TagId}",
                State = item.State.ToString(), Kind = item.Kind.ToString(), UserName = item.UserName, Source = item.Source,
                CreatedTs = item.CreatedTs, StartDeadlineTs = item.StartDeadlineTs, ExpiresTs = item.ExpiresTs
            }).ToList(),
            Lockouts = lockouts.Select(item => new AcceptanceLockout
            {
                Id = item.Id, DeviceId = item.DeviceId, TagId = item.TagId, Kind = item.Kind.ToString(),
                Reason = item.Reason, PlacedBy = item.PlacedBy, PlacedTs = item.PlacedTs
            }).ToList(),
            LocalControlStates = localModes.Select(item => new AcceptanceDeviceControlMode
            {
                DeviceId = item.DeviceId, Mode = item.Mode.ToString(), Reason = item.Reason ?? "", ChangedTs = item.ChangedTs,
                ChangedBy = item.ChangedBy ?? ""
            }).ToList()
        };

        // ---- 历史数据 ----
        var diag = _historyWriter.Diagnostics();
        var spoolPending = _historySpool.DescribePending();
        var lossWindows = _historyLossLog.DetailedSnapshot();
        var lossSummary = _historyLossLog.Summary();
        var historyRoot = Path.GetFullPath(settings.HistoryRoot);
        string[] historyDbFiles = Directory.Exists(historyRoot)
            ? Directory.GetFiles(historyRoot, "*.db", SearchOption.TopDirectoryOnly) : [];
        var history = new ProjectAcceptanceHistorySnapshot
        {
            ArchiveRoot = historyRoot,
            ArchiveRootExists = Directory.Exists(historyRoot),
            HistoryDbFiles = historyDbFiles.Length,
            HistoryDbBytes = historyDbFiles.Sum(path => new FileInfo(path).Length),
            WriterDegraded = diag.Degraded,
            DegradedSinceTs = diag.DegradedSinceTs,
            PendingMemoryRecords = diag.PendingMemoryRecords,
            PendingMemoryBytes = diag.PendingMemoryBytes,
            PendingSpoolRecords = diag.PendingSpoolRecords,
            PendingSpoolBytes = diag.PendingSpoolBytes,
            LostRecords = diag.Lost,
            ActualLostSamples = lossSummary.ActualLostSamples,
            DiagnosticEvents = lossSummary.DiagnosticEvents,
            EstimatedRangeWindows = lossSummary.EstimatedRangeWindows,
            RecoveryPendingWindows = lossSummary.RecoveryPendingWindows,
            RecoveryCompletedWindows = lossSummary.RecoveryCompletedWindows,
            DbWriteFailures = diag.DbWriteFailures,
            SpoolWriteFailures = diag.SpoolWriteFailures,
            SpoolDroppedBatches = diag.SpoolDroppedBatches,
            SpoolCorruptLines = diag.SpoolCorruptLines,
            Balanced = diag.Balanced,
            Unaccounted = diag.Unaccounted,
            MemoryMaxRecords = diag.MemoryMaxRecords,
            MemoryMaxBytes = diag.MemoryMaxBytes,
            SpoolMaxBytes = settings.HistorySpoolMaxBytes,
            SpoolSegments = spoolPending.Segments,
            SpoolPendingSamples = spoolPending.ApproxCount,
            QuarantineRecords = _historySpool.QuarantineRecordCount,
            QuarantinePending = _historySpool.QuarantinePendingCount,
            LossWindows = lossWindows.Select(window => new AcceptanceHistoryLossWindow
            {
                Kind = window.Kind.ToString(), TagId = window.TagId, From = window.From, To = window.To,
                Detail = window.Detail, Count = window.Count,
                DeviceId = window.DeviceId, EventId = window.EventId,
                RangeConfidence = window.RangeConfidence.ToString(),
                RecoveryStatus = window.RecoveryStatus.ToString(),
                EventCount = window.EventCount, RecoveredTs = window.RecoveredTs
            }).ToList()
        };

        // 只读历史查询探针：验证查询链路可用并记录耗时，不写任何数据。
        var probeTag = tags.FirstOrDefault(tag => tag.Kind == TagKind.Physical);
        history.QueryTimeoutSeconds = settings.HistoryQueryTimeoutSeconds;
        if (probeTag is not null)
        {
            history.QueryProbeTagId = probeTag.Id;
            var probeWatch = Stopwatch.StartNew();
            try
            {
                var queryResult = await _historyQuery.QueryAsync([probeTag.Id], now - 24L * 3600 * 1000, now, ct);
                history.QueryProbePoints = queryResult.Series.Sum(series => series.Points.Count);
                history.QueryProbeOk = true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                history.QueryProbeOk = false;
                history.QueryProbeError = ex.Message;
            }
            finally
            {
                probeWatch.Stop();
                history.QueryProbeMs = Math.Max(probeWatch.ElapsedMilliseconds, 1);
                history.QueryProbePerformed = true;
            }
        }

        // ---- 数据备份 ----
        var backupFiles = _backups.List().OrderByDescending(file => file.CreatedAt).ToList();
        var latestBackup = backupFiles.FirstOrDefault();
        var runs = _backupScheduler.Runs().OrderByDescending(run => run.FinishedAt).ToList();
        var latestRun = runs.FirstOrDefault();
        var latestBackupRun = latestBackup is null
            ? null : runs.FirstOrDefault(run => string.Equals(run.FileName, latestBackup.FileName, StringComparison.Ordinal) && run.Drill is not null);
        var drill = latestBackupRun?.Drill;
        var backup = new ProjectAcceptanceBackupSnapshot
        {
            BackupCount = backupFiles.Count,
            LatestBackupFileName = latestBackup?.FileName,
            LatestBackupTs = latestBackup?.CreatedAt.ToUnixTimeMilliseconds(),
            LatestBackupBytes = latestBackup?.Bytes ?? 0,
            LatestBackupEncrypted = latestBackup?.Encrypted ?? false,
            HasLatestRun = latestRun is not null,
            LatestRunTs = latestRun?.FinishedAt.ToUnixTimeMilliseconds(),
            LatestRunOk = latestRun?.Ok ?? false,
            LatestRunFileName = latestRun?.FileName ?? "",
            LatestRunError = latestRun?.Error,
            LatestBackupDrillRecorded = drill is not null,
            LatestBackupDrillOk = drill?.Ok ?? false,
            LatestBackupDrillTs = drill?.Ts.ToUnixTimeMilliseconds(),
            LatestBackupDrillProblems = drill?.Problems.ToList() ?? [],
            FullBackupIntervalHours = settings.FullBackupIntervalHours,
            BackupDrillEnabled = settings.BackupDrillEnabled
        };

        // ---- 网关 ----
        var gatewayInfos = (await _gateways.ListAsync(ct)).OrderBy(gateway => gateway.Id).ToList();
        var gatewaySnapshot = new ProjectAcceptanceGatewaySnapshot
        {
            Gateways = gatewayInfos.Select(gateway => new AcceptanceGatewayInfo
            {
                Id = gateway.Id, Name = gateway.Name, Enabled = gateway.Enabled, Connected = gateway.Connected,
                LastSeenTs = gateway.LastSeenTs, LeaseUntilTs = gateway.LeaseUntilTs, AgentVersion = gateway.AgentVersion,
                AppliedRevision = gateway.AppliedRevision, CurrentRevision = gateway.CurrentRevision,
                ConfigurationConfirmed = gateway.ConfigurationConfirmed, DeviceCount = gateway.DeviceCount,
                EnabledDeviceCount = gateway.EnabledDeviceCount, PendingBatches = gateway.PendingBatches,
                PendingBytes = gateway.PendingBytes, OldestPendingTs = gateway.OldestPendingTs,
                DeadLetterBatches = gateway.DeadLetterBatches, DeadLetterBytes = gateway.DeadLetterBytes,
                InboxBatches = gateway.InboxBatches, InboxBytes = gateway.InboxBytes, Error = gateway.Error,
                ReportedError = gateway.ReportedError, InboxError = gateway.InboxError,
                StorageLevel = gateway.Storage?.Level, StorageQueueUsageRatio = gateway.Storage?.QueueUsageRatio,
                StorageOldestPendingAgeMs = gateway.Storage?.OldestPendingAgeMs,
                StorageDiskFreeBytes = gateway.Storage?.DiskFreeBytes,
                StorageDiskReserveBytes = gateway.Storage?.DiskReserveBytes,
                StorageMaxPendingBytes = gateway.Storage?.MaxPendingBytes,
                HasActivePause = gateway.Storage?.ActivePause is not null,
                StorageReasons = gateway.Storage?.Reasons.ToList() ?? [],
                HealthFacets = gateway.Health is null ? [] :
                [
                    Facet("进程存活", gateway.Health.ProcessAlive),
                    Facet("配置可用", gateway.Health.ConfigurationUsable),
                    Facet("采集有效", gateway.Health.AcquisitionValid),
                    Facet("上传畅通", gateway.Health.UploadSmooth),
                    Facet("允许下发", gateway.Health.CommandDispatchAllowed)
                ]
            }).ToList()
        };

        // ---- 系统资源 ----
        var configDbPath = Path.GetFullPath(settings.ConfigDbPath);
        var metrics = _systemProbe.Capture(configDbPath, historyRoot);
        var memoryUsed = metrics.MemoryTotalBytes > 0
            ? Math.Round(Math.Clamp((metrics.MemoryTotalBytes - metrics.MemoryAvailableBytes) / (double)metrics.MemoryTotalBytes * 100d, 0, 100), 1)
            : 0;
        var system = new ProjectAcceptanceSystemSnapshot
        {
            CpuPercent = metrics.CpuPercent, ProcessorCount = metrics.ProcessorCount,
            MemoryTotalBytes = metrics.MemoryTotalBytes, MemoryAvailableBytes = metrics.MemoryAvailableBytes,
            MemoryUsedPercent = memoryUsed,
            DataDiskRoot = Path.GetPathRoot(configDbPath) ?? "",
            DataDiskTotalBytes = metrics.DataDiskTotalBytes, DataDiskFreeBytes = metrics.DataDiskFreeBytes,
            HistoryDiskRoot = Path.GetPathRoot(historyRoot) ?? "",
            HistoryDiskTotalBytes = metrics.HistoryDiskTotalBytes, HistoryDiskFreeBytes = metrics.HistoryDiskFreeBytes,
            DiskFreeWarnGb = settings.DiskFreeWarnGb
        };

        // ---- 软件版本 ----
        var desktopOptions = settings.DesktopClient;
        var desktopSnapshot = _desktopClients.Snapshot(Environment.MachineName, "Server", desktopOptions);
        var versions = new ProjectAcceptanceVersionSnapshot
        {
            ServerVersion = ProductVersion.Current,
            ServerInformationalVersion = typeof(ProjectAcceptanceService).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "",
            ConfigDbPath = configDbPath, ConfigDbExists = File.Exists(configDbPath),
            RuntimeDbPath = Path.GetFullPath(settings.RuntimeDbPath),
            RuntimeDbExists = File.Exists(Path.GetFullPath(settings.RuntimeDbPath)),
            HistoryRootExists = history.ArchiveRootExists, HistoryDbFiles = history.HistoryDbFiles,
            ConfigPendingMigrations = await PendingMigrationsAsync(db, ct),
            RuntimePendingMigrations = await PendingMigrationsAsync(runtime, ct),
            DesktopClients = desktopSnapshot.Clients.Select(client => new AcceptanceDesktopClient
            {
                ClientId = client.ClientId, MachineName = client.MachineName, UserName = client.UserName,
                AppVersion = client.AppVersion ?? "", Online = client.Online,
                Outdated = DesktopClientPolicy.IsOutdated(client.AppVersion, desktopOptions),
                Blocked = client.BlockedReason is not null
            }).OrderBy(client => client.ClientId, StringComparer.Ordinal).ToList(),
            DesktopTotal = desktopSnapshot.Total, DesktopOnline = desktopSnapshot.Online,
            DesktopOutdated = desktopSnapshot.Outdated, DesktopBlocked = desktopSnapshot.Blocked,
            DesktopMinimumVersion = desktopOptions.MinimumVersion ?? "",
            DesktopLatestVersion = desktopOptions.LatestVersion ?? ""
        };

        // ---- 测点实时质量与有效期 ----
        var deviceById = devices.ToDictionary(device => device.Id);
        var realtimeSnapshot = new ProjectAcceptanceRealtimeSnapshot();
        foreach (var tag in tags.Where(tag => tag.Kind == TagKind.Physical).OrderBy(tag => tag.Id))
        {
            var value = _realtime.Get(tag.Id);
            var device = tag.DeviceId is int deviceId && deviceById.TryGetValue(deviceId, out var dev) ? dev : null;
            var staleAfter = TagFreshness.StaleAfterMs(tag, device);
            realtimeSnapshot.Tags.Add(value is null
                ? new AcceptanceTagSample { TagId = tag.Id, HasValue = false, StaleAfterMs = staleAfter }
                : new AcceptanceTagSample
                {
                    TagId = tag.Id, HasValue = true, Quality = value.Quality.ToString(), Value = value.Value,
                    Ts = value.Ts, Simulated = value.Simulated,
                    Stale = now - value.Ts > staleAfter, StaleAfterMs = staleAfter
                });
        }

        // ---- 报警运行记录（最近 200 条 + 汇总计数） ----
        var recentAlarmEvents = await runtime.AlarmEvents.AsNoTracking()
            .OrderByDescending(item => item.StartTs).ThenByDescending(item => item.Id).Take(200).ToListAsync(ct);
        var alarmSnapshot = new ProjectAcceptanceAlarmSnapshot
        {
            TotalRules = alarmRules.Count,
            EnabledRules = alarmRules.Count(rule => rule.Enabled && !rule.OutOfService),
            EventsTotal = await runtime.AlarmEvents.CountAsync(ct),
            EventsActive = await runtime.AlarmEvents.CountAsync(item => item.EndTs == null, ct),
            EventsUnacked = await runtime.AlarmEvents.CountAsync(item => item.AckTs == null, ct),
            EventsAcked = await runtime.AlarmEvents.CountAsync(item => item.AckTs != null, ct),
            EventsRecovered = await runtime.AlarmEvents.CountAsync(item => item.EndTs != null, ct),
            RecentEvents = recentAlarmEvents.Select(item => new AcceptanceAlarmEvent
            {
                Id = item.Id, RuleId = item.RuleId, TagId = item.TagId,
                TagName = item.TagId is int alarmTagId && tagNames.TryGetValue(alarmTagId, out var alarmTagName)
                    ? alarmTagName : null,
                Level = item.Level.ToString(), Message = item.Message, StartTs = item.StartTs,
                EndTs = item.EndTs, AckTs = item.AckTs, AckUser = item.AckUser,
                ResponseTimeSec = item.ResponseTimeSec, Simulated = item.Simulated,
                Shelved = item.Shelved, Suppressed = item.Suppressed
            }).ToList()
        };

        // ---- 主备状态 ----
        var haStatus = _ha.Status();
        var takeovers = haStatus.Takeovers ?? [];
        var latestTakeover = takeovers.OrderByDescending(item => item.Ts).FirstOrDefault();
        var haSnapshot = new ProjectAcceptanceHaSnapshot
        {
            Enabled = haStatus.Enabled,
            NodeId = haStatus.NodeId,
            Role = haStatus.Role,
            Term = haStatus.Term,
            Generation = haStatus.Generation,
            Witness = haStatus.Witness,
            WitnessError = haStatus.WitnessError,
            AutoFailover = haStatus.AutoFailover,
            ReplicationError = haStatus.ReplicationError ?? haStatus.Replication?.LastError,
            HistoryRowsBehind = haStatus.Replication?.HistoryRowsBehind ?? haStatus.HistoryRowsBehind,
            RuntimeRowsBehind = haStatus.Replication?.RuntimeRowsBehind ?? haStatus.RuntimeRowsBehind,
            ConfigAgeMs = haStatus.Replication?.ConfigAgeMs,
            HistoryAgeMs = haStatus.Replication?.HistoryAgeMs,
            RuntimeAgeMs = haStatus.Replication?.RuntimeAgeMs,
            Switchovers = haStatus.Switchovers,
            Qualified = haStatus.Qualification?.Qualified ?? !haStatus.Enabled,
            QualificationState = haStatus.Qualification?.State ?? "",
            QualificationReason = haStatus.Qualification?.Reason ?? "",
            ControlAllowed = haStatus.Control?.Allowed ?? true,
            Primary = haStatus.Control?.Primary ?? (haStatus.Role == "Primary" || !haStatus.Enabled),
            RuntimeSessionsTrusted = haStatus.Control?.RuntimeSessionsTrusted ?? haStatus.RuntimeSessionsTrusted,
            ControlReason = haStatus.Control?.Reason ?? "",
            TakeoverCount = takeovers.Count,
            LastTakeoverTs = latestTakeover?.Ts,
            LastTakeoverReason = latestTakeover?.Reason
        };

        // ---- 数据库容量 ----
        static long FileBytes(string path) => File.Exists(path) ? new FileInfo(path).Length : 0;
        var databaseSnapshot = new ProjectAcceptanceDatabaseSnapshot
        {
            ConfigDbBytes = FileBytes(configDbPath),
            RuntimeDbBytes = FileBytes(Path.GetFullPath(settings.RuntimeDbPath)),
            HistoryDbBytes = history.HistoryDbBytes,
            TotalBytes = FileBytes(configDbPath) + FileBytes(Path.GetFullPath(settings.RuntimeDbPath)) + history.HistoryDbBytes,
            DataDiskRoot = system.DataDiskRoot,
            DataDiskTotalBytes = system.DataDiskTotalBytes,
            DataDiskFreeBytes = system.DataDiskFreeBytes,
            HistoryDiskRoot = system.HistoryDiskRoot,
            HistoryDiskTotalBytes = system.HistoryDiskTotalBytes,
            HistoryDiskFreeBytes = system.HistoryDiskFreeBytes,
            DiskFreeWarnGb = settings.DiskFreeWarnGb,
            HistorySizeWarnGb = settings.HistorySizeWarnGb
        };

        // ---- 审计发件箱 ----
        var auditState = _auditOutbox.Snapshot();
        var auditCutoff = now - 30L * 24 * 3600 * 1000;
        var recentControlLogs = await runtime.OperationLogs.AsNoTracking()
            .CountAsync(item => item.Ts >= auditCutoff && (item.TargetType == "control" || item.EventPhase != null), ct);
        var auditSnapshot = new ProjectAcceptanceAuditSnapshot
        {
            Available = true,
            ConsecutiveFailures = auditState.ConsecutiveFailures,
            LastError = auditState.LastError,
            LastSuccessTs = auditState.LastSuccessTs,
            LastFailureTs = auditState.LastFailureTs,
            PendingCount = auditState.PendingCount,
            OldestPendingTs = auditState.OldestPendingTs,
            DeadLetterCount = auditState.DeadLetterCount,
            RecentControlLogs = recentControlLogs
        };

        // 业务场景回归：在隔离仿真中执行全部启用场景；只影响快照里的场景摘要，不写现场设备。
        var scenarioSummary = _scenarios is null
            ? new BusinessScenarioAcceptanceSummary()
            : await _scenarios.EvaluateForAcceptanceAsync(ct);

        return new ProjectAcceptanceSnapshot
        {
            CapturedTs = now,
            ProjectName = string.IsNullOrWhiteSpace(settings.SiteName) ? "SCADA" : settings.SiteName,
            ServerVersion = ProductVersion.Current,
            ConfigVersion = configVersion,
            ConfigContentHash = configContentHash,
            Config = config,
            Runtime = runtimeSnapshot,
            Realtime = realtimeSnapshot,
            Alarms = alarmSnapshot,
            History = history,
            Backup = backup,
            Gateways = gatewaySnapshot,
            Ha = haSnapshot,
            Database = databaseSnapshot,
            Audit = auditSnapshot,
            System = system,
            Versions = versions,
            Scenarios = scenarioSummary
        };
    }

    private static AcceptanceGatewayFacet Facet(string name, GatewayFacet facet) =>
        new() { Name = name, Ok = facet.Ok, Detail = facet.Detail };

    private static async Task<List<string>> PendingMigrationsAsync(DbContext db, CancellationToken ct)
    {
        try { return (await db.Database.GetPendingMigrationsAsync(ct)).OrderBy(name => name, StringComparer.Ordinal).ToList(); }
        catch (Exception) { return []; }
    }

    private static List<int> ExtractTagIds(string? expression)
    {
        if (string.IsNullOrWhiteSpace(expression)) return [];
        return TagReference().Matches(expression).Select(match => int.TryParse(match.Groups[1].Value, out var id) ? id : 0)
            .Where(id => id > 0).Distinct().Order().ToList();
    }

    private static AcceptanceControlSequence BuildSequenceSnapshot(ControlSequence sequence)
    {
        var snapshot = new AcceptanceControlSequence { Id = sequence.Id, Name = sequence.Name, AreaId = sequence.AreaId };
        try
        {
            var steps = JsonSerializer.Deserialize<List<ControlSequenceStep>>(sequence.StepsJson ?? "[]",
                new JsonSerializerOptions(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true }) ?? [];
            snapshot.TagIds = steps.Select(step => step.TagId ?? 0).Where(id => id > 0).Distinct().Order().ToList();
        }
        catch (JsonException)
        {
            snapshot.StepsJsonValid = false;
        }
        return snapshot;
    }

    private static async Task<List<AcceptanceScreen>> BuildScreenSnapshotsAsync(ConfigDbContext db,
        IReadOnlyList<ProcessScreen> screens, IReadOnlyDictionary<int, Tag> tagMap, IReadOnlySet<int> publishedIds,
        CancellationToken ct)
    {
        var result = new List<AcceptanceScreen>();
        foreach (var screen in screens)
        {
            var item = new AcceptanceScreen
            {
                Id = screen.Id, Name = screen.Name, AreaId = screen.AreaId,
                Published = !string.IsNullOrWhiteSpace(screen.PublishedJson),
                Revision = screen.Revision, PublishedRevision = screen.PublishedRevision,
                DraftDirty = screen.DraftDirty
            };
            var json = item.Published ? screen.PublishedJson! : screen.DraftJson;
            ScreenDocument? document = null;
            if (ScreenDocumentCodec.TryParse(json ?? "{}", false, out var parsedDocument, out _, out var parseError))
            {
                document = parsedDocument;
            }
            else
            {
                item.Issues.Add(new AcceptanceScreenIssue
                {
                    Message = item.Published ? $"已发布画面内容无法解析：{parseError}" : $"草稿画面内容无法解析：{parseError}",
                    Severity = ProjectAcceptanceSeverity.Error
                });
            }

            if (document is not null)
            {
                item.NodeCount = document.Nodes?.Count ?? 0;
                IReadOnlyList<ScreenIssue> issues;
                if (item.Published)
                {
                    issues = await ScreenPublication.ValidatePublishedAsync(db, document, screen.Id, ct);
                }
                else
                {
                    issues = ScreenValidator.Validate(document, tagMap, publishedIds);
                    item.Issues.Add(new AcceptanceScreenIssue
                    {
                        Message = "画面尚未发布，运行端无法打开", Severity = ProjectAcceptanceSeverity.Warning
                    });
                }
                foreach (var issue in issues.OrderBy(issue => issue.NodeId ?? "", StringComparer.Ordinal)
                             .ThenBy(issue => issue.Message, StringComparer.Ordinal))
                {
                    item.Issues.Add(new AcceptanceScreenIssue
                    {
                        NodeId = issue.NodeId ?? "", Message = issue.Message, Category = issue.Category,
                        Severity = ProjectAcceptanceSeverity.Error
                    });
                }
            }
            result.Add(item);
        }
        return result;
    }

    private long NowMs() => _clock.GetUtcNow().ToUnixTimeMilliseconds();

    private static string Sha256Hex(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    [GeneratedRegex(@"#(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex TagReference();
}
