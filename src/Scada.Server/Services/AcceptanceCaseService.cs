using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Options;
using Scada.Core.Versioning;
using Scada.Data;

namespace Scada.Server.Services;

/// <summary>
/// B4-10 FAT/SAT 分层验收：用例执行、证据与摘要、问题闭环复验、双签认与扫描件、签收锁定，
/// 以及七类交付材料 ZIP 与逐文件摘要校验。真实动作必须引用已有写入测试记录（控制会话 + 一次性授权 + 现场确认）。
/// </summary>
public sealed class AcceptanceCaseService
{
    public const string StatusActive = "active";
    public const string StatusSigned = "signed";
    public const string CaseNotExecuted = "not-executed";
    public const string CasePass = "pass";
    public const string CaseFail = "fail";
    public const string CasePending = "pending-verification";
    public const string CaseNotApplicable = "not-applicable";
    public const int MaxEvidenceBytes = 5 * 1024 * 1024;
    public const int MaxScanBytes = 10 * 1024 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false
    };

    private static readonly string[] EvidenceKinds =
        ["note", "screenshot", "log", "measurement", "attachment", "acceptance-report", "write-test"];

    private static readonly string[] AllowedScanTypes =
        ["application/pdf", "image/png", "image/jpeg", "image/jpg"];

    private readonly IDbContextFactory<ConfigDbContext> _factory;
    private readonly ProjectAcceptanceService _acceptance;
    private readonly IOptions<ScadaSettings> _options;
    private readonly ILogger<AcceptanceCaseService>? _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public AcceptanceCaseService(IDbContextFactory<ConfigDbContext> factory, ProjectAcceptanceService acceptance,
        IOptions<ScadaSettings> options, ILogger<AcceptanceCaseService>? logger = null)
    {
        _factory = factory;
        _acceptance = acceptance;
        _options = options;
        _logger = logger;
    }

    public IReadOnlyList<AcceptanceCaseDefinitionView> Catalog(string? phase)
    {
        var normalized = string.IsNullOrWhiteSpace(phase) ? null : AcceptanceCaseCatalog.NormalizePhase(phase);
        return AcceptanceCaseCatalog.Cases
            .Where(item => normalized is null || item.Phase == normalized)
            .Select(item => new AcceptanceCaseDefinitionView(item.Key, item.Phase, item.Category, item.Title,
                item.Description, item.Kind, item.Expected))
            .ToList();
    }

    public async Task<IReadOnlyList<AcceptanceCaseRunSummary>> ListRunsAsync(string? phase, CancellationToken ct = default)
    {
        var normalized = string.IsNullOrWhiteSpace(phase) ? null : AcceptanceCaseCatalog.NormalizePhase(phase);
        await using var db = await _factory.CreateDbContextAsync(ct);
        // CHK- 为标准交付检查单（DeliveryChecklistService）的独立编号空间，不混入 8+8 分层 FAT/SAT 用例列表。
        var query = db.AcceptanceCaseRuns.AsNoTracking().Where(item => !item.Id.StartsWith(DeliveryChecklistService.IdPrefix)).AsQueryable();
        if (normalized is not null) query = query.Where(item => item.Phase == normalized);
        var runs = await query.OrderByDescending(item => item.CreatedTs).ThenByDescending(item => item.Id).Take(100).ToListAsync(ct);
        var result = new List<AcceptanceCaseRunSummary>();
        foreach (var run in runs)
        {
            var cases = await db.AcceptanceCaseRecords.AsNoTracking().Where(item => item.RunId == run.Id).ToListAsync(ct);
            var openFindings = await db.AcceptanceFindings.AsNoTracking().CountAsync(item => item.RunId == run.Id && item.Status != "verified", ct);
            result.Add(new AcceptanceCaseRunSummary(run.Id, run.Phase, run.Environment, run.Status, run.Locked, run.Title,
                run.ProductVersion, run.ConfigVersion, run.CreatedBy, run.CreatedTs, run.SignedTs,
                cases.Count, cases.Count(item => item.Status == CasePass), cases.Count(item => item.Status == CaseFail),
                cases.Count(item => item.Status == CaseNotExecuted), openFindings));
        }
        return result;
    }

    public async Task<AcceptanceCaseRunView> GetRunAsync(string id, CancellationToken ct = default)
    {
        if (id.StartsWith(DeliveryChecklistService.IdPrefix, StringComparison.OrdinalIgnoreCase))
            throw new KeyNotFoundException($"{id} 是标准交付检查单，请使用 /api/delivery-checklist");
        await using var db = await _factory.CreateDbContextAsync(ct);
        var run = await db.AcceptanceCaseRuns.AsNoTracking().FirstOrDefaultAsync(item => item.Id == id, ct)
            ?? throw new KeyNotFoundException($"未找到验收运行 {id}");
        return await ViewAsync(db, run, ct);
    }

    public async Task<AcceptanceCaseRunView> CreateRunAsync(AcceptanceRunCreateRequest request, string user,
        CancellationToken ct = default)
    {
        var phase = AcceptanceCaseCatalog.NormalizePhase(request.Phase);
        var expectedEnvironment = AcceptanceCaseCatalog.EnvironmentForPhase(phase);
        var environment = string.IsNullOrWhiteSpace(request.Environment)
            ? expectedEnvironment
            : request.Environment.Trim().ToLowerInvariant();
        if (!string.Equals(environment, expectedEnvironment, StringComparison.Ordinal))
            throw new ArgumentException($"验收环境与阶段不匹配：{AcceptanceCaseCatalog.PhaseLabel(phase)} 仅允许 {expectedEnvironment} 环境（收到 {environment}）");

        await using var db = await _factory.CreateDbContextAsync(ct);
        var latest = await db.ConfigVersions.AsNoTracking().OrderByDescending(item => item.Id)
            .Select(item => new { item.Id, item.ContentSha256 }).FirstOrDefaultAsync(ct);
        var configVersion = latest is null ? "未建立" : $"v{latest.Id}";
        var configHash = latest?.ContentSha256 ?? "";

        var reportId = string.IsNullOrWhiteSpace(request.AcceptanceReportId) ? null : request.AcceptanceReportId.Trim();
        if (reportId is not null)
        {
            var stored = await _acceptance.GetStoredAsync(reportId, ct)
                ?? throw new ArgumentException($"未找到验收报告 {reportId}");
            var reportPhase = string.Equals(stored.Report.Phase, "sat", StringComparison.OrdinalIgnoreCase) ? "sat" : "fat";
            if (!string.Equals(reportPhase, phase, StringComparison.Ordinal))
                throw new ArgumentException("验收报告阶段与运行阶段不一致：FAT 与 SAT 报告不可互相填用");
            if (!string.Equals(stored.Report.ProductVersion, ProductVersion.Current, StringComparison.Ordinal)
                || !string.Equals(stored.Report.ConfigVersion, configVersion, StringComparison.Ordinal)
                || !string.Equals(stored.Report.ConfigContentHash, configHash, StringComparison.Ordinal))
                throw new ArgumentException("验收报告绑定的软件或配置版本与当前版本不一致，请基于当前版本重新执行自动验收");
        }

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var prefix = phase == AcceptanceCaseCatalog.PhaseFat ? "FAT" : "SAT";
        var runId = $"{prefix}-{DateTimeOffset.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
        var definitions = AcceptanceCaseCatalog.ForPhase(phase);
        var planSha = Sha256(JsonSerializer.Serialize(new
        {
            runId = prefix, phase, environment, ProductVersion.Current, configVersion, configHash,
            cases = definitions.Select(item => new { item.Key, item.Kind, item.Expected })
        }, Json));
        var run = new AcceptanceCaseRun
        {
            Id = runId, Phase = phase, Environment = environment, Status = StatusActive, Locked = false,
            Title = string.IsNullOrWhiteSpace(request.Title) ? $"{AcceptanceCaseCatalog.PhaseLabel(phase)}交付验收运行" : Clip(request.Title, 200),
            Note = Clip(request.Note ?? "", 1000),
            ProductVersion = ProductVersion.Current, ConfigVersion = configVersion, ConfigContentHash = configHash,
            PlanSha256 = planSha, AcceptanceReportId = reportId,
            CreatedBy = user, CreatedTs = now, UpdatedBy = user, UpdatedTs = now
        };
        db.AcceptanceCaseRuns.Add(run);
        foreach (var definition in definitions)
        {
            db.AcceptanceCaseRecords.Add(new AcceptanceCaseRecord
            {
                RunId = runId, CaseKey = definition.Key, Category = definition.Category, Title = definition.Title,
                Description = definition.Description, Kind = definition.Kind, Expected = definition.Expected,
                Status = CaseNotExecuted, Actual = "", Note = ""
            });
        }
        await db.SaveChangesAsync(ct);
        _logger?.LogInformation("验收运行 {RunId}（{Phase}/{Environment}）已创建：{Cases} 条用例", runId, phase, environment, definitions.Count);
        return await ViewAsync(db, run, ct);
    }

    public async Task<AcceptanceCaseRunView> RecordCaseAsync(string runId, string caseKey,
        AcceptanceCaseRecordRequest request, string user, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await using var db = await _factory.CreateDbContextAsync(ct);
            var run = await LoadUnlockedAsync(db, runId, ct);
            var record = await db.AcceptanceCaseRecords.FirstOrDefaultAsync(item => item.RunId == runId && item.CaseKey == caseKey, ct)
                ?? throw new KeyNotFoundException($"未找到用例 {caseKey}");
            var definition = AcceptanceCaseCatalog.Find(run.Phase, record.CaseKey)
                ?? throw new ArgumentException($"用例 {caseKey} 不属于 {run.Phase} 验收目录");
            var requested = (request.Status ?? "").Trim().ToLowerInvariant();
            if (requested.Length == 0)
                throw new ArgumentException("必须填写用例执行结果");
            if (requested is not (CasePass or CaseFail or CaseNotApplicable))
                throw new ArgumentException("用例结果只能是 pass、fail 或 not-applicable；未执行、未知或待核实状态不能直接记为通过");
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            record.Actual = Clip(request.Actual ?? "", 1000);
            record.Note = Clip(request.Note ?? "", 1000);
            record.Executor = user;
            record.ExecutedTs = now;

            if (definition.Kind == AcceptanceCaseCatalog.KindRealAction && requested == CaseNotApplicable)
            {
                // 真实动作在特定现场条件下可能不适用（例如演练站无 PLC 或该动作不存在），
                // 不适用只需记录原因，不要求提供写入测试记录；需要记通过时仍必须关联真实 write-test。
                record.Status = CaseNotApplicable;
                record.WriteTestId = null;
            }
            else if (definition.Kind == AcceptanceCaseCatalog.KindRealAction)
            {
                var writeTestId = (request.WriteTestId ?? "").Trim();
                if (writeTestId.Length == 0)
                    throw new ArgumentException("真实动作用例必须关联既有写入测试记录（writeTestId）");
                var write = await _acceptance.GetWriteTestAsync(writeTestId, ct)
                    ?? throw new ArgumentException($"未找到写入测试记录 {writeTestId}");
                if (!string.Equals(write.ProductVersion, run.ProductVersion, StringComparison.Ordinal)
                    || !string.Equals(write.ConfigVersion, run.ConfigVersion, StringComparison.Ordinal)
                    || !string.Equals(write.ConfigContentHash, run.ConfigContentHash, StringComparison.Ordinal))
                    throw new ArgumentException("写入测试记录的版本或配置绑定与当前验收运行不一致");
                if (string.IsNullOrWhiteSpace(write.AuthorizationId) || string.IsNullOrWhiteSpace(write.AuthorizedBy)
                    || !write.SiteConditionsConfirmed || string.IsNullOrWhiteSpace(write.SiteConfirmedBy))
                    throw new ArgumentException("写入测试记录缺少一次性授权或现场条件确认，不能作为真实动作证据");
                if (string.Equals(write.CheckedBy, write.AuthorizedBy, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(write.CheckedBy, write.SiteConfirmedBy, StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("真实动作执行人与授权人或现场确认人必须为不同人员");
                var derived = write.Success ? CasePass : LooksPending(write.Message) ? CasePending : CaseFail;
                if (requested == CasePass && derived != CasePass)
                    throw new ArgumentException("写入测试未通过或超时待核实，不能记为通过");
                record.Status = derived;
                record.WriteTestId = write.Id;
                var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(write, Json));
                var sha = Sha256(bytes);
                var evidence = await db.AcceptanceCaseEvidence.FirstOrDefaultAsync(item =>
                    item.RunId == runId && item.CaseId == record.Id && item.Kind == "write-test" && item.SourceRecordId == write.Id, ct);
                if (evidence is null)
                {
                    db.AcceptanceCaseEvidence.Add(new AcceptanceCaseEvidence
                    {
                        RunId = runId, CaseId = record.Id, Kind = "write-test", FileName = write.Id + ".json",
                        ContentType = "application/json", Sha256 = sha, SizeBytes = bytes.Length, Content = bytes,
                        Simulated = run.Environment == AcceptanceCaseCatalog.EnvironmentSimulation,
                        Summary = write.Message, SourceRecordId = write.Id, RecordedBy = user, RecordedTs = now
                    });
                }
                else
                {
                    evidence.Content = bytes;
                    evidence.Sha256 = sha;
                    evidence.SizeBytes = bytes.Length;
                    evidence.Summary = write.Message;
                    evidence.RecordedBy = user;
                    evidence.RecordedTs = now;
                }
            }
            else
            {
                record.Status = requested;
            }
            run.UpdatedBy = user;
            run.UpdatedTs = now;
            await db.SaveChangesAsync(ct);
            return await ViewAsync(db, run, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AcceptanceCaseRunView> AddEvidenceAsync(string runId, string caseKey,
        AcceptanceEvidenceRequest request, string user, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await using var db = await _factory.CreateDbContextAsync(ct);
            var run = await LoadUnlockedAsync(db, runId, ct);
            var record = await db.AcceptanceCaseRecords.FirstOrDefaultAsync(item => item.RunId == runId && item.CaseKey == caseKey, ct)
                ?? throw new KeyNotFoundException($"未找到用例 {caseKey}");
            var kind = string.IsNullOrWhiteSpace(request.Kind) ? "note" : request.Kind.Trim().ToLowerInvariant();
            if (!EvidenceKinds.Contains(kind))
                throw new ArgumentException($"未知的证据类型：{request.Kind}（支持 note、screenshot、log、measurement、attachment、acceptance-report、write-test）");
            if (run.Phase == AcceptanceCaseCatalog.PhaseSat && request.Simulated)
                throw new ArgumentException("现场验收（SAT）不接受模拟值证据，请提交现场实测证据");
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            string fileName;
            string contentType;
            byte[] bytes;
            string summary;
            string? sourceId = string.IsNullOrWhiteSpace(request.SourceRecordId) ? null : request.SourceRecordId.Trim();
            var simulated = run.Environment == AcceptanceCaseCatalog.EnvironmentSimulation || request.Simulated;

            if (kind is "acceptance-report" or "write-test")
            {
                if (sourceId is null) throw new ArgumentException("引用验收报告或写入测试证据必须提供来源编号（sourceRecordId）");
                if (kind == "acceptance-report")
                {
                    var stored = await _acceptance.GetStoredAsync(sourceId, ct)
                        ?? throw new ArgumentException($"未找到验收报告 {sourceId}");
                    var reportPhase = string.Equals(stored.Report.Phase, "sat", StringComparison.OrdinalIgnoreCase) ? "sat" : "fat";
                    if (!string.Equals(reportPhase, run.Phase, StringComparison.Ordinal))
                        throw new ArgumentException("不能引用另一阶段（FAT/SAT）的验收报告作为证据");
                    if (!string.Equals(stored.Report.ConfigVersion, run.ConfigVersion, StringComparison.Ordinal)
                        || !string.Equals(stored.Report.ConfigContentHash, run.ConfigContentHash, StringComparison.Ordinal)
                        || !string.Equals(stored.Report.ProductVersion, run.ProductVersion, StringComparison.Ordinal))
                        throw new ArgumentException("引用的验收报告版本绑定与当前验收运行不一致");
                    bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(stored.Report, Json));
                    fileName = $"acceptance-report-{SafeFile(sourceId, "json")}";
                    contentType = "application/json";
                    summary = string.IsNullOrWhiteSpace(request.Summary) ? $"自动验收报告 {sourceId}" : Clip(request.Summary, 1000);
                }
                else
                {
                    var write = await _acceptance.GetWriteTestAsync(sourceId, ct)
                        ?? throw new ArgumentException($"未找到写入测试记录 {sourceId}");
                    if (!string.Equals(write.ConfigVersion, run.ConfigVersion, StringComparison.Ordinal)
                        || !string.Equals(write.ConfigContentHash, run.ConfigContentHash, StringComparison.Ordinal)
                        || !string.Equals(write.ProductVersion, run.ProductVersion, StringComparison.Ordinal))
                        throw new ArgumentException("引用的写入测试记录版本绑定与当前验收运行不一致");
                    if (string.IsNullOrWhiteSpace(write.AuthorizationId) || string.IsNullOrWhiteSpace(write.AuthorizedBy)
                        || !write.SiteConditionsConfirmed || string.IsNullOrWhiteSpace(write.SiteConfirmedBy))
                        throw new ArgumentException("写入测试记录缺少一次性授权或现场条件确认，不能作为证据");
                    bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(write, Json));
                    fileName = SafeFile(write.Id + ".json", "json");
                    contentType = "application/json";
                    summary = string.IsNullOrWhiteSpace(request.Summary) ? write.Message : Clip(request.Summary, 1000);
                }
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(request.ContentBase64))
                {
                    try { bytes = Convert.FromBase64String(request.ContentBase64.Trim()); }
                    catch (FormatException) { throw new ArgumentException("证据内容不是有效的 base64 编码"); }
                }
                else if (!string.IsNullOrWhiteSpace(request.Summary))
                {
                    bytes = Encoding.UTF8.GetBytes(request.Summary.Trim());
                }
                else
                {
                    throw new ArgumentException("证据内容不能为空：请提供文件内容或文字说明");
                }
                if (bytes.Length == 0) throw new ArgumentException("证据内容不能为空");
                fileName = SafeFile(string.IsNullOrWhiteSpace(request.FileName) ? $"{kind}-{caseKey}-{now}.txt" : request.FileName, "bin");
                contentType = string.IsNullOrWhiteSpace(request.ContentType)
                    ? (kind is "note" or "log" or "measurement" ? "text/plain; charset=utf-8" : "application/octet-stream")
                    : Clip(request.ContentType, 100);
                summary = Clip(request.Summary ?? "", 1000);
            }
            if (bytes.Length > MaxEvidenceBytes)
                throw new ArgumentException($"单条证据不能超过 {MaxEvidenceBytes / 1024 / 1024}MB");
            var sha = Sha256(bytes);
            db.AcceptanceCaseEvidence.Add(new AcceptanceCaseEvidence
            {
                RunId = runId, CaseId = record.Id, Kind = kind, FileName = fileName, ContentType = contentType,
                Sha256 = sha, SizeBytes = bytes.Length, Content = bytes, Simulated = simulated, Summary = summary,
                SourceRecordId = sourceId, RecordedBy = user, RecordedTs = now
            });
            run.UpdatedBy = user;
            run.UpdatedTs = now;
            await db.SaveChangesAsync(ct);
            return await ViewAsync(db, run, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AcceptanceCaseRunView> CreateFindingAsync(string runId, AcceptanceFindingCreateRequest request,
        string user, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await using var db = await _factory.CreateDbContextAsync(ct);
            var run = await LoadUnlockedAsync(db, runId, ct);
            var severity = (request.Severity ?? "P1").Trim().ToUpperInvariant();
            if (severity is not ("P0" or "P1" or "P2"))
                throw new ArgumentException("问题级别只能是 P0、P1 或 P2");
            if (string.IsNullOrWhiteSpace(request.Title))
                throw new ArgumentException("必须填写问题标题");
            if (request.CaseId is int caseId)
            {
                var exists = await db.AcceptanceCaseRecords.AnyAsync(item => item.Id == caseId && item.RunId == runId, ct);
                if (!exists) throw new ArgumentException("所属用例不属于该验收运行");
            }
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            db.AcceptanceFindings.Add(new AcceptanceFinding
            {
                RunId = runId, CaseId = request.CaseId, Severity = severity,
                Title = Clip(request.Title, 200), Description = Clip(request.Description ?? "", 2000),
                Status = "open", Owner = Clip(request.Owner ?? "", 100), CreatedBy = user, CreatedTs = now
            });
            run.UpdatedBy = user;
            run.UpdatedTs = now;
            await db.SaveChangesAsync(ct);
            return await ViewAsync(db, run, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AcceptanceCaseRunView> RetestFindingAsync(string runId, int findingId,
        AcceptanceRetestCreateRequest request, string user, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await using var db = await _factory.CreateDbContextAsync(ct);
            var run = await LoadUnlockedAsync(db, runId, ct);
            var finding = await db.AcceptanceFindings.FirstOrDefaultAsync(item => item.Id == findingId && item.RunId == runId, ct)
                ?? throw new KeyNotFoundException($"未找到验收问题 #{findingId}");
            if (finding.Status == "verified")
                throw new InvalidOperationException("该问题已复验闭环，不能重复复验");
            var result = (request.Result ?? "").Trim().ToLowerInvariant();
            if (result is not (CasePass or CaseFail))
                throw new ArgumentException("复验结果只能是 pass 或 fail");
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var attempt = await db.AcceptanceRetests.CountAsync(item => item.FindingId == findingId, ct) + 1;
            db.AcceptanceRetests.Add(new AcceptanceRetest
            {
                RunId = runId, FindingId = findingId, AttemptNo = attempt, Result = result,
                Note = Clip(request.Note ?? "", 1000), RetestedBy = user, RetestedTs = now
            });
            if (result == CasePass)
            {
                finding.Status = "verified";
                finding.ClosedBy = user;
                finding.ClosedTs = now;
                finding.ResolutionNote = Clip(request.Note ?? "", 1000);
            }
            else
            {
                finding.Status = "open";
                finding.ClosedBy = null;
                finding.ClosedTs = null;
                finding.ResolutionNote = null;
            }
            run.UpdatedBy = user;
            run.UpdatedTs = now;
            await db.SaveChangesAsync(ct);
            return await ViewAsync(db, run, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AcceptanceCaseRunView> AddSignoffAsync(string runId, AcceptanceSignoffCreateRequest request,
        string user, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await using var db = await _factory.CreateDbContextAsync(ct);
            var run = await LoadUnlockedAsync(db, runId, ct);
            var role = (request.SignerRole ?? "").Trim().ToLowerInvariant();
            if (role is not ("delivery" or "customer"))
                throw new ArgumentException("签认角色只能是 delivery（交付方）或 customer（客户方）");
            if (string.IsNullOrWhiteSpace(request.SignerName))
                throw new ArgumentException("必须填写签认人姓名");
            if (string.IsNullOrWhiteSpace(request.SignerIdentity))
                throw new ArgumentException("必须填写签认人独立身份（如工号、职务或证件号后四位）");
            if (string.IsNullOrWhiteSpace(request.SignatureNote))
                throw new ArgumentException("必须填写签认意见");
            if (await db.AcceptanceSignoffs.AnyAsync(item => item.RunId == runId && item.SignerRole == role, ct))
                throw new InvalidOperationException($"该签认角色已签认，不能重复签认");
            var identity = Clip(request.SignerIdentity, 200);
            var other = await db.AcceptanceSignoffs.AsNoTracking().FirstOrDefaultAsync(item => item.RunId == runId, ct);
            if (other is not null && string.Equals(other.SignerIdentity, identity, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("双签认必须由两名独立不同身份的人员签署");
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var signerName = Clip(request.SignerName, 100);
            var note = Clip(request.SignatureNote, 1000);
            var sha = Sha256($"{runId}|{role}|{signerName}|{identity}|{note}|{now}");
            db.AcceptanceSignoffs.Add(new AcceptanceSignoff
            {
                RunId = runId, SignerRole = role, SignerName = signerName, SignerIdentity = identity,
                SignatureNote = note, SignatureSha256 = sha, RecordedBy = user, SignedTs = now
            });
            run.UpdatedBy = user;
            run.UpdatedTs = now;
            await db.SaveChangesAsync(ct);
            return await ViewAsync(db, run, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AcceptanceCaseRunView> UploadScanAsync(string runId, AcceptanceScanUploadRequest request,
        string user, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await using var db = await _factory.CreateDbContextAsync(ct);
            var run = await LoadUnlockedAsync(db, runId, ct);
            if (string.IsNullOrWhiteSpace(request.FileName))
                throw new ArgumentException("必须填写扫描件文件名");
            var fileName = SafeFile(request.FileName, "bin");
            var contentType = (request.ContentType ?? "").Trim().ToLowerInvariant();
            if (contentType.Length == 0)
            {
                contentType = Path.GetExtension(fileName).ToLowerInvariant() switch
                {
                    ".pdf" => "application/pdf",
                    ".png" => "image/png",
                    ".jpg" or ".jpeg" => "image/jpeg",
                    _ => ""
                };
            }
            if (contentType == "image/jpg") contentType = "image/jpeg";
            if (!AllowedScanTypes.Contains(contentType))
                throw new ArgumentException("纸质签认扫描件仅支持 PDF、PNG 或 JPEG");
            if (string.IsNullOrWhiteSpace(request.ContentBase64))
                throw new ArgumentException("扫描件内容不能为空");
            byte[] bytes;
            try { bytes = Convert.FromBase64String(request.ContentBase64.Trim()); }
            catch (FormatException) { throw new ArgumentException("扫描件内容不是有效的 base64 编码"); }
            if (bytes.Length == 0) throw new ArgumentException("扫描件内容不能为空");
            if (bytes.Length > MaxScanBytes)
                throw new ArgumentException($"扫描件不能超过 {MaxScanBytes / 1024 / 1024}MB");
            run.ScanFileName = fileName;
            run.ScanContentType = contentType;
            run.ScanSha256 = Sha256(bytes);
            run.ScanContent = bytes;
            run.ScanUploadedTs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            run.ScanUploadedBy = user;
            run.UpdatedBy = user;
            run.UpdatedTs = run.ScanUploadedTs.Value;
            await db.SaveChangesAsync(ct);
            return await ViewAsync(db, run, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AcceptanceCaseRunView> LockAsync(string runId, string user, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await using var db = await _factory.CreateDbContextAsync(ct);
            var run = await LoadUnlockedAsync(db, runId, ct);
            var view = await ViewAsync(db, run, ct);
            if (!view.Readiness.Ready)
                throw new InvalidOperationException("签收被阻止：" + string.Join("；", view.Readiness.Blockers));
            var (cases, evidence, findings, retests, signoffs) = await LoadRelatedAsync(db, runId, ct);
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            run.Status = StatusSigned;
            run.Locked = true;
            run.LockedTs = now;
            run.SignedTs = now;
            run.SignatureHash = SignatureHash(run, cases, evidence, findings, retests, signoffs);
            run.UpdatedBy = user;
            run.UpdatedTs = now;
            await db.SaveChangesAsync(ct);
            _logger?.LogInformation("验收运行 {RunId} 已双签认锁定，签名摘要 {Hash}", runId, run.SignatureHash);
            return await ViewAsync(db, run, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AcceptanceArchiveResult> BuildArchiveAsync(string runId, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var run = await db.AcceptanceCaseRuns.AsNoTracking().FirstOrDefaultAsync(item => item.Id == runId, ct)
            ?? throw new KeyNotFoundException($"未找到验收运行 {runId}");
        if (run.Id.StartsWith(DeliveryChecklistService.IdPrefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("标准交付检查单必须使用交付检查单归档接口");
        var view = await ViewAsync(db, run, ct);
        if (!run.Locked || view.Status != StatusSigned)
            throw new InvalidOperationException("验收运行完成双签认并锁定后才能导出交付归档");
        var (cases, evidence, findings, retests, signoffs) = await LoadRelatedAsync(db, runId, ct);
        ProjectAcceptanceDeliveryPackage? package = null;
        if (!string.IsNullOrWhiteSpace(run.AcceptanceReportId))
        {
            var stored = await _acceptance.GetStoredAsync(run.AcceptanceReportId, ct);
            if (stored?.Snapshot is not null)
                package = ProjectAcceptanceDelivery.Build(stored.Report, stored.Snapshot);
        }

        var entries = new List<(string Path, byte[] Bytes)>();
        void AddText(string path, string text) => entries.Add((path, Encoding.UTF8.GetBytes(text)));

        AddText("01-FAT报告.html", ReportHtml(run, view, cases, evidence, findings, retests, signoffs, AcceptanceCaseCatalog.PhaseFat));
        AddText("02-SAT报告.html", ReportHtml(run, view, cases, evidence, findings, retests, signoffs, AcceptanceCaseCatalog.PhaseSat));

        if (package is not null)
        {
            AddText("03-测点检查清单.csv", Csv(["测点编号", "测点名称", "类型", "设备", "区域", "地址", "数据类型", "可写", "归档", "质量", "采样时间", "有效性", "结论", "备注"],
                package.Points.Select(row => new[] { row.TagId.ToString(CultureInfo.InvariantCulture), row.Name, row.Kind, row.DeviceName, row.Area, row.Address, row.DataType, row.Writable, row.Archive, row.Quality, row.SampleTime, row.Validity, row.Conclusion, row.Note })));
            AddText("04-报警测试记录.csv", Csv(["规则编号", "键", "测点", "类型", "条件", "级别", "延迟秒", "回差", "恢复延迟秒", "响应时间秒", "状态", "结果", "备注"],
                package.AlarmRules.Select(row => new[] { row.RuleId.ToString(CultureInfo.InvariantCulture), row.Key, row.TagName, row.Type, row.Condition, row.Level, row.DelaySec.ToString(CultureInfo.InvariantCulture), row.RecoverDeadband.ToString(CultureInfo.InvariantCulture), row.OffDelaySec.ToString(CultureInfo.InvariantCulture), row.ResponseTimeSec.ToString(CultureInfo.InvariantCulture), row.State, row.Result, row.Note })));
            AddText("05-设备通信报告.csv", Csv(["设备编号", "名称", "区域", "协议", "端点", "启用", "在线", "最近轮询", "最近周期(ms)", "轮询周期(ms)", "超时(ms)", "通信失败", "结果", "错误", "备注"],
                package.Devices.Select(row => new[] { row.DeviceId.ToString(CultureInfo.InvariantCulture), row.Name, row.Area, row.Protocol, row.Endpoint, row.Enabled, row.Online, row.LastPoll, row.LastCycleMs.ToString(CultureInfo.InvariantCulture), row.PollIntervalMs.ToString(CultureInfo.InvariantCulture), row.TimeoutMs.ToString(CultureInfo.InvariantCulture), row.CommFailures.ToString(CultureInfo.InvariantCulture), row.Result, row.Error, row.Note })));
            var perf = package.Performance;
            AddText("06-系统性能报告.csv", Csv(["CPU(%)", "处理器数", "内存使用(%)", "内存总量", "数据盘可用", "历史盘可用", "采集周期均值(ms)", "采集周期最大(ms)", "持续(ms)"],
                [new[] { perf.CpuPercent.ToString(CultureInfo.InvariantCulture), perf.ProcessorCount.ToString(CultureInfo.InvariantCulture), perf.MemoryUsedPercent.ToString(CultureInfo.InvariantCulture), perf.MemoryTotalBytes.ToString(CultureInfo.InvariantCulture), perf.DataDiskFreeBytes.ToString(CultureInfo.InvariantCulture), perf.HistoryDiskFreeBytes.ToString(CultureInfo.InvariantCulture), perf.AverageCycleMs.ToString(CultureInfo.InvariantCulture), perf.MaxCycleMs.ToString(CultureInfo.InvariantCulture), perf.DurationMs.ToString(CultureInfo.InvariantCulture) }]));
            var issueRows = package.Issues.Select(row => new[] { row.Sequence.ToString(CultureInfo.InvariantCulture), row.Category, row.Check, row.Level, row.Title, row.Detail, row.Status }).ToList();
            issueRows.AddRange(findings.Select(item => new[]
            {
                item.Id.ToString(CultureInfo.InvariantCulture), "分层验收", item.Severity, item.Severity, item.Title,
                $"{item.Description}（状态：{item.Status}）", item.Status
            }));
            AddText("07-未解决问题清单.csv", Csv(["序号", "类别", "检查项", "级别", "标题", "详情", "状态"], issueRows));
        }
        else
        {
            AddText("03-测点检查清单.csv", Csv(["说明"], [["未关联自动验收报告快照；测点检查以用例执行记录与证据为准"]]));
            AddText("04-报警测试记录.csv", Csv(["说明"], [["未关联自动验收报告快照；报警测试以用例执行记录与证据为准"]]));
            AddText("05-设备通信报告.csv", Csv(["说明"], [["未关联自动验收报告快照；设备通信以用例执行记录与证据为准"]]));
            AddText("06-系统性能报告.csv", Csv(["说明"], [["未关联自动验收报告快照；系统性能以用例执行记录与证据为准"]]));
            AddText("07-未解决问题清单.csv", Csv(["问题编号", "级别", "标题", "说明", "状态", "闭环人", "闭环时间"],
                findings.Select(item => new[] { item.Id.ToString(CultureInfo.InvariantCulture), item.Severity, item.Title, item.Description, item.Status, item.ClosedBy ?? "", item.ClosedTs?.ToString(CultureInfo.InvariantCulture) ?? "" })));
        }

        AddText("support/plan.json", JsonSerializer.Serialize(new
        {
            run = new { run.Id, run.Phase, run.Environment, run.ProductVersion, run.ConfigVersion, run.ConfigContentHash, run.PlanSha256 },
            cases = AcceptanceCaseCatalog.ForPhase(run.Phase)
        }, new JsonSerializerOptions(Json) { WriteIndented = true }));
        AddText("support/cases.json", JsonSerializer.Serialize(cases.Select(item => new
        {
            item.CaseKey, item.Category, item.Title, item.Kind, item.Expected, item.Status, item.Actual, item.Note,
            item.Executor, item.ExecutedTs, item.WriteTestId,
            evidence = evidence.Where(e => e.CaseId == item.Id).Select(e => new { e.Id, e.Kind, e.FileName, e.Sha256, e.SizeBytes, e.Simulated, e.SourceRecordId }).ToList()
        }), new JsonSerializerOptions(Json) { WriteIndented = true }));
        AddText("support/findings-retests.json", JsonSerializer.Serialize(new
        {
            findings,
            retests = retests.OrderBy(item => item.Id)
        }, new JsonSerializerOptions(Json) { WriteIndented = true }));
        AddText("support/evidence-index.json", JsonSerializer.Serialize(evidence.Select(item => new
        {
            item.Id, item.CaseId, item.Kind, item.FileName, item.ContentType, item.Sha256, item.SizeBytes,
            item.Simulated, item.Summary, item.SourceRecordId, item.RecordedBy, item.RecordedTs,
            file = item.Content is { Length: > 0 } ? $"support/evidence/files/{EvidencePath(item)}" : null
        }), new JsonSerializerOptions(Json) { WriteIndented = true }));
        AddText("support/signoffs.json", JsonSerializer.Serialize(signoffs, new JsonSerializerOptions(Json) { WriteIndented = true }));
        AddText("support/run.json", JsonSerializer.Serialize(new
        {
            view.Id, view.Phase, view.Environment, view.Status, view.Locked, view.Title, view.Note,
            view.ProductVersion, view.ConfigVersion, view.ConfigContentHash, view.PlanSha256,
            view.SignatureHash, view.SignedTs, view.LockedTs, view.AcceptanceReportId, view.ScanFileName,
            view.ScanSha256, view.CreatedBy, view.CreatedTs, view.Counts, view.Readiness
        }, new JsonSerializerOptions(Json) { WriteIndented = true }));

        foreach (var item in evidence.Where(item => item.Content is { Length: > 0 }))
            entries.Add(($"support/evidence/files/{EvidencePath(item)}", item.Content!));
        if (run.ScanContent is { Length: > 0 })
            entries.Add(($"support/scan/{SafeFile(run.ScanFileName ?? "signoff-scan", "bin")}", run.ScanContent));

        var manifest = new
        {
            schemaVersion = 1,
            generatedTs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            runId = run.Id,
            phase = run.Phase,
            environment = run.Environment,
            status = run.Status,
            locked = run.Locked,
            signedTs = run.SignedTs,
            signatureHash = run.SignatureHash,
            productVersion = run.ProductVersion,
            configVersion = run.ConfigVersion,
            configContentHash = run.ConfigContentHash,
            planSha256 = run.PlanSha256,
            scanSha256 = run.ScanSha256,
            counts = view.Counts,
            categories = new[]
            {
                "01-FAT报告.html", "02-SAT报告.html", "03-测点检查清单.csv", "04-报警测试记录.csv",
                "05-设备通信报告.csv", "06-系统性能报告.csv", "07-未解决问题清单.csv"
            },
            files = entries.OrderBy(item => item.Path, StringComparer.Ordinal).Select(item => new
            {
                path = item.Path, sha256 = Sha256(item.Bytes), size = item.Bytes.Length
            }).ToList()
        };
        var manifestBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(manifest, new JsonSerializerOptions(Json) { WriteIndented = true }));
        var manifestSha = Sha256(manifestBytes);
        entries.Add(("manifest.json", manifestBytes));
        entries.Add(("manifest.sha256", Encoding.UTF8.GetBytes($"{manifestSha}  manifest.json\n")));
        var sums = new StringBuilder();
        foreach (var (path, bytes) in entries.OrderBy(item => item.Path, StringComparer.Ordinal))
            sums.Append(Sha256(bytes)).Append("  ").Append(path).Append('\n');
        entries.Add(("SHA256SUMS.txt", Encoding.UTF8.GetBytes(sums.ToString())));

        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, bytes) in entries)
            {
                var entry = zip.CreateEntry(path, CompressionLevel.Optimal);
                await using var stream = entry.Open();
                await stream.WriteAsync(bytes, ct);
            }
        }
        var archive = output.ToArray();
        _logger?.LogInformation("验收运行 {RunId} 交付归档已生成：{Files} 个文件，摘要 {Hash}", run.Id, entries.Count, manifestSha);
        return new AcceptanceArchiveResult(archive, $"acceptance-{run.Id}.zip", manifestSha, Sha256(archive));
    }

    private async Task<AcceptanceCaseRun> LoadUnlockedAsync(ConfigDbContext db, string runId, CancellationToken ct)
    {
        if (runId.StartsWith(DeliveryChecklistService.IdPrefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("标准交付检查单必须使用 /api/delivery-checklist 接口");
        var run = await db.AcceptanceCaseRuns.FirstOrDefaultAsync(item => item.Id == runId, ct)
            ?? throw new KeyNotFoundException($"未找到验收运行 {runId}");
        if (run.Locked || run.Status == StatusSigned)
            throw new InvalidOperationException("验收运行已签收锁定，原件不可修改");
        return run;
    }

    private async Task<(List<AcceptanceCaseRecord>, List<AcceptanceCaseEvidence>, List<AcceptanceFinding>,
        List<AcceptanceRetest>, List<AcceptanceSignoff>)> LoadRelatedAsync(ConfigDbContext db, string runId, CancellationToken ct)
    {
        var cases = await db.AcceptanceCaseRecords.AsNoTracking().Where(item => item.RunId == runId).OrderBy(item => item.Id).ToListAsync(ct);
        var evidence = await db.AcceptanceCaseEvidence.AsNoTracking().Where(item => item.RunId == runId).OrderBy(item => item.Id).ToListAsync(ct);
        var findings = await db.AcceptanceFindings.AsNoTracking().Where(item => item.RunId == runId).OrderBy(item => item.Id).ToListAsync(ct);
        var findingIds = findings.Select(item => item.Id).ToList();
        var retests = await db.AcceptanceRetests.AsNoTracking().Where(item => item.RunId == runId || findingIds.Contains(item.FindingId))
            .OrderBy(item => item.Id).ToListAsync(ct);
        var signoffs = await db.AcceptanceSignoffs.AsNoTracking().Where(item => item.RunId == runId).OrderBy(item => item.Id).ToListAsync(ct);
        return (cases, evidence, findings, retests, signoffs);
    }

    private async Task<AcceptanceCaseRunView> ViewAsync(ConfigDbContext db, AcceptanceCaseRun run, CancellationToken ct)
    {
        var (cases, evidence, findings, retests, signoffs) = await LoadRelatedAsync(db, run.Id, ct);
        var latest = await db.ConfigVersions.AsNoTracking().OrderByDescending(item => item.Id)
            .Select(item => new { item.Id, item.ContentSha256 }).FirstOrDefaultAsync(ct);
        var currentConfigVersion = latest is null ? "未建立" : $"v{latest.Id}";
        var currentConfigHash = latest?.ContentSha256 ?? "";

        var caseKeyById = cases.ToDictionary(item => item.Id, item => item.CaseKey);
        var caseViews = cases.Select(item => new AcceptanceCaseItemView(
            item.Id, item.CaseKey, item.Category, item.Title, item.Description, item.Kind, run.Phase, run.Environment,
            item.Expected, item.Status, item.Actual, item.Note, item.Executor, item.ExecutedTs, item.WriteTestId,
            evidence.Where(e => e.CaseId == item.Id).OrderBy(e => e.Id)
                .Select(e => ToEvidenceView(e, e.CaseId is int cid && caseKeyById.TryGetValue(cid, out var key) ? key : null)).ToList(),
            FindViews(findings.Where(f => f.CaseId == item.Id).ToList(), retests))).ToList();
        var findingViews = FindViews(findings, retests);
        var signoffViews = signoffs.Select(item => new AcceptanceSignoffView(item.Id, item.RunId, item.SignerRole,
            item.SignerName, item.SignerIdentity, item.SignatureNote, item.SignatureSha256, item.RecordedBy, item.SignedTs)).ToList();
        var readiness = ComputeReadiness(run, cases, evidence, findings, retests, signoffs, currentConfigVersion, currentConfigHash);
        var counts = new AcceptanceRunCountsView(cases.Count, cases.Count(item => item.Status == CasePass),
            cases.Count(item => item.Status == CaseFail), cases.Count(item => item.Status == CaseNotExecuted),
            cases.Count(item => item.Status == CasePending), cases.Count(item => item.Status == CaseNotApplicable),
            findings.Count, findings.Count(item => item.Status != "verified"), evidence.Count, signoffs.Count);
        return new AcceptanceCaseRunView(run.Id, run.Phase, run.Environment, run.Status, run.Locked, run.Title, run.Note,
            run.ProductVersion, run.ConfigVersion, run.ConfigContentHash, run.PlanSha256, run.AcceptanceReportId,
            run.CreatedBy, run.CreatedTs, run.UpdatedBy, run.UpdatedTs, run.SignedTs, run.SignatureHash, run.LockedTs,
            run.ScanFileName, run.ScanContentType, run.ScanSha256, run.ScanUploadedTs, run.ScanUploadedBy,
            run.ScanContent is { Length: > 0 }, readiness, counts, caseViews, findingViews, signoffViews);
    }

    private static IReadOnlyList<AcceptanceFindingView> FindViews(IReadOnlyList<AcceptanceFinding> findings,
        IReadOnlyList<AcceptanceRetest> retests) =>
        findings.OrderBy(item => item.Id).Select(item => new AcceptanceFindingView(item.Id, item.RunId, item.CaseId,
            item.Severity, item.Title, item.Description, item.Status, item.Owner, item.CreatedBy, item.CreatedTs,
            item.ClosedBy, item.ClosedTs, item.ResolutionNote,
            retests.Where(retest => retest.FindingId == item.Id).OrderBy(retest => retest.AttemptNo)
                .Select(retest => new AcceptanceRetestView(retest.Id, retest.FindingId, retest.AttemptNo, retest.Result,
                    retest.Note, retest.RetestedBy, retest.RetestedTs)).ToList())).ToList();

    private static AcceptanceEvidenceView ToEvidenceView(AcceptanceCaseEvidence item, string? caseKey) => new(
        item.Id, item.RunId, item.CaseId, caseKey, item.Kind, item.FileName,
        item.ContentType, item.Sha256, item.SizeBytes, item.Content is { Length: > 0 }, item.Simulated, item.Summary,
        item.SourceRecordId, item.RecordedBy, item.RecordedTs);

    private static AcceptanceRunReadinessView ComputeReadiness(AcceptanceCaseRun run,
        IReadOnlyList<AcceptanceCaseRecord> cases, IReadOnlyList<AcceptanceCaseEvidence> evidence,
        IReadOnlyList<AcceptanceFinding> findings, IReadOnlyList<AcceptanceRetest> retests,
        IReadOnlyList<AcceptanceSignoff> signoffs, string currentConfigVersion, string currentConfigHash)
    {
        var blockers = new List<string>();
        if (!string.Equals(run.ProductVersion, ProductVersion.Current, StringComparison.Ordinal))
            blockers.Add($"软件版本已变化：当前 {ProductVersion.Current}，运行绑定 {run.ProductVersion}");
        if (!string.Equals(run.ConfigVersion, currentConfigVersion, StringComparison.Ordinal)
            || !string.Equals(run.ConfigContentHash, currentConfigHash, StringComparison.Ordinal))
            blockers.Add($"配置版本已变化：当前 {currentConfigVersion}，运行绑定 {run.ConfigVersion}，请基于当前版本新建验收运行");

        foreach (var item in cases.OrderBy(item => item.Id))
        {
            switch (item.Status)
            {
                case CasePass:
                    var caseEvidence = evidence.Where(e => e.CaseId == item.Id).ToList();
                    if (caseEvidence.Count == 0)
                        blockers.Add($"用例 {item.CaseKey} 缺少关键证据");
                    var definition = AcceptanceCaseCatalog.Find(run.Phase, item.CaseKey);
                    if (definition?.Kind == AcceptanceCaseCatalog.KindRealAction
                        && !caseEvidence.Any(e => e.Kind == "write-test" && !string.IsNullOrWhiteSpace(e.SourceRecordId)
                            && (item.WriteTestId is null || string.Equals(e.SourceRecordId, item.WriteTestId, StringComparison.Ordinal))))
                        blockers.Add($"真实动作用例 {item.CaseKey} 缺少写入测试证据");
                    break;
                case CaseNotApplicable:
                    break;
                case CaseNotExecuted:
                    blockers.Add($"用例 {item.CaseKey} 尚未执行");
                    break;
                case CasePending:
                    blockers.Add($"用例 {item.CaseKey} 超时待核实，必须核实后重新记录结果");
                    break;
                case CaseFail:
                    blockers.Add($"用例 {item.CaseKey} 未通过");
                    break;
                default:
                    blockers.Add($"用例 {item.CaseKey} 状态未知（{item.Status}），必须阻止通过");
                    break;
            }
        }

        foreach (var finding in findings.OrderBy(item => item.Id))
        {
            var retestPass = retests.Any(item => item.FindingId == finding.Id && item.Result == CasePass);
            if (finding.Status != "verified")
            {
                blockers.Add(finding.Severity == "P0"
                    ? $"P0 问题 #{finding.Id} 未闭环：{finding.Title}（必须复验通过）"
                    : $"问题 #{finding.Id}（{finding.Severity}）未闭环：{finding.Title}");
            }
            else if (finding.Severity == "P0" && !retestPass)
            {
                blockers.Add($"P0 问题 #{finding.Id} 缺少复验通过记录：{finding.Title}");
            }
        }

        var delivery = signoffs.FirstOrDefault(item => item.SignerRole == "delivery");
        var customer = signoffs.FirstOrDefault(item => item.SignerRole == "customer");
        if (delivery is null) blockers.Add("缺少交付方（delivery）签认");
        if (customer is null) blockers.Add("缺少客户方（customer）签认");
        if (delivery is not null && customer is not null
            && string.Equals(delivery.SignerIdentity, customer.SignerIdentity, StringComparison.OrdinalIgnoreCase))
            blockers.Add("双签认必须由两名独立不同身份的人员签署");
        if (run.ScanContent is not { Length: > 0 } || string.IsNullOrWhiteSpace(run.ScanSha256))
            blockers.Add("缺少纸质签认扫描件");
        return new AcceptanceRunReadinessView(blockers.Count == 0, blockers);
    }

    private static string SignatureHash(AcceptanceCaseRun run, IReadOnlyList<AcceptanceCaseRecord> cases,
        IReadOnlyList<AcceptanceCaseEvidence> evidence, IReadOnlyList<AcceptanceFinding> findings,
        IReadOnlyList<AcceptanceRetest> retests, IReadOnlyList<AcceptanceSignoff> signoffs)
    {
        var payload = JsonSerializer.Serialize(new
        {
            run = new { run.Id, run.Phase, run.Environment, run.Title, run.Note, run.ProductVersion, run.ConfigVersion, run.ConfigContentHash, run.PlanSha256, run.AcceptanceReportId, scanSha256 = run.ScanSha256 },
            cases = cases.OrderBy(item => item.Id).Select(item => new { item.CaseKey, item.Kind, item.Status, item.Actual, item.Note, item.Executor, item.ExecutedTs, item.WriteTestId }),
            evidence = evidence.OrderBy(item => item.Id).Select(item => new { item.CaseId, item.Kind, item.FileName, item.Sha256, item.SizeBytes, item.Simulated, item.SourceRecordId, item.RecordedBy, item.RecordedTs }),
            findings = findings.OrderBy(item => item.Id).Select(item => new { item.Severity, item.Title, item.Description, item.Status, item.ClosedBy, item.ClosedTs, item.ResolutionNote }),
            retests = retests.OrderBy(item => item.Id).Select(item => new { item.FindingId, item.AttemptNo, item.Result, item.Note, item.RetestedBy, item.RetestedTs }),
            signoffs = signoffs.OrderBy(item => item.Id).Select(item => new { item.SignerRole, item.SignerName, item.SignerIdentity, item.SignatureNote, item.SignatureSha256, item.SignedTs })
        }, Json);
        return Sha256(payload);
    }

    private static string ReportHtml(AcceptanceCaseRun run, AcceptanceCaseRunView view,
        IReadOnlyList<AcceptanceCaseRecord> cases, IReadOnlyList<AcceptanceCaseEvidence> evidence,
        IReadOnlyList<AcceptanceFinding> findings, IReadOnlyList<AcceptanceRetest> retests,
        IReadOnlyList<AcceptanceSignoff> signoffs, string phase)
    {
        var current = run.Phase == phase;
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\"><title>");
        sb.Append(H($"{AcceptanceCaseCatalog.PhaseLabel(phase)} · {run.Title}"));
        sb.Append("</title><style>body{font-family:'Microsoft YaHei',sans-serif;margin:24px;color:#1f2937}table{border-collapse:collapse;width:100%;font-size:12px}td,th{border:1px solid #cbd5e1;padding:5px;text-align:left}th{background:#eef2f7}.muted{color:#64748b;font-size:12px}</style></head><body>");
        sb.Append($"<h1>{H(AcceptanceCaseCatalog.PhaseLabel(phase))}</h1>");
        sb.Append($"<p class=\"muted\">运行 {H(run.Id)} · 阶段 {H(run.Phase)} · 环境 {H(run.Environment)} · 状态 {H(run.Status)} · 锁定 {(run.Locked ? "是" : "否")}</p>");
        if (!current)
        {
            sb.Append("<p>本次交付归档未包含该阶段的独立验收运行；请以对应阶段已锁定运行的归档为准。</p>");
        }
        else
        {
            sb.Append($"<p>标题：{H(run.Title)} · 软件版本：{H(run.ProductVersion)} · 配置版本：{H(run.ConfigVersion)} · 配置摘要：{H(Short(run.ConfigContentHash))}</p>");
            sb.Append($"<p>创建：{H(run.CreatedBy)} · 签名摘要：{H(run.SignatureHash ?? "-")} · 签收时间：{H(run.SignedTs?.ToString(CultureInfo.InvariantCulture) ?? "-")}</p>");
            sb.Append($"<p>用例 {view.Counts.TotalCases}：通过 {view.Counts.Passed}，失败 {view.Counts.Failed}，未执行 {view.Counts.NotExecuted}，待核实 {view.Counts.PendingVerification}，不适用 {view.Counts.NotApplicable}；问题 {view.Counts.Findings}（未闭环 {view.Counts.OpenFindings}）</p>");
            sb.Append("<h2>用例执行记录</h2><table><tr><th>用例</th><th>类别</th><th>标题</th><th>类型</th><th>结果</th><th>执行人</th><th>实际结果</th><th>证据</th></tr>");
            foreach (var item in cases.OrderBy(item => item.CaseKey, StringComparer.Ordinal))
            {
                var count = evidence.Count(e => e.CaseId == item.Id);
                sb.Append($"<tr><td>{H(item.CaseKey)}</td><td>{H(item.Category)}</td><td>{H(item.Title)}</td><td>{H(item.Kind)}</td><td>{H(item.Status)}</td><td>{H(item.Executor ?? "-")}</td><td>{H(item.Actual)}</td><td>{count}</td></tr>");
            }
            sb.Append("</table>");
            sb.Append("<h2>问题与复验</h2><table><tr><th>编号</th><th>级别</th><th>标题</th><th>状态</th><th>复验</th></tr>");
            foreach (var item in findings.OrderBy(item => item.Id))
            {
                var retestText = string.Join("；", retests.Where(r => r.FindingId == item.Id).OrderBy(r => r.AttemptNo)
                    .Select(r => $"#{r.AttemptNo} {r.Result} {r.Note} · {r.RetestedBy}"));
                sb.Append($"<tr><td>#{item.Id}</td><td>{H(item.Severity)}</td><td>{H(item.Title)}</td><td>{H(item.Status)}</td><td>{H(retestText)}</td></tr>");
            }
            sb.Append("</table>");
            sb.Append("<h2>双签认</h2><table><tr><th>角色</th><th>签认人</th><th>身份</th><th>意见</th><th>时间</th><th>签名摘要</th></tr>");
            foreach (var item in signoffs.OrderBy(item => item.Id))
                sb.Append($"<tr><td>{H(item.SignerRole)}</td><td>{H(item.SignerName)}</td><td>{H(item.SignerIdentity)}</td><td>{H(item.SignatureNote)}</td><td>{item.SignedTs}</td><td>{H(Short(item.SignatureSha256))}</td></tr>");
            sb.Append("</table>");
            if (!string.IsNullOrWhiteSpace(run.ScanFileName))
                sb.Append($"<p class=\"muted\">纸质签认扫描件：{H(run.ScanFileName)} · SHA-256 {H(run.ScanSha256)}</p>");
        }
        sb.Append("<p class=\"muted\">由 Scada 生成 · 七类交付材料随 ZIP 提供，摘要见 manifest.json / SHA256SUMS.txt</p></body></html>");
        return sb.ToString();
    }

    private static string Csv(string[] headers, IEnumerable<string[]> rows)
    {
        var sb = new StringBuilder();
        sb.Append('\uFEFF');
        sb.Append(string.Join(",", headers.Select(CsvField))).Append('\n');
        foreach (var row in rows)
            sb.Append(string.Join(",", row.Select(CsvField))).Append('\n');
        return sb.ToString();
    }

    private static string CsvField(string? value)
    {
        var text = value ?? "";
        if (text.Contains('"') || text.Contains(',') || text.Contains('\n') || text.Contains('\r'))
            return "\"" + text.Replace("\"", "\"\"") + "\"";
        return text;
    }

    private static string EvidencePath(AcceptanceCaseEvidence item) =>
        $"{item.Id:D4}-{SafeFile(item.FileName, "bin")}";

    private static string SafeFile(string name, string fallbackExtension)
    {
        var fileName = Path.GetFileName((name ?? "").Trim());
        if (string.IsNullOrWhiteSpace(fileName)) fileName = "file." + fallbackExtension;
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(fileName.Select(ch => invalid.Contains(ch) || ch is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|' ? '_' : ch).ToArray());
        cleaned = cleaned.Trim().TrimEnd('.');
        if (cleaned.Length == 0) cleaned = "file." + fallbackExtension;
        if (cleaned.Length > 120) cleaned = cleaned[..100] + "." + fallbackExtension;
        return cleaned;
    }

    private static bool LooksPending(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return false;
        var text = message.ToLowerInvariant();
        return text.Contains("超时") || text.Contains("timeout") || text.Contains("unknown")
            || text.Contains("未知") || text.Contains("待核实") || text.Contains("未确认");
    }

    private static string H(string? text) => WebUtility.HtmlEncode(text ?? "");

    private static string Short(string? hash) =>
        string.IsNullOrWhiteSpace(hash) ? "-" : hash[..Math.Min(12, hash.Length)] + "…";

    private static string Clip(string? text, int max)
    {
        var value = (text ?? "").Trim();
        return value.Length <= max ? value : value[..max];
    }

    private static string Sha256(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static string Sha256(string text) => Sha256(Encoding.UTF8.GetBytes(text));
}
