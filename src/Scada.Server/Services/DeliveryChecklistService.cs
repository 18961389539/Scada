using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Scada.Collector;
using Scada.Core.Entities;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Versioning;
using Scada.Data;
using Scada.Server.External.Tcp;
using Scada.Server.Licensing;
using Scada.Server.Reports;

namespace Scada.Server.Services;

/// <summary>
/// 16 项标准交付检查单。复用既有验收运行的记录、证据、双签认、扫描件与锁定表，
/// 以 CHK- 前缀与 8+8 分层 FAT/SAT 用例隔离；不新增数据库迁移，也不改写既有用例目录。
/// </summary>
public sealed class DeliveryChecklistService
{
    public const string IdPrefix = "CHK-";
    private const int MaxEvidenceBytes = AcceptanceCaseService.MaxEvidenceBytes;
    private const int MaxScanBytes = AcceptanceCaseService.MaxScanBytes;
    private const string AutoExecutor = "system:automatic";
    private const string AutoEvidenceKind = "automatic-check";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false
    };
    private static readonly JsonSerializerOptions PrettyJson = new(Json) { WriteIndented = true };
    private static readonly string[] AllowedEvidenceKinds =
        ["note", "screenshot", "log", "measurement", "attachment", "acceptance-report", "write-test"];
    private static readonly string[] AllowedScanTypes = ["application/pdf", "image/png", "image/jpeg", "image/jpg"];

    private readonly IDbContextFactory<ConfigDbContext> _factory;
    private readonly ProjectAcceptanceService _acceptance;
    private readonly ILogger<DeliveryChecklistService>? _logger;
    private readonly IDeviceDriverFactory? _drivers;
    private readonly IProtocolDriverAvailability? _driverAvailability;
    private readonly LicenseService? _license;
    private readonly ReportSigner? _reportSigner;
    private readonly ExternalTcpHost? _tcp;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public DeliveryChecklistService(
        IDbContextFactory<ConfigDbContext> factory,
        ProjectAcceptanceService acceptance,
        ILogger<DeliveryChecklistService>? logger = null,
        IDeviceDriverFactory? drivers = null,
        IProtocolDriverAvailability? driverAvailability = null,
        LicenseService? license = null,
        ReportSigner? reportSigner = null,
        ExternalTcpHost? tcp = null)
    {
        _factory = factory;
        _acceptance = acceptance;
        _logger = logger;
        _drivers = drivers;
        _driverAvailability = driverAvailability;
        _license = license;
        _reportSigner = reportSigner;
        _tcp = tcp;
    }

    public static IReadOnlyList<DeliveryChecklistDefinitionView> Catalog(string? phase = null)
    {
        if (!string.IsNullOrWhiteSpace(phase)) AcceptanceCaseCatalog.NormalizePhase(phase);
        return DeliveryChecklistCatalog.Items.Select(x => new DeliveryChecklistDefinitionView(
            x.Key, x.Sequence, x.Category, x.Title, x.Method, x.Expected, x.Nature, x.Binding,
            x.Required, x.EvidenceHint, x.CommandHint)).ToList();
    }

    public async Task<IReadOnlyList<DeliveryChecklistRunSummary>> ListAsync(string? phase, CancellationToken ct = default)
    {
        var normalized = string.IsNullOrWhiteSpace(phase) ? null : AcceptanceCaseCatalog.NormalizePhase(phase);
        await using var db = await _factory.CreateDbContextAsync(ct);
        var query = db.AcceptanceCaseRuns.AsNoTracking().Where(x => x.Id.StartsWith(IdPrefix));
        if (normalized is not null) query = query.Where(x => x.Phase == normalized);
        var runs = await query.OrderByDescending(x => x.CreatedTs).ThenByDescending(x => x.Id).Take(100).ToListAsync(ct);
        var result = new List<DeliveryChecklistRunSummary>();
        foreach (var run in runs)
        {
            var items = await db.AcceptanceCaseRecords.AsNoTracking().Where(x => x.RunId == run.Id).ToListAsync(ct);
            result.Add(new DeliveryChecklistRunSummary(run.Id, run.Phase, run.Status, run.Locked, run.Title,
                run.ProductVersion, run.ConfigVersion, run.CreatedBy, run.CreatedTs, run.SignedTs,
                items.Count, items.Count(x => x.Status == AcceptanceCaseService.CasePass),
                items.Count(x => x.Status == AcceptanceCaseService.CaseFail),
                items.Count(x => x.Status == AcceptanceCaseService.CaseNotExecuted)));
        }
        return result;
    }

    public async Task<DeliveryChecklistRunView> GetAsync(string id, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var run = await LoadRunAsync(db, id, tracking: false, ct);
        return await ViewAsync(db, run, ct);
    }

    public async Task<DeliveryChecklistRunView> CreateAsync(DeliveryChecklistCreateRequest request, string user, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var phase = AcceptanceCaseCatalog.NormalizePhase(request.Phase);
            var expectedEnvironment = AcceptanceCaseCatalog.EnvironmentForPhase(phase);
            var environment = string.IsNullOrWhiteSpace(request.Environment) ? expectedEnvironment : request.Environment.Trim().ToLowerInvariant();
            if (!string.Equals(environment, expectedEnvironment, StringComparison.Ordinal))
                throw new ArgumentException($"交付检查单环境与阶段不匹配：{AcceptanceCaseCatalog.PhaseLabel(phase)} 仅允许 {expectedEnvironment}");
            await using var db = await _factory.CreateDbContextAsync(ct);
            var (configVersion, configHash) = await CurrentConfigAsync(db, ct);
            var reportId = string.IsNullOrWhiteSpace(request.AcceptanceReportId) ? null : request.AcceptanceReportId.Trim();
            ProjectAcceptanceStoredReport? stored = null;
            if (reportId is not null)
            {
                stored = await _acceptance.GetStoredAsync(reportId, ct) ?? throw new ArgumentException($"未找到验收报告 {reportId}");
                ValidateReportBinding(stored.Report, phase, configVersion, configHash);
            }

            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var prefix = phase == AcceptanceCaseCatalog.PhaseFat ? "FAT" : "SAT";
            var runId = $"{IdPrefix}{prefix}-{DateTimeOffset.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
            var definitions = DeliveryChecklistCatalog.Items;
            var planSha = Sha256(JsonSerializer.Serialize(new
            {
                templateVersion = DeliveryChecklistCatalog.Version, phase, environment,
                ProductVersion.Current, configVersion, configHash, acceptanceReportId = reportId,
                items = definitions.Select(x => new { x.Key, x.Title, x.Method, x.Expected, x.Nature, x.Binding })
            }, Json));
            var run = new AcceptanceCaseRun
            {
                Id = runId, Phase = phase, Environment = environment, Status = AcceptanceCaseService.StatusActive, Locked = false,
                Title = string.IsNullOrWhiteSpace(request.Title) ? $"{AcceptanceCaseCatalog.PhaseLabel(phase)}交付检查单" : Clip(request.Title, 200),
                Note = Clip(request.Note ?? "", 1000), ProductVersion = ProductVersion.Current,
                ConfigVersion = configVersion, ConfigContentHash = configHash, PlanSha256 = planSha,
                AcceptanceReportId = reportId, CreatedBy = user, CreatedTs = now, UpdatedBy = user, UpdatedTs = now
            };
            db.AcceptanceCaseRuns.Add(run);
            var records = new List<AcceptanceCaseRecord>();
            foreach (var definition in definitions)
            {
                var record = new AcceptanceCaseRecord
                {
                    RunId = runId, CaseKey = definition.Key, Category = definition.Category, Title = definition.Title,
                    Description = definition.Method, Kind = definition.Nature, Expected = definition.Expected,
                    Status = AcceptanceCaseService.CaseNotExecuted, Actual = "", Note = ""
                };
                records.Add(record);
                db.AcceptanceCaseRecords.Add(record);
            }
            await db.SaveChangesAsync(ct);
            await ApplyAutomaticAsync(db, run, records, stored, user, now, ct);
            await db.SaveChangesAsync(ct);
            _logger?.LogInformation("交付检查单 {RunId}（{Phase}/{Environment}）已创建，自动项已按当前快照采集", runId, phase, environment);
            return await ViewAsync(db, run, ct);
        }
        finally { _gate.Release(); }
    }

    public async Task<DeliveryChecklistRunView> RefreshAutomaticAsync(string runId, string user, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await using var db = await _factory.CreateDbContextAsync(ct);
            var run = await LoadRunAsync(db, runId, tracking: true, ct);
            if (run.Locked) throw new InvalidOperationException("交付检查单已锁定，不能刷新自动检查项");
            var (configVersion, configHash) = await CurrentConfigAsync(db, ct);
            if (!string.Equals(run.ProductVersion, ProductVersion.Current, StringComparison.Ordinal)
                || !string.Equals(run.ConfigVersion, configVersion, StringComparison.Ordinal)
                || !string.Equals(run.ConfigContentHash, configHash, StringComparison.Ordinal))
                throw new InvalidOperationException("软件或配置版本已变化，旧检查单自动项已过期，请新建检查单");
            var records = await db.AcceptanceCaseRecords.Where(x => x.RunId == runId).ToListAsync(ct);
            var stored = string.IsNullOrWhiteSpace(run.AcceptanceReportId) ? null : await _acceptance.GetStoredAsync(run.AcceptanceReportId, ct);
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            await ApplyAutomaticAsync(db, run, records, stored, user, now, ct);
            run.UpdatedBy = user;
            run.UpdatedTs = now;
            await db.SaveChangesAsync(ct);
            return await ViewAsync(db, run, ct);
        }
        finally { _gate.Release(); }
    }

    public async Task<DeliveryChecklistRunView> RecordItemAsync(string runId, string itemKey, DeliveryChecklistRecordRequest request, string user, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await using var db = await _factory.CreateDbContextAsync(ct);
            var run = await LoadRunAsync(db, runId, tracking: true, ct);
            if (run.Locked) throw new InvalidOperationException("交付检查单已锁定，不能修改检查结果");
            var record = await db.AcceptanceCaseRecords.FirstOrDefaultAsync(x => x.RunId == runId && x.CaseKey == itemKey, ct)
                ?? throw new KeyNotFoundException($"未找到检查项 {itemKey}");
            var definition = DeliveryChecklistCatalog.Find(record.CaseKey) ?? throw new ArgumentException($"未知检查项 {itemKey}");
            if (definition.Nature == DeliveryChecklistCatalog.NatureAutomatic)
                throw new ArgumentException("自动检查项只能通过刷新自动采集更新，不能手工改为通过或失败");
            var status = (request.Status ?? "").Trim().ToLowerInvariant();
            if (status is not (AcceptanceCaseService.CasePass or AcceptanceCaseService.CaseFail or AcceptanceCaseService.CaseNotApplicable))
                throw new ArgumentException("检查结论只能是 pass、fail 或 not-applicable");
            var actual = Clip(request.Actual ?? "", 1000);
            var note = Clip(request.Note ?? "", 1000);
            if (status == AcceptanceCaseService.CaseNotApplicable && note.Length == 0)
                throw new ArgumentException("不适用必须填写原因");
            if (status is AcceptanceCaseService.CasePass or AcceptanceCaseService.CaseFail && actual.Length == 0)
                throw new ArgumentException("通过或失败必须填写实际结果");
            if (status == AcceptanceCaseService.CasePass)
            {
                var evidence = await db.AcceptanceCaseEvidence.AsNoTracking().Where(x => x.RunId == runId && x.CaseId == record.Id).ToListAsync(ct);
                if (evidence.Count == 0) throw new ArgumentException("检查项记为通过前必须上传至少一份证据");
                if (run.Phase == AcceptanceCaseCatalog.PhaseSat && evidence.Any(x => x.Simulated))
                    throw new ArgumentException("现场验收不接受模拟值证据");
            }
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            record.Status = status;
            record.Actual = actual;
            record.Note = note;
            record.Executor = user;
            record.ExecutedTs = now;
            run.UpdatedBy = user;
            run.UpdatedTs = now;
            await db.SaveChangesAsync(ct);
            return await ViewAsync(db, run, ct);
        }
        finally { _gate.Release(); }
    }

    public async Task<DeliveryChecklistRunView> AddEvidenceAsync(string runId, string itemKey, AcceptanceEvidenceRequest request, string user, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await using var db = await _factory.CreateDbContextAsync(ct);
            var run = await LoadRunAsync(db, runId, tracking: true, ct);
            if (run.Locked) throw new InvalidOperationException("交付检查单已锁定，不能追加证据");
            var record = await db.AcceptanceCaseRecords.FirstOrDefaultAsync(x => x.RunId == runId && x.CaseKey == itemKey, ct)
                ?? throw new KeyNotFoundException($"未找到检查项 {itemKey}");
            var kind = string.IsNullOrWhiteSpace(request.Kind) ? "note" : request.Kind.Trim().ToLowerInvariant();
            if (!AllowedEvidenceKinds.Contains(kind))
                throw new ArgumentException($"未知证据类型：{request.Kind}；支持 {string.Join("、", AllowedEvidenceKinds)}");
            if (run.Phase == AcceptanceCaseCatalog.PhaseSat && request.Simulated)
                throw new ArgumentException("现场验收不接受模拟值证据");
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var simulated = run.Environment == AcceptanceCaseCatalog.EnvironmentSimulation || request.Simulated;
            var sourceId = string.IsNullOrWhiteSpace(request.SourceRecordId) ? null : request.SourceRecordId.Trim();
            string fileName;
            string contentType;
            byte[] bytes;
            string summary;
            if (kind is "acceptance-report" or "write-test")
            {
                if (sourceId is null) throw new ArgumentException("引用验收报告或写入测试必须提供 sourceRecordId");
                if (kind == "acceptance-report")
                {
                    var stored = await _acceptance.GetStoredAsync(sourceId, ct) ?? throw new ArgumentException($"未找到验收报告 {sourceId}");
                    ValidateReportBinding(stored.Report, run.Phase, run.ConfigVersion, run.ConfigContentHash);
                    bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(stored.Report, Json));
                    fileName = $"acceptance-report-{SafeFile(sourceId, "json")}";
                    contentType = "application/json";
                    summary = string.IsNullOrWhiteSpace(request.Summary) ? $"自动验收报告 {sourceId}" : Clip(request.Summary, 1000);
                }
                else
                {
                    var write = await _acceptance.GetWriteTestAsync(sourceId, ct) ?? throw new ArgumentException($"未找到写入测试记录 {sourceId}");
                    if (!string.Equals(write.ConfigVersion, run.ConfigVersion, StringComparison.Ordinal)
                        || !string.Equals(write.ConfigContentHash, run.ConfigContentHash, StringComparison.Ordinal)
                        || !string.Equals(write.ProductVersion, run.ProductVersion, StringComparison.Ordinal))
                        throw new ArgumentException("写入测试版本与检查单绑定不一致");
                    bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(write, Json));
                    fileName = SafeFile(write.Id + ".json", "json");
                    contentType = "application/json";
                    summary = string.IsNullOrWhiteSpace(request.Summary) ? write.Message : Clip(request.Summary, 1000);
                    if (!string.IsNullOrWhiteSpace(write.AuthorizationId))
                    {
                        record.WriteTestId = write.Id;
                        record.Kind = DeliveryChecklistCatalog.NatureFieldTest;
                    }
                }
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(request.ContentBase64))
                {
                    try { bytes = Convert.FromBase64String(request.ContentBase64.Trim()); }
                    catch (FormatException) { throw new ArgumentException("证据内容不是有效 base64"); }
                }
                else if (!string.IsNullOrWhiteSpace(request.Summary))
                {
                    bytes = Encoding.UTF8.GetBytes(request.Summary.Trim());
                }
                else throw new ArgumentException("证据内容不能为空，请提供文件内容或摘要说明");
                if (bytes.Length == 0) throw new ArgumentException("证据内容不能为空");
                fileName = SafeFile(string.IsNullOrWhiteSpace(request.FileName) ? $"{kind}-{itemKey}-{now}.txt" : request.FileName, "bin");
                contentType = string.IsNullOrWhiteSpace(request.ContentType)
                    ? (kind is "note" or "log" or "measurement" ? "text/plain; charset=utf-8" : "application/octet-stream")
                    : Clip(request.ContentType, 100);
                summary = Clip(request.Summary ?? "", 1000);
            }
            if (bytes.Length > MaxEvidenceBytes) throw new ArgumentException($"单条证据不能超过 {MaxEvidenceBytes / 1024 / 1024}MB");
            db.AcceptanceCaseEvidence.Add(new AcceptanceCaseEvidence
            {
                RunId = runId, CaseId = record.Id, Kind = kind, FileName = fileName, ContentType = contentType,
                Sha256 = Sha256(bytes), SizeBytes = bytes.Length, Content = bytes, Simulated = simulated,
                Summary = summary, SourceRecordId = sourceId, RecordedBy = user, RecordedTs = now
            });
            run.UpdatedBy = user;
            run.UpdatedTs = now;
            await db.SaveChangesAsync(ct);
            return await ViewAsync(db, run, ct);
        }
        finally { _gate.Release(); }
    }

    public async Task<DeliveryChecklistRunView> AddSignoffAsync(string runId, AcceptanceSignoffCreateRequest request, string user, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await using var db = await _factory.CreateDbContextAsync(ct);
            var run = await LoadRunAsync(db, runId, tracking: true, ct);
            if (run.Locked) throw new InvalidOperationException("交付检查单已锁定，不能追加签认");
            var role = (request.SignerRole ?? "").Trim().ToLowerInvariant();
            if (role is not ("delivery" or "customer")) throw new ArgumentException("签认角色只能是 delivery 或 customer");
            if (string.IsNullOrWhiteSpace(request.SignerName) || string.IsNullOrWhiteSpace(request.SignerIdentity) || string.IsNullOrWhiteSpace(request.SignatureNote))
                throw new ArgumentException("签认人、独立身份和签认意见均不能为空");
            if (await db.AcceptanceSignoffs.AnyAsync(x => x.RunId == runId && x.SignerRole == role, ct))
                throw new InvalidOperationException("该签认角色已签认，不能重复签认");
            var identity = Clip(request.SignerIdentity, 200);
            var other = await db.AcceptanceSignoffs.AsNoTracking().FirstOrDefaultAsync(x => x.RunId == runId, ct);
            if (other is not null && string.Equals(other.SignerIdentity, identity, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("双签认必须由两名独立不同身份的人员签署");
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var signerName = Clip(request.SignerName, 100);
            var note = Clip(request.SignatureNote, 1000);
            db.AcceptanceSignoffs.Add(new AcceptanceSignoff
            {
                RunId = runId, SignerRole = role, SignerName = signerName, SignerIdentity = identity,
                SignatureNote = note, SignatureSha256 = Sha256($"{runId}|{role}|{signerName}|{identity}|{note}|{now}"),
                RecordedBy = user, SignedTs = now
            });
            run.UpdatedBy = user;
            run.UpdatedTs = now;
            await db.SaveChangesAsync(ct);
            return await ViewAsync(db, run, ct);
        }
        finally { _gate.Release(); }
    }

    public async Task<DeliveryChecklistRunView> UploadScanAsync(string runId, AcceptanceScanUploadRequest request, string user, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await using var db = await _factory.CreateDbContextAsync(ct);
            var run = await LoadRunAsync(db, runId, tracking: true, ct);
            if (run.Locked) throw new InvalidOperationException("交付检查单已锁定，不能替换扫描件");
            if (string.IsNullOrWhiteSpace(request.FileName) || string.IsNullOrWhiteSpace(request.ContentBase64))
                throw new ArgumentException("扫描件文件名和内容不能为空");
            var fileName = SafeFile(request.FileName, "bin");
            var contentType = (request.ContentType ?? "").Trim().ToLowerInvariant();
            if (contentType.Length == 0)
                contentType = Path.GetExtension(fileName).ToLowerInvariant() switch { ".pdf" => "application/pdf", ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", _ => "" };
            if (contentType == "image/jpg") contentType = "image/jpeg";
            if (!AllowedScanTypes.Contains(contentType)) throw new ArgumentException("扫描件仅支持 PDF、PNG 或 JPEG");
            byte[] bytes;
            try { bytes = Convert.FromBase64String(request.ContentBase64.Trim()); }
            catch (FormatException) { throw new ArgumentException("扫描件内容不是有效 base64"); }
            if (bytes.Length == 0) throw new ArgumentException("扫描件内容不能为空");
            if (bytes.Length > MaxScanBytes) throw new ArgumentException($"扫描件不能超过 {MaxScanBytes / 1024 / 1024}MB");
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            run.ScanFileName = fileName;
            run.ScanContentType = contentType;
            run.ScanSha256 = Sha256(bytes);
            run.ScanContent = bytes;
            run.ScanUploadedTs = now;
            run.ScanUploadedBy = user;
            run.UpdatedBy = user;
            run.UpdatedTs = now;
            await db.SaveChangesAsync(ct);
            return await ViewAsync(db, run, ct);
        }
        finally { _gate.Release(); }
    }

    public async Task<DeliveryChecklistRunView> LockAsync(string runId, string user, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await using var db = await _factory.CreateDbContextAsync(ct);
            var run = await LoadRunAsync(db, runId, tracking: true, ct);
            if (run.Locked) throw new InvalidOperationException("交付检查单已签收锁定");
            var view = await ViewAsync(db, run, ct);
            if (!view.Readiness.Ready) throw new InvalidOperationException("签收被阻止：" + string.Join("；", view.Readiness.Blockers));
            var records = await db.AcceptanceCaseRecords.AsNoTracking().Where(x => x.RunId == runId).ToListAsync(ct);
            var evidence = await db.AcceptanceCaseEvidence.AsNoTracking().Where(x => x.RunId == runId).ToListAsync(ct);
            var signoffs = await db.AcceptanceSignoffs.AsNoTracking().Where(x => x.RunId == runId).ToListAsync(ct);
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            run.Status = AcceptanceCaseService.StatusSigned;
            run.Locked = true;
            run.LockedTs = now;
            run.SignedTs = now;
            run.SignatureHash = SignatureHash(run, records, evidence, signoffs);
            run.UpdatedBy = user;
            run.UpdatedTs = now;
            await db.SaveChangesAsync(ct);
            return await ViewAsync(db, run, ct);
        }
        finally { _gate.Release(); }
    }

    public async Task<AcceptanceArchiveResult> BuildArchiveAsync(string runId, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var run = await LoadRunAsync(db, runId, tracking: false, ct);
        if (!run.Locked || run.Status != AcceptanceCaseService.StatusSigned)
            throw new InvalidOperationException("交付检查单完成双签认并锁定后才能导出归档");
        var view = await ViewAsync(db, run, ct);
        var records = await db.AcceptanceCaseRecords.AsNoTracking().Where(x => x.RunId == runId).ToListAsync(ct);
        var evidence = await db.AcceptanceCaseEvidence.AsNoTracking().Where(x => x.RunId == runId).OrderBy(x => x.Id).ToListAsync(ct);
        var signoffs = await db.AcceptanceSignoffs.AsNoTracking().Where(x => x.RunId == runId).OrderBy(x => x.Id).ToListAsync(ct);
        var entries = new List<(string Path, byte[] Bytes)>();
        void AddText(string path, string text) => entries.Add((path, Encoding.UTF8.GetBytes(text)));
        AddText("delivery-checklist.txt", view.PlainText);
        AddText("delivery-checklist.json", JsonSerializer.Serialize(new
        {
            templateVersion = DeliveryChecklistCatalog.Version,
            run = new { view.Id, view.Phase, view.Environment, view.ProductVersion, view.ConfigVersion, view.ConfigContentHash, view.PlanSha256, view.AcceptanceReportId, view.Status, view.Locked, view.SignatureHash, view.SignedTs },
            counts = view.Counts,
            items = view.Items
        }, PrettyJson));
        if (!string.IsNullOrWhiteSpace(run.AcceptanceReportId))
        {
            var stored = await _acceptance.GetStoredAsync(run.AcceptanceReportId, ct);
            if (stored is not null)
                AddText("support/acceptance-report.json", JsonSerializer.Serialize(stored.Report, PrettyJson));
        }
        AddText("support/items.json", JsonSerializer.Serialize(records.OrderBy(x => x.CaseKey, StringComparer.Ordinal), PrettyJson));
        AddText("support/evidence-index.json", JsonSerializer.Serialize(evidence.Select(x => new
        {
            x.Id, x.CaseId, x.Kind, x.FileName, x.ContentType, x.Sha256, x.SizeBytes, x.Simulated,
            x.Summary, x.SourceRecordId, x.RecordedBy, x.RecordedTs,
            file = x.Content is { Length: > 0 } ? $"support/evidence/files/{EvidencePath(x)}" : null
        }), PrettyJson));
        AddText("support/signoffs.json", JsonSerializer.Serialize(signoffs, PrettyJson));
        AddText("support/run.json", JsonSerializer.Serialize(new
        {
            view.Id, view.TemplateVersion, view.Phase, view.Environment, view.Status, view.Locked, view.Title, view.Note,
            view.ProductVersion, view.ConfigVersion, view.ConfigContentHash, view.PlanSha256, view.AcceptanceReportId,
            view.SignatureHash, view.SignedTs, view.LockedTs, view.ScanFileName, run.ScanSha256,
            view.CreatedBy, view.CreatedTs, view.Counts
        }, PrettyJson));
        foreach (var item in evidence.Where(x => x.Content is { Length: > 0 }))
            entries.Add(($"support/evidence/files/{EvidencePath(item)}", item.Content!));
        if (run.ScanContent is { Length: > 0 })
            entries.Add(($"support/scan/{SafeFile(run.ScanFileName ?? "signoff-scan", "bin")}", run.ScanContent));

        var generated = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var fileEntries = entries.OrderBy(x => x.Path, StringComparer.Ordinal).Select(x => new
        {
            path = x.Path, sha256 = Sha256(x.Bytes), sizeBytes = x.Bytes.LongLength
        }).ToList();
        var manifest = new
        {
            archiveType = "delivery-checklist",
            schemaVersion = 1,
            templateVersion = DeliveryChecklistCatalog.Version,
            generatedTs = generated,
            runId = run.Id,
            phase = run.Phase,
            environment = run.Environment,
            locked = run.Locked,
            status = run.Status,
            signatureHash = run.SignatureHash,
            counts = view.Counts,
            files = fileEntries
        };
        var manifestBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(manifest, PrettyJson));
        var manifestSha = Sha256(manifestBytes);
        var sums = new StringBuilder();
        foreach (var file in fileEntries) sums.Append(file.sha256).Append("  ").Append(file.path).Append('\n');
        sums.Append(manifestSha).Append("  manifest.json\n");

        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, bytes) in entries.OrderBy(x => x.Path, StringComparer.Ordinal))
                WriteZipEntry(archive, path, bytes);
            WriteZipEntry(archive, "manifest.json", manifestBytes);
            WriteZipEntry(archive, "manifest.sha256", Encoding.ASCII.GetBytes(manifestSha));
            WriteZipEntry(archive, "SHA256SUMS.txt", Encoding.UTF8.GetBytes(sums.ToString()));
        }
        var zip = buffer.ToArray();
        return new AcceptanceArchiveResult(zip, $"delivery-checklist-{run.Id}.zip", manifestSha, Sha256(zip));
    }

    private async Task ApplyAutomaticAsync(ConfigDbContext db, AcceptanceCaseRun run, IReadOnlyList<AcceptanceCaseRecord> records,
        ProjectAcceptanceStoredReport? stored, string user, long now, CancellationToken ct)
    {
        foreach (var record in records)
        {
            var definition = DeliveryChecklistCatalog.Find(record.CaseKey);
            if (definition is null || definition.Nature != DeliveryChecklistCatalog.NatureAutomatic) continue;
            var result = await EvaluateAutomaticAsync(db, run, definition, stored, ct);
            if (result is null) continue;
            record.Status = result.Status;
            record.Actual = Clip(result.Actual, 1000);
            record.Note = Clip(result.Note, 1000);
            record.Executor = AutoExecutor;
            record.ExecutedTs = now;
            var kind = result.SourceRecordId is not null && definition.Binding.StartsWith("acceptance:", StringComparison.Ordinal)
                ? "acceptance-report" : AutoEvidenceKind;
            var existing = await db.AcceptanceCaseEvidence.FirstOrDefaultAsync(x =>
                x.RunId == run.Id && x.CaseId == record.Id && x.Kind == kind, ct);
            var bytes = result.Content;
            if (existing is null)
            {
                db.AcceptanceCaseEvidence.Add(new AcceptanceCaseEvidence
                {
                    RunId = run.Id, CaseId = record.Id, Kind = kind, FileName = result.FileName, ContentType = "application/json",
                    Sha256 = Sha256(bytes), SizeBytes = bytes.Length, Content = bytes,
                    Simulated = run.Environment == AcceptanceCaseCatalog.EnvironmentSimulation, Summary = Clip(result.Summary, 1000),
                    SourceRecordId = result.SourceRecordId, RecordedBy = user, RecordedTs = now
                });
            }
            else
            {
                existing.FileName = result.FileName;
                existing.Sha256 = Sha256(bytes);
                existing.SizeBytes = bytes.Length;
                existing.Content = bytes;
                existing.Simulated = run.Environment == AcceptanceCaseCatalog.EnvironmentSimulation;
                existing.Summary = Clip(result.Summary, 1000);
                existing.SourceRecordId = result.SourceRecordId;
                existing.RecordedBy = user;
                existing.RecordedTs = now;
            }
        }
    }

    private async Task<AutoResult?> EvaluateAutomaticAsync(ConfigDbContext db, AcceptanceCaseRun run,
        DeliveryChecklistDefinition definition, ProjectAcceptanceStoredReport? stored, CancellationToken ct)
    {
        if (definition.Binding.StartsWith("acceptance:", StringComparison.Ordinal))
        {
            if (stored is null) return null;
            var keys = definition.Binding["acceptance:".Length..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var checks = stored.Report.Categories.SelectMany(x => x.Checks).Where(x => keys.Contains(x.RuleKey, StringComparer.OrdinalIgnoreCase)).ToList();
            if (checks.Count == 0) return new(AcceptanceCaseService.CaseNotExecuted, "关联报告未包含所需检查规则", $"规则：{string.Join(",", keys)}", Encoding.UTF8.GetBytes(JsonSerializer.Serialize(stored.Report, Json)), $"{run.AcceptanceReportId}-missing.json", "关联报告缺少规则", run.AcceptanceReportId);
            var statuses = checks.Select(x => x.Status).ToList();
            var status = statuses.Any(x => x is ProjectAcceptanceStatus.Fail or ProjectAcceptanceStatus.Warning) ? AcceptanceCaseService.CaseFail
                : statuses.Any(x => x == ProjectAcceptanceStatus.NotExecuted) ? AcceptanceCaseService.CaseNotExecuted
                : statuses.All(x => x == ProjectAcceptanceStatus.NotApplicable) ? AcceptanceCaseService.CaseNotApplicable
                : statuses.All(x => x is ProjectAcceptanceStatus.Pass or ProjectAcceptanceStatus.NotApplicable) ? AcceptanceCaseService.CasePass
                : AcceptanceCaseService.CaseNotExecuted;
            var actual = string.Join("；", checks.Select(x => $"{x.Name}：{x.Status}，{x.Summary}"));
            var note = status == AcceptanceCaseService.CaseNotApplicable ? "关联报告判定该规则不适用" : $"绑定验收报告 {run.AcceptanceReportId}";
            return new(status, actual, note, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(stored.Report, Json)), $"acceptance-report-{SafeFile(run.AcceptanceReportId!, "json")}", actual, run.AcceptanceReportId);
        }

        if (definition.Binding == "config")
        {
            var ok = run.ConfigVersion != "未建立" && !string.IsNullOrWhiteSpace(run.ConfigContentHash);
            var payload = new { productVersion = run.ProductVersion, configVersion = run.ConfigVersion, configContentHash = run.ConfigContentHash };
            return new(ok ? AcceptanceCaseService.CasePass : AcceptanceCaseService.CaseNotExecuted,
                ok ? $"软件版本 {run.ProductVersion}；配置版本 {run.ConfigVersion}；内容摘要 {run.ConfigContentHash}" : "尚未建立配置版本",
                "来自检查单创建时固定版本", JsonSerializer.SerializeToUtf8Bytes(payload, PrettyJson), "config-version.json", "配置版本摘要", null);
        }

        if (definition.Binding == "gateway")
        {
            var gateways = await db.Gateways.AsNoTracking().Where(x => x.Enabled).OrderBy(x => x.Id).ToListAsync(ct);
            var payload = gateways.Select(x => new { x.Id, x.Name, x.AgentVersion, x.AppliedRevision, x.LastSeenTs, x.PendingBatches }).ToList();
            var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, PrettyJson);
            if (gateways.Count == 0)
                return new(AcceptanceCaseService.CaseNotApplicable, "项目未配置已启用的采集网关", "未部署网关，记录不适用原因", bytes, "gateway-versions.json", "无已启用网关", null);
            var missing = gateways.Where(x => string.IsNullOrWhiteSpace(x.AgentVersion)).ToList();
            if (missing.Count > 0)
                return new(AcceptanceCaseService.CaseFail, $"网关未上报版本：{string.Join("、", missing.Select(x => x.Name))}", "请确认网关在线并完成握手", bytes, "gateway-versions.json", "网关版本缺失", null);
            return new(AcceptanceCaseService.CasePass, string.Join("；", gateways.Select(x => $"{x.Name} {x.AgentVersion}（修订 {x.AppliedRevision ?? "未上报"}）")), "来自网关会话上报", bytes, "gateway-versions.json", "网关版本清单", null);
        }

        if (definition.Binding == "driver")
        {
            var protocols = await db.Devices.AsNoTracking().Where(x => x.Enabled).Select(x => x.Protocol).Distinct().ToListAsync(ct);
            var registrations = (_drivers as DeviceDriverFactory)?.Snapshot().Drivers ?? [];
            var rows = protocols.OrderBy(x => x).Select(protocol =>
            {
                var registration = registrations.FirstOrDefault(x => x.Protocol == protocol);
                var available = _driverAvailability?.IsDriverAvailable(protocol) ?? registration is not null || DeviceDriverFactory.BuiltInProtocols.Contains(protocol);
                return new
                {
                    protocol = protocol.ToString(), available,
                    driverName = registration?.Name ?? "内置驱动",
                    version = registration?.Version ?? typeof(DeviceDriverFactory).Assembly.GetName().Version?.ToString() ?? "unknown",
                    source = registration is null ? "builtin" : registration.IsPlugin ? "plugin" : "builtin"
                };
            }).ToList();
            var bytes = JsonSerializer.SerializeToUtf8Bytes(rows, PrettyJson);
            if (rows.Count == 0) return new(AcceptanceCaseService.CaseNotApplicable, "项目没有已启用设备", "无设备使用驱动", bytes, "driver-versions.json", "无启用设备", null);
            var unavailable = rows.Where(x => !x.available).Select(x => x.protocol).ToList();
            return unavailable.Count > 0
                ? new(AcceptanceCaseService.CaseFail, $"驱动未安装：{string.Join("、", unavailable)}", "请安装对应驱动插件", bytes, "driver-versions.json", "驱动缺失", null)
                : new(AcceptanceCaseService.CasePass, string.Join("；", rows.Select(x => $"{x.protocol} {x.driverName} {x.version}（{x.source}）")), "来自当前驱动工厂", bytes, "driver-versions.json", "驱动版本清单", null);
        }

        if (definition.Binding == "certificate")
        {
            var certs = new List<Scada.Server.Health.CertificatePublicInfo>();
            try { if (_reportSigner?.TryGetExistingPublicInfo() is { } reportCert) certs.Add(reportCert); } catch { /* 证书损坏由状态失败表达 */ }
            try { if (_tcp?.TryGetTlsPublicInfo() is { } tlsCert) certs.Add(tlsCert); } catch { /* 证书损坏由状态失败表达 */ }
            var now = DateTime.UtcNow;
            var rows = certs.Select(x => new { role = x.Role, subject = x.Subject, thumbprint = x.Thumbprint, notAfter = x.NotAfter, expired = x.NotAfter <= now }).ToList();
            var bytes = JsonSerializer.SerializeToUtf8Bytes(rows, PrettyJson);
            if (rows.Count == 0)
                return new(AcceptanceCaseService.CaseNotApplicable, "未配置报表签名证书或对外 TCP TLS 证书", "当前部署未使用证书；如需启用请先配置后重新创建检查单", bytes, "certificate-status.json", "无已配置证书", null);
            var expired = rows.Where(x => x.expired).ToList();
            return expired.Count > 0
                ? new(AcceptanceCaseService.CaseFail, $"证书已过期：{string.Join("、", expired.Select(x => $"{x.role} {x.subject}"))}", "请更换证书", bytes, "certificate-status.json", "证书过期", null)
                : new(AcceptanceCaseService.CasePass, string.Join("；", rows.Select(x => $"{x.role} {x.subject}，有效期至 {x.notAfter:yyyy-MM-dd}，指纹 {x.thumbprint[..Math.Min(16, x.thumbprint.Length)]}…")), "来自证书公开信息", bytes, "certificate-status.json", "证书有效", null);
        }

        if (definition.Binding == "license")
        {
            var snapshot = _license?.Current;
            if (snapshot is null) return new(AcceptanceCaseService.CaseNotExecuted, "授权服务尚未产生状态快照", "等待授权后台服务启动后刷新", JsonSerializer.SerializeToUtf8Bytes(new { available = false }, PrettyJson), "license-status.json", "授权状态不可用", null);
            var payload = new { status = snapshot.Status.ToString(), snapshot.Message, snapshot.LicenseId, snapshot.Customer, snapshot.ExpiresAt, snapshot.DaysRemaining, snapshot.Blocked };
            var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, PrettyJson);
            return new(snapshot.Blocked ? AcceptanceCaseService.CaseFail : AcceptanceCaseService.CasePass,
                $"授权状态 {snapshot.Status}，{snapshot.Message}，到期时间 {(snapshot.ExpiresAt?.ToString("yyyy-MM-dd") ?? "—")}",
                snapshot.Status == Scada.Core.Licensing.LicenseStatus.ExpiringSoon ? "授权临期，交付前应完成续期" : "来自授权服务当前快照",
                bytes, "license-status.json", "授权状态快照", null);
        }

        return null;
    }

    private async Task<DeliveryChecklistRunView> ViewAsync(ConfigDbContext db, AcceptanceCaseRun run, CancellationToken ct)
    {
        var records = await db.AcceptanceCaseRecords.AsNoTracking().Where(x => x.RunId == run.Id).ToListAsync(ct);
        var evidence = await db.AcceptanceCaseEvidence.AsNoTracking().Where(x => x.RunId == run.Id).OrderBy(x => x.Id).ToListAsync(ct);
        var signoffs = await db.AcceptanceSignoffs.AsNoTracking().Where(x => x.RunId == run.Id).OrderBy(x => x.Id).ToListAsync(ct);
        var keyById = records.ToDictionary(x => x.Id, x => x.CaseKey);
        var items = records.OrderBy(x => DeliveryChecklistCatalog.Find(x.CaseKey)?.Sequence ?? x.Id).Select(record =>
        {
            var definition = DeliveryChecklistCatalog.Find(record.CaseKey)!;
            var itemEvidence = evidence.Where(x => x.CaseId == record.Id).OrderBy(x => x.Id).Select(x => new AcceptanceEvidenceView(
                x.Id, x.RunId, x.CaseId, keyById.GetValueOrDefault(x.CaseId ?? 0), x.Kind, x.FileName, x.ContentType,
                x.Sha256, x.SizeBytes, x.Content is { Length: > 0 }, x.Simulated, x.Summary, x.SourceRecordId,
                x.RecordedBy, x.RecordedTs)).ToList();
            return new DeliveryChecklistItemView(record.Id, record.CaseKey, definition.Sequence, definition.Category,
                definition.Title, definition.Method, definition.Expected, definition.Nature, definition.Binding,
                definition.Required, definition.EvidenceHint, definition.CommandHint, record.Status, record.Actual,
                record.Note, record.Executor, record.ExecutedTs, itemEvidence.Count, itemEvidence);
        }).ToList();
        var (configVersion, configHash) = await CurrentConfigAsync(db, ct);
        var readiness = Readiness(run, records, evidence, signoffs, configVersion, configHash);
        var counts = new DeliveryChecklistCountsView(records.Count,
            records.Count(x => x.Status == AcceptanceCaseService.CasePass),
            records.Count(x => x.Status == AcceptanceCaseService.CaseFail),
            records.Count(x => x.Status == AcceptanceCaseService.CaseNotExecuted),
            records.Count(x => x.Status == AcceptanceCaseService.CaseNotApplicable),
            evidence.Count, signoffs.Count);
        var signoffViews = signoffs.Select(x => new AcceptanceSignoffView(x.Id, x.RunId, x.SignerRole, x.SignerName,
            x.SignerIdentity, x.SignatureNote, x.SignatureSha256, x.RecordedBy, x.SignedTs)).ToList();
        var plain = BuildPlainText(run, items, counts, signoffViews, readiness);
        return new DeliveryChecklistRunView(run.Id, DeliveryChecklistCatalog.Version, run.Phase, run.Environment,
            run.Status, run.Locked, run.Title, run.Note, run.ProductVersion, run.ConfigVersion,
            run.ConfigContentHash, run.PlanSha256, run.AcceptanceReportId, run.CreatedBy, run.CreatedTs,
            run.UpdatedBy, run.UpdatedTs, run.SignedTs, run.SignatureHash, run.LockedTs, run.ScanFileName,
            run.ScanContent is { Length: > 0 }, readiness, counts, items, signoffViews, plain);
    }

    private static AcceptanceRunReadinessView Readiness(AcceptanceCaseRun run, IReadOnlyList<AcceptanceCaseRecord> records,
        IReadOnlyList<AcceptanceCaseEvidence> evidence, IReadOnlyList<AcceptanceSignoff> signoffs,
        string currentConfigVersion, string currentConfigHash)
    {
        var blockers = new List<string>();
        if (!string.Equals(run.ProductVersion, ProductVersion.Current, StringComparison.Ordinal))
            blockers.Add($"软件版本已变化：当前 {ProductVersion.Current}，检查单绑定 {run.ProductVersion}");
        if (!string.Equals(run.ConfigVersion, currentConfigVersion, StringComparison.Ordinal)
            || !string.Equals(run.ConfigContentHash, currentConfigHash, StringComparison.Ordinal))
            blockers.Add("配置版本已变化，请基于当前版本新建交付检查单");
        foreach (var item in records.OrderBy(x => x.CaseKey, StringComparer.Ordinal))
        {
            var itemEvidence = evidence.Where(x => x.CaseId == item.Id).ToList();
            switch (item.Status)
            {
                case AcceptanceCaseService.CasePass:
                    if (itemEvidence.Count == 0) blockers.Add($"{item.CaseKey} {item.Title}：缺少证据");
                    if (string.IsNullOrWhiteSpace(item.Actual)) blockers.Add($"{item.CaseKey} {item.Title}：缺少实际结果");
                    if (string.IsNullOrWhiteSpace(item.Executor) || item.ExecutedTs is null) blockers.Add($"{item.CaseKey} {item.Title}：缺少操作者或时间");
                    if (run.Phase == AcceptanceCaseCatalog.PhaseSat && itemEvidence.Any(x => x.Simulated))
                        blockers.Add($"{item.CaseKey} {item.Title}：SAT 不允许模拟证据");
                    break;
                case AcceptanceCaseService.CaseNotApplicable:
                    if (string.IsNullOrWhiteSpace(item.Note)) blockers.Add($"{item.CaseKey} {item.Title}：不适用缺少原因");
                    break;
                case AcceptanceCaseService.CaseFail:
                    blockers.Add($"{item.CaseKey} {item.Title}：未通过");
                    break;
                case AcceptanceCaseService.CaseNotExecuted:
                    blockers.Add($"{item.CaseKey} {item.Title}：尚未执行");
                    break;
                default:
                    blockers.Add($"{item.CaseKey} {item.Title}：未知状态 {item.Status}");
                    break;
            }
        }
        var delivery = signoffs.FirstOrDefault(x => x.SignerRole == "delivery");
        var customer = signoffs.FirstOrDefault(x => x.SignerRole == "customer");
        if (delivery is null) blockers.Add("缺少交付方（delivery）签认");
        if (customer is null) blockers.Add("缺少客户方（customer）签认");
        if (delivery is not null && customer is not null && string.Equals(delivery.SignerIdentity, customer.SignerIdentity, StringComparison.OrdinalIgnoreCase))
            blockers.Add("双签认必须由两名独立不同身份的人员签署");
        if (run.ScanContent is not { Length: > 0 } || string.IsNullOrWhiteSpace(run.ScanSha256))
            blockers.Add("缺少纸质签认扫描件");
        return new AcceptanceRunReadinessView(blockers.Count == 0, blockers);
    }

    private static string BuildPlainText(AcceptanceCaseRun run, IReadOnlyList<DeliveryChecklistItemView> items,
        DeliveryChecklistCountsView counts, IReadOnlyList<AcceptanceSignoffView> signoffs, AcceptanceRunReadinessView readiness)
    {
        static string Time(long? ts) => ts is null ? "—" : DateTimeOffset.FromUnixTimeMilliseconds(ts.Value).ToString("yyyy-MM-dd HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        static string Result(string status) => status switch
        {
            AcceptanceCaseService.CasePass => "通过",
            AcceptanceCaseService.CaseFail => "不通过",
            AcceptanceCaseService.CaseNotApplicable => "不适用",
            _ => "未执行"
        };
        var sb = new StringBuilder();
        sb.AppendLine($"交付检查单 {run.Id}");
        sb.AppendLine($"模板版本：{DeliveryChecklistCatalog.Version}");
        sb.AppendLine($"阶段：{AcceptanceCaseCatalog.PhaseLabel(run.Phase)}；环境：{run.Environment}");
        sb.AppendLine($"软件版本：{run.ProductVersion}；配置版本：{run.ConfigVersion}");
        sb.AppendLine($"配置内容摘要：{run.ConfigContentHash}");
        sb.AppendLine($"关联自动验收报告：{run.AcceptanceReportId ?? "—"}");
        sb.AppendLine($"统计：共 {counts.Total} 项，通过 {counts.Passed}，不通过 {counts.Failed}，未执行 {counts.NotExecuted}，不适用 {counts.NotApplicable}，证据 {counts.Evidence} 份");
        sb.AppendLine($"签收条件：{(readiness.Ready ? "满足" : "未满足")}");
        sb.AppendLine();
        foreach (var item in items)
        {
            sb.AppendLine($"[{item.Key}] {item.Title}");
            sb.AppendLine($"检查项：{item.Title}");
            sb.AppendLine($"检查方法：{item.Method}");
            sb.AppendLine($"预期结果：{item.Expected}");
            sb.AppendLine($"实际结果：{(string.IsNullOrWhiteSpace(item.Actual) ? "—" : item.Actual)}");
            sb.AppendLine($"证据文件：{(item.Evidence.Count == 0 ? "—" : string.Join("；", item.Evidence.Select(e => $"{e.FileName}（SHA-256 {e.Sha256}）")))}");
            sb.AppendLine($"操作者：{item.Operator ?? "—"}");
            sb.AppendLine($"时间：{Time(item.ExecutedTs)}");
            sb.AppendLine($"是否通过：{Result(item.Status)}");
            if (!string.IsNullOrWhiteSpace(item.Note)) sb.AppendLine($"备注：{item.Note}");
            sb.AppendLine();
        }
        sb.AppendLine("双签认：");
        foreach (var signoff in signoffs)
            sb.AppendLine($"- {(signoff.SignerRole == "delivery" ? "交付方" : "客户方")}：{signoff.SignerName}（{signoff.SignerIdentity}） {Time(signoff.SignedTs)} {signoff.SignatureNote}");
        sb.AppendLine($"运行签名摘要：{run.SignatureHash ?? "（未锁定）"}");
        return sb.ToString();
    }

    private async Task<(string Version, string Hash)> CurrentConfigAsync(ConfigDbContext db, CancellationToken ct)
    {
        var latest = await db.ConfigVersions.AsNoTracking().OrderByDescending(x => x.Id)
            .Select(x => new { x.Id, x.ContentSha256 }).FirstOrDefaultAsync(ct);
        return latest is null ? ("未建立", "") : ($"v{latest.Id}", latest.ContentSha256 ?? "");
    }

    private static void ValidateReportBinding(ProjectAcceptanceReport report, string phase, string configVersion, string configHash)
    {
        var reportPhase = string.Equals(report.Phase, "sat", StringComparison.OrdinalIgnoreCase) ? "sat" : "fat";
        if (!string.Equals(reportPhase, phase, StringComparison.Ordinal))
            throw new ArgumentException("验收报告阶段与交付检查单阶段不一致：FAT 与 SAT 不可互相填用");
        if (!string.Equals(report.ProductVersion, ProductVersion.Current, StringComparison.Ordinal)
            || !string.Equals(report.ConfigVersion, configVersion, StringComparison.Ordinal)
            || !string.Equals(report.ConfigContentHash, configHash, StringComparison.Ordinal))
            throw new ArgumentException("验收报告绑定的软件或配置版本与当前版本不一致，请重新执行自动验收");
    }

    private static async Task<AcceptanceCaseRun> LoadRunAsync(ConfigDbContext db, string id, bool tracking, CancellationToken ct)
    {
        if (!id.StartsWith(IdPrefix, StringComparison.OrdinalIgnoreCase))
            throw new KeyNotFoundException($"交付检查单 {id} 不存在（仅接受 {IdPrefix} 编号）");
        var query = tracking ? db.AcceptanceCaseRuns : db.AcceptanceCaseRuns.AsNoTracking();
        return await query.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new KeyNotFoundException($"交付检查单 {id} 不存在");
    }

    private static string SignatureHash(AcceptanceCaseRun run, IReadOnlyList<AcceptanceCaseRecord> records,
        IReadOnlyList<AcceptanceCaseEvidence> evidence, IReadOnlyList<AcceptanceSignoff> signoffs)
    {
        var payload = JsonSerializer.Serialize(new
        {
            run = new { run.Id, run.Phase, run.Environment, run.Title, run.Note, run.ProductVersion, run.ConfigVersion, run.ConfigContentHash, run.PlanSha256, run.AcceptanceReportId, scanSha256 = run.ScanSha256 },
            items = records.OrderBy(x => x.CaseKey, StringComparer.Ordinal).Select(x => new { x.CaseKey, x.Category, x.Title, x.Description, x.Expected, x.Kind, x.Status, x.Actual, x.Note, x.Executor, x.ExecutedTs }),
            evidence = evidence.OrderBy(x => x.Id).Select(x => new { x.CaseId, x.Kind, x.FileName, x.Sha256, x.SizeBytes, x.Simulated, x.SourceRecordId, x.RecordedBy, x.RecordedTs }),
            signoffs = signoffs.OrderBy(x => x.Id).Select(x => new { x.SignerRole, x.SignerName, x.SignerIdentity, x.SignatureNote, x.SignatureSha256, x.SignedTs })
        }, Json);
        return Sha256(payload);
    }

    private sealed record AutoResult(string Status, string Actual, string Note, byte[] Content, string FileName,
        string Summary, string? SourceRecordId);

    private static string EvidencePath(AcceptanceCaseEvidence item)
    {
        var name = SafeFile(item.FileName, "bin");
        return $"{item.Id:D6}-{name}";
    }

    private static void WriteZipEntry(ZipArchive archive, string path, byte[] bytes)
    {
        var entry = archive.CreateEntry(path, CompressionLevel.Optimal);
        using var stream = entry.Open();
        stream.Write(bytes, 0, bytes.Length);
    }

    private static string SafeFile(string value, string fallbackExtension)
    {
        var name = Path.GetFileName(value.Trim());
        foreach (var ch in Path.GetInvalidFileNameChars()) name = name.Replace(ch, '_');
        if (name.Length == 0) name = "file." + fallbackExtension;
        return name.Length <= 160 ? name : name[..150] + "." + fallbackExtension;
    }

    private static string Clip(string value, int max) => value.Length <= max ? value : value[..max];
    private static string Sha256(string text) => Sha256(Encoding.UTF8.GetBytes(text));
    private static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}
