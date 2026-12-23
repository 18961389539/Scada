using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data;
using Scada.Server.Projects;

namespace Scada.Server.Localization;

public sealed record ProjectLocalizationImportItem(string? TextId, string? SourceText, string? Translation);

public sealed record ProjectLocalizationImportRequest(
    string? Locale, string? FileName, string? FileBase64, IReadOnlyList<ProjectLocalizationImportItem>? Rows,
    string? Note, JsonElement? Package = null);

public sealed record ProjectLocalizationImportRow(
    int RowNumber, string TextId, string Section, string SectionLabel, string ObjectKey, string FieldPath,
    string SourceText, string Translation, bool Critical, bool Translated, bool Reviewed,
    string Status, bool Flagged, IReadOnlyList<string> Issues);

public sealed record ProjectLocalizationImportPreview(
    int? DraftVersionId, string Locale, int TotalRows, int CatalogTotal, int MissingFromImport,
    int ValidRows, int FlaggedRows, int Untranslated, int Critical, int CriticalUnreviewed,
    IReadOnlyList<ProjectLocalizationImportRow> Rows, IReadOnlyList<string> Errors, bool Ready);

public sealed record ProjectLocalizationVersionSummary(
    int Total, int Translated, int Untranslated, int Critical, int CriticalUnreviewed, int Flagged);

public sealed record ProjectLocalizationVersionView(
    int Id, string Locale, int Version, string Status, string Source, string CatalogSha256, string ContentSha256,
    ProjectLocalizationVersionSummary Summary, string Note, string CreatedBy, long CreatedTs,
    string? PublishedBy, long? PublishedTs, IReadOnlyList<string> ReviewedTextIds);

public sealed record ProjectLocalizationPublishRequest(IReadOnlyList<string>? ReviewedTextIds, string? Note, JsonElement? Package = null);

public sealed record ProjectLocalizationRuntimeEntry(
    string TextId, string Section, string SectionLabel, string ObjectKey, string FieldPath,
    string SourceText, string? Translation, string EffectiveText, bool FallbackToSource, bool Critical);

public sealed record ProjectLocalizationRuntimeView(
    string Locale, int? ActiveVersionId, int? Version, string? ContentSha256, string? PublishedBy, long? PublishedTs,
    int Total, int Translated, int FallbackToSource, IReadOnlyList<ProjectLocalizationRuntimeEntry> Entries);

public sealed record ProjectLocalizationExcelFile(byte[] Bytes, string FileName, string CatalogSha256, string Locale);

/// <summary>
/// 多语言文本资源服务（B3-08）：固定文本目录、Excel 导出文本单元格、导入校验（重复键/失效键/占位符/源文变化/公式型译文）、
/// 预览草稿、关键报警人工审核后发布，以及按语言独立的资源版本指针与回退。译文为空时回退源文。
/// </summary>
public sealed class ProjectLocalizationService(
    IDbContextFactory<ConfigDbContext> factory,
    IDbContextFactory<RuntimeDbContext> runtimeFactory,
    ProjectService projects)
{
    private static readonly Regex LocalePattern = new(@"^[A-Za-z]{2,3}(-[A-Za-z0-9]{2,8})*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly string[] ExportHeaders =
        ["TextId", "Section", "SectionLabel", "ObjectKey", "FieldPath", "SourceText", "Translation", "Critical", "Note"];

    public static string NormalizeLocale(string? locale)
    {
        var text = (locale ?? "").Trim();
        if (text.Length == 0) return "en-US";
        if (text.Length > 16 || !LocalePattern.IsMatch(text) || text is "zh-CN")
            throw new ProjectException("语言代码无效：请使用如 en-US 的目标语言代码（源语言为 zh-CN）");
        return text;
    }

    public async Task<ProjectTextCatalogResult> BuildCatalogAsync(JsonElement? package, string userName, CancellationToken ct)
    {
        if (package is { ValueKind: JsonValueKind.Object } raw)
        {
            ProjectPackage parsed;
            try { parsed = ProjectFormat.Parse(raw.GetRawText()); }
            catch (ProjectException ex) { throw new ProjectException(ex.Message); }
            catch (JsonException) { throw new ProjectException("工程包格式无效，无法提取文本目录"); }
            return ProjectTextCatalog.Build(parsed);
        }
        var current = await projects.ExportAsync(null, string.IsNullOrWhiteSpace(userName) ? "unknown" : userName, ct);
        return ProjectTextCatalog.Build(current);
    }

    public async Task<ProjectLocalizationExcelFile> ExportXlsxAsync(
        string? localeText, JsonElement? package, string userName, CancellationToken ct)
    {
        var locale = NormalizeLocale(localeText);
        var catalog = await BuildCatalogAsync(package, userName, ct);
        await using var db = await factory.CreateDbContextAsync(ct);
        var active = await LoadActiveEntriesAsync(db, locale, ct);
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Translations");
        for (var i = 0; i < ExportHeaders.Length; i++)
        {
            var cell = sheet.Cell(1, i + 1);
            SetText(cell, ExportHeaders[i]);
            cell.Style.Font.Bold = true;
        }
        sheet.SheetView.FreezeRows(1);
        var row = 2;
        foreach (var entry in catalog.Entries)
        {
            active.TryGetValue(entry.TextId, out var translation);
            SetText(sheet.Cell(row, 1), entry.TextId);
            SetText(sheet.Cell(row, 2), entry.Section);
            SetText(sheet.Cell(row, 3), entry.SectionLabel);
            SetText(sheet.Cell(row, 4), entry.ObjectKey);
            SetText(sheet.Cell(row, 5), entry.FieldPath);
            SetText(sheet.Cell(row, 6), entry.SourceText);
            SetText(sheet.Cell(row, 7), translation ?? "");
            SetText(sheet.Cell(row, 8), entry.Critical ? "true" : "false");
            SetText(sheet.Cell(row, 9), "");
            row++;
        }
        sheet.Columns().AdjustToContents();
        for (var i = 1; i <= ExportHeaders.Length; i++)
            if (sheet.Column(i).Width > 48) sheet.Column(i).Width = 48;
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
        return new ProjectLocalizationExcelFile(stream.ToArray(), $"project-texts-{locale}-{stamp}.xlsx", catalog.CatalogSha256, locale);
    }

    public async Task<ProjectLocalizationImportPreview> PreviewImportAsync(
        ProjectLocalizationImportRequest request, string userName, CancellationToken ct)
    {
        var locale = NormalizeLocale(request.Locale);
        var catalog = await BuildCatalogAsync(request.Package, userName, ct);
        var parsedRows = ParseImportRows(request);
        var byId = catalog.Entries.ToDictionary(x => x.TextId, StringComparer.Ordinal);
        var duplicateCounts = parsedRows.Where(x => !string.IsNullOrWhiteSpace(x.TextId))
            .GroupBy(x => x.TextId!, StringComparer.Ordinal).Where(g => g.Count() > 1)
            .Select(g => g.Key).ToHashSet(StringComparer.Ordinal);

        var rows = new List<ProjectLocalizationImportRow>();
        var errors = new List<string>();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var input in parsedRows)
        {
            var textId = (input.TextId ?? "").Trim();
            var translation = input.Translation ?? "";
            var issues = new List<string>();
            if (textId.Length == 0)
            {
                issues.Add("missing-key");
            }
            else if (duplicateCounts.Contains(textId))
            {
                issues.Add("duplicate-key");
            }
            else if (!seenIds.Add(textId))
            {
                issues.Add("duplicate-key");
            }
            byId.TryGetValue(textId, out var entry);
            if (textId.Length > 0 && entry is null)
                issues.Add("stale-key");
            if (input.CellFormula)
                issues.Add("formula");
            if (entry is not null)
            {
                if (input.SourceText is not null && !string.Equals(input.SourceText, entry.SourceText, StringComparison.Ordinal))
                    issues.Add("source-changed");
                if (!string.IsNullOrWhiteSpace(translation))
                {
                    if (ProjectTextCatalog.IsFormulaLike(translation))
                        issues.Add("formula");
                    var sourcePlaceholders = ProjectTextCatalog.Placeholders(entry.SourceText);
                    var targetPlaceholders = ProjectTextCatalog.Placeholders(translation);
                    if (!sourcePlaceholders.SequenceEqual(targetPlaceholders, StringComparer.Ordinal))
                        issues.Add("placeholder-mismatch");
                }
            }
            var translated = !string.IsNullOrWhiteSpace(translation);
            var flagged = issues.Count > 0;
            var status = flagged ? "invalid" : translated ? (entry?.Critical == true ? "needs-review" : "ready") : "untranslated";
            var row = new ProjectLocalizationImportRow(
                input.RowNumber, textId, entry?.Section ?? input.Section ?? "", entry?.SectionLabel ?? "",
                entry?.ObjectKey ?? input.ObjectKey ?? "", entry?.FieldPath ?? input.FieldPath ?? "",
                entry?.SourceText ?? input.SourceText ?? "", translation,
                entry?.Critical ?? false, translated, false, status, flagged, issues);
            rows.Add(row);
            if (flagged)
                errors.Add($"第 {row.RowNumber} 行（{textId}）：{string.Join("、", issues.Select(IssueLabel))}");
        }

        var importedIds = rows.Where(x => !string.IsNullOrWhiteSpace(x.TextId)).Select(x => x.TextId).ToHashSet(StringComparer.Ordinal);
        var missing = catalog.Entries.Count(x => !importedIds.Contains(x.TextId));
        var flaggedRows = rows.Count(x => x.Flagged);
        var ready = flaggedRows == 0 && rows.Count > 0;
        int? draftVersionId = null;
        if (ready)
        {
            var translations = rows.GroupBy(x => x.TextId, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Last().Translation, StringComparer.Ordinal);
            var entries = catalog.Entries.Select(entry =>
            {
                translations.TryGetValue(entry.TextId, out var translation);
                return new ProjectTextResourceEntry(entry.TextId, entry.Section, entry.ObjectKey, entry.FieldPath,
                    entry.SourceText, translation ?? "", entry.Critical, false);
            }).ToList();
            await using var db = await factory.CreateDbContextAsync(ct);
            var nextVersion = await db.ProjectTextResourceVersions.AsNoTracking()
                .Where(x => x.Locale == locale).MaxAsync(x => (int?)x.Version, ct) ?? 0;
            var summary = Summarize(entries);
            var entity = new ProjectTextResourceVersion
            {
                Locale = locale,
                Version = nextVersion + 1,
                Status = "draft",
                Source = string.IsNullOrWhiteSpace(request.FileBase64) ? "manual" : "excel",
                CatalogSha256 = catalog.CatalogSha256,
                EntriesJson = JsonSerializer.Serialize(entries, ProjectFormat.Json),
                SummaryJson = JsonSerializer.Serialize(summary, ProjectFormat.Json),
                ContentSha256 = ContentHash(entries),
                ReviewedTextIdsJson = "[]",
                Note = CleanNote(request.Note),
                CreatedBy = string.IsNullOrWhiteSpace(userName) ? "unknown" : userName,
                CreatedTs = ScadaTime.NowMs()
            };
            db.ProjectTextResourceVersions.Add(entity);
            await db.SaveChangesAsync(ct);
            draftVersionId = entity.Id;
        }

        return new ProjectLocalizationImportPreview(
            draftVersionId, locale, rows.Count, catalog.Entries.Count, missing,
            rows.Count(x => !x.Flagged), flaggedRows,
            rows.Count(x => !x.Translated && !x.Flagged),
            rows.Count(x => x.Critical), rows.Count(x => x.Critical && x.Translated && !x.Flagged),
            rows, errors, ready);
    }

    public async Task<List<ProjectLocalizationVersionView>> ListVersionsAsync(string? locale, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var query = db.ProjectTextResourceVersions.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(locale))
        {
            var cleaned = NormalizeLocale(locale);
            query = query.Where(x => x.Locale == cleaned);
        }
        var rows = await query.OrderByDescending(x => x.Id).Take(100).ToListAsync(ct);
        return rows.Select(ToView).ToList();
    }

    public async Task<ProjectLocalizationVersionView> PublishAsync(
        int versionId, ProjectLocalizationPublishRequest request, string userName, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var version = await db.ProjectTextResourceVersions.FirstOrDefaultAsync(x => x.Id == versionId, ct)
            ?? throw new ProjectException("文本资源版本不存在", 404);
        if (version.Status != "draft")
            throw new ProjectException("该文本资源版本已发布或已回退，不能重复发布", 409);
        var catalog = await BuildCatalogAsync(request.Package, userName, ct);
        if (!string.Equals(catalog.CatalogSha256, version.CatalogSha256, StringComparison.Ordinal))
            throw new ProjectException("工程文本目录已变化，请重新导出并预览后再发布", 409);
        var entries = DeserializeEntries(version.EntriesJson);
        var reviewed = (request.ReviewedTextIds ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim())
            .ToHashSet(StringComparer.Ordinal);
        var unreviewed = entries.Where(x => x.Critical && !string.IsNullOrWhiteSpace(x.Translation) && !reviewed.Contains(x.TextId)).ToList();
        if (unreviewed.Count > 0)
            throw new ProjectException($"关键报警译文须逐条人工审核后发布：还有 {unreviewed.Count} 条未审核（{string.Join("、", unreviewed.Take(5).Select(x => x.TextId))}）");
        var finalEntries = entries.Select(x => x.Critical && reviewed.Contains(x.TextId) ? x with { Reviewed = true } : x).ToList();
        var now = ScadaTime.NowMs();
        var operatorName = string.IsNullOrWhiteSpace(userName) ? "unknown" : userName;
        version.EntriesJson = JsonSerializer.Serialize(finalEntries, ProjectFormat.Json);
        version.ReviewedTextIdsJson = JsonSerializer.Serialize(finalEntries.Where(x => x.Critical && x.Reviewed).Select(x => x.TextId).ToList(), ProjectFormat.Json);
        version.SummaryJson = JsonSerializer.Serialize(Summarize(finalEntries), ProjectFormat.Json);
        version.ContentSha256 = ContentHash(finalEntries);
        version.Status = "published";
        version.PublishedBy = operatorName;
        version.PublishedTs = now;
        if (!string.IsNullOrWhiteSpace(request.Note)) version.Note = CleanNote(request.Note);
        await ActivateInternalAsync(db, version, operatorName, now, ct);
        await db.SaveChangesAsync(ct);
        await AuditAsync(operatorName, "发布文本资源版本", version, ct);
        return ToView(version);
    }

    /// <summary>回退/切换到已发布的任一历史版本；只改变该语言的生效指针，不影响工程配置或其他语言。</summary>
    public async Task<ProjectLocalizationVersionView> ActivateAsync(int versionId, string userName, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var version = await db.ProjectTextResourceVersions.FirstOrDefaultAsync(x => x.Id == versionId, ct)
            ?? throw new ProjectException("文本资源版本不存在", 404);
        if (version.Status == "draft")
            throw new ProjectException("草稿版本不能直接启用，请先发布", 400);
        var operatorName = string.IsNullOrWhiteSpace(userName) ? "unknown" : userName;
        var now = ScadaTime.NowMs();
        await ActivateInternalAsync(db, version, operatorName, now, ct);
        await db.SaveChangesAsync(ct);
        await AuditAsync(operatorName, "回退文本资源版本", version, ct);
        return ToView(version);
    }

    public async Task<ProjectLocalizationRuntimeView> GetRuntimeAsync(
        string? localeText, JsonElement? package, string userName, CancellationToken ct)
    {
        var locale = NormalizeLocale(localeText);
        var catalog = await BuildCatalogAsync(package, userName, ct);
        await using var db = await factory.CreateDbContextAsync(ct);
        var state = await db.ProjectTextResourceStates.AsNoTracking().FirstOrDefaultAsync(x => x.Locale == locale, ct);
        ProjectTextResourceVersion? active = state?.ActiveVersionId is int activeId
            ? await db.ProjectTextResourceVersions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == activeId, ct)
            : null;
        var translations = active is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : DeserializeEntries(active.EntriesJson).Where(x => !string.IsNullOrWhiteSpace(x.Translation))
                .GroupBy(x => x.TextId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Last().Translation, StringComparer.Ordinal);
        var entries = catalog.Entries.Select(entry =>
        {
            translations.TryGetValue(entry.TextId, out var translation);
            var effective = ProjectTextCatalog.Resolve(translation, entry.SourceText);
            return new ProjectLocalizationRuntimeEntry(entry.TextId, entry.Section, entry.SectionLabel, entry.ObjectKey, entry.FieldPath,
                entry.SourceText, translation, effective, string.IsNullOrWhiteSpace(translation), entry.Critical);
        }).ToList();
        return new ProjectLocalizationRuntimeView(locale, active?.Id, active?.Version, active?.ContentSha256,
            active?.PublishedBy, active?.PublishedTs, entries.Count, entries.Count(x => !x.FallbackToSource),
            entries.Count(x => x.FallbackToSource), entries);
    }

    private async Task ActivateInternalAsync(ConfigDbContext db, ProjectTextResourceVersion version, string operatorName, long now, CancellationToken ct)
    {
        var state = await db.ProjectTextResourceStates.FirstOrDefaultAsync(x => x.Locale == version.Locale, ct);
        if (state is null)
        {
            state = new ProjectTextResourceState { Locale = version.Locale };
            db.ProjectTextResourceStates.Add(state);
        }
        else if (state.ActiveVersionId is int previousId && previousId != version.Id)
        {
            var previous = await db.ProjectTextResourceVersions.FirstOrDefaultAsync(x => x.Id == previousId, ct);
            if (previous is not null && previous.Status == "published") previous.Status = "retired";
        }
        if (version.Status != "published")
        {
            version.Status = "published";
            version.PublishedBy = operatorName;
            version.PublishedTs = now;
        }
        state.ActiveVersionId = version.Id;
        state.UpdatedBy = operatorName;
        state.UpdatedTs = now;
    }

    private async Task AuditAsync(string userName, string action, ProjectTextResourceVersion version, CancellationToken ct)
    {
        try
        {
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            runtime.OperationLogs.Add(new OperationLog
            {
                UserName = userName,
                Ts = ScadaTime.NowMs(),
                Action = action,
                Result = $"语言 {version.Locale} · 资源版本 v{version.Version}（#{version.Id}）· 摘要 {version.ContentSha256[..Math.Min(12, version.ContentSha256.Length)]}…"
            });
            await runtime.SaveChangesAsync(ct);
        }
        catch (Exception) { /* 审计库不可用时不影响已保存的资源版本 */ }
    }

    public async Task<ProjectLocalizationVersionView?> GetVersionAsync(int id, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var version = await db.ProjectTextResourceVersions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        return version is null ? null : ToView(version);
    }

    private static async Task<Dictionary<string, string>> LoadActiveEntriesAsync(ConfigDbContext db, string locale, CancellationToken ct)
    {
        var state = await db.ProjectTextResourceStates.AsNoTracking().FirstOrDefaultAsync(x => x.Locale == locale, ct);
        if (state?.ActiveVersionId is not int activeId) return new Dictionary<string, string>(StringComparer.Ordinal);
        var version = await db.ProjectTextResourceVersions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == activeId, ct);
        if (version is null) return new Dictionary<string, string>(StringComparer.Ordinal);
        return DeserializeEntries(version.EntriesJson)
            .Where(x => !string.IsNullOrWhiteSpace(x.Translation))
            .GroupBy(x => x.TextId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Last().Translation, StringComparer.Ordinal);
    }

    private sealed record ParsedImportRow(
        int RowNumber, string? TextId, string? SourceText, string? Translation,
        bool CellFormula, string? Section = null, string? ObjectKey = null, string? FieldPath = null);

    private static List<ParsedImportRow> ParseImportRows(ProjectLocalizationImportRequest request)
    {
        if (!string.IsNullOrWhiteSpace(request.FileBase64))
            return ParseXlsx(request.FileBase64!);
        if (request.Rows is not null)
        {
            var rows = new List<ParsedImportRow>();
            for (var i = 0; i < request.Rows.Count; i++)
            {
                var row = request.Rows[i];
                rows.Add(new ParsedImportRow(i + 2, row?.TextId, row?.SourceText, row?.Translation, false));
            }
            return rows;
        }
        throw new ProjectException("请上传 Excel 文件或提供待导入的译文行");
    }

    private static List<ParsedImportRow> ParseXlsx(string base64)
    {
        var payload = base64.Trim();
        var comma = payload.IndexOf(',');
        if (payload.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && comma > 0) payload = payload[(comma + 1)..];
        byte[] bytes;
        try { bytes = Convert.FromBase64String(payload); }
        catch (FormatException) { throw new ProjectException("导入文件不是有效的 Excel 文件（base64 解码失败）"); }
        if (bytes.Length == 0) throw new ProjectException("导入文件为空");
        if (bytes.Length > 20 * 1024 * 1024) throw new ProjectException("导入文件不能超过 20MB");
        XLWorkbook workbook;
        try { workbook = new XLWorkbook(new MemoryStream(bytes)); }
        catch (Exception) { throw new ProjectException("导入文件无法解析为 Excel 工作簿"); }
        using (workbook)
        {
            var sheet = workbook.Worksheets.FirstOrDefault(x => x.Name.Equals("Translations", StringComparison.OrdinalIgnoreCase))
                ?? workbook.Worksheets.FirstOrDefault() ?? throw new ProjectException("导入文件没有工作表");
            var lastRow = sheet.LastRowUsed()?.RowNumber() ?? 0;
            var lastColumn = sheet.LastColumnUsed()?.ColumnNumber() ?? 0;
            var headers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var col = 1; col <= lastColumn; col++)
            {
                var cell = sheet.Cell(1, col);
                var header = cell.GetString().Trim();
                if (header.Length > 0) headers[header] = col;
            }
            int FindHeader(params string[] names) => names.Select(n => headers.TryGetValue(n, out var col) ? col : 0).FirstOrDefault(x => x > 0);
            var idCol = FindHeader("TextId", "Text-ID", "文本ID");
            var sourceCol = FindHeader("SourceText", "Source", "源文", "原文");
            var translationCol = FindHeader("Translation", "译文", "翻译");
            if (idCol == 0 || translationCol == 0)
                throw new ProjectException("导入文件缺少 TextId 或 Translation 列");
            if (sourceCol == 0)
                throw new ProjectException("导入文件缺少 SourceText 列，无法校验源文是否变化");
            var result = new List<ParsedImportRow>();
            for (var row = 2; row <= lastRow; row++)
            {
                var idCell = sheet.Cell(row, idCol);
                var sourceCell = sheet.Cell(row, sourceCol);
                var translationCell = sheet.Cell(row, translationCol);
                var formula = idCell.HasFormula || sourceCell.HasFormula || translationCell.HasFormula;
                var textId = idCell.GetString();
                var source = sourceCell.GetString();
                var translation = translationCell.GetString();
                if (string.IsNullOrWhiteSpace(textId) && string.IsNullOrWhiteSpace(translation) && string.IsNullOrWhiteSpace(source)) continue;
                result.Add(new ParsedImportRow(row, textId, source, translation, formula));
            }
            return result;
        }
    }

    private static void SetText(IXLCell cell, string? value)
    {
        cell.Style.NumberFormat.Format = "@";
        cell.SetValue(value ?? "");
    }

    private static string IssueLabel(string issue) => issue switch
    {
        "missing-key" => "缺少文本编号",
        "duplicate-key" => "文本编号重复",
        "stale-key" => "文本编号已失效（目录中不存在）",
        "source-changed" => "源文已变化，请重新导出",
        "formula" => "公式型译文或公式单元格被拒绝",
        "placeholder-mismatch" => "占位符与源文不一致",
        _ => issue
    };

    private static List<ProjectTextResourceEntry> DeserializeEntries(string json)
    {
        try { return JsonSerializer.Deserialize<List<ProjectTextResourceEntry>>(json, ProjectFormat.Json) ?? []; }
        catch (JsonException) { return []; }
    }

    private static ProjectLocalizationVersionSummary Summarize(IReadOnlyList<ProjectTextResourceEntry> entries) => new(
        entries.Count,
        entries.Count(x => !string.IsNullOrWhiteSpace(x.Translation)),
        entries.Count(x => string.IsNullOrWhiteSpace(x.Translation)),
        entries.Count(x => x.Critical),
        entries.Count(x => x.Critical && !string.IsNullOrWhiteSpace(x.Translation) && !x.Reviewed),
        0);

    private static string ContentHash(IReadOnlyList<ProjectTextResourceEntry> entries)
    {
        var builder = new StringBuilder();
        foreach (var entry in entries.OrderBy(x => x.TextId, StringComparer.Ordinal))
            builder.Append(entry.TextId).Append('\u001f').Append(entry.Section).Append('\u001f').Append(entry.ObjectKey)
                .Append('\u001f').Append(entry.FieldPath).Append('\u001f').Append(entry.SourceText).Append('\u001f')
                .Append(entry.Translation).Append('\u001f').Append(entry.Critical ? '1' : '0').Append('\n');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()))).ToLowerInvariant();
    }

    private static ProjectLocalizationVersionView ToView(ProjectTextResourceVersion entity)
    {
        ProjectLocalizationVersionSummary summary;
        try { summary = JsonSerializer.Deserialize<ProjectLocalizationVersionSummary>(entity.SummaryJson, ProjectFormat.Json) ?? new(0, 0, 0, 0, 0, 0); }
        catch (JsonException) { summary = new(0, 0, 0, 0, 0, 0); }
        IReadOnlyList<string> reviewed;
        try { reviewed = JsonSerializer.Deserialize<List<string>>(entity.ReviewedTextIdsJson, ProjectFormat.Json) ?? []; }
        catch (JsonException) { reviewed = []; }
        return new ProjectLocalizationVersionView(entity.Id, entity.Locale, entity.Version, entity.Status, entity.Source,
            entity.CatalogSha256, entity.ContentSha256, summary, entity.Note, entity.CreatedBy, entity.CreatedTs,
            entity.PublishedBy, entity.PublishedTs, reviewed);
    }

    private static string CleanNote(string? note)
    {
        var text = (note ?? "").Trim();
        if (text.Length > 500) throw new ProjectException("备注不能超过 500 个字符");
        return text;
    }
}
