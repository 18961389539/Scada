using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Options;
using Scada.Core.Versioning;
using Scada.Data;

namespace Scada.Server.Manual;

/// <summary>
/// 操作手册服务：生成自动内容（按岗位角色过滤对象）、保存人工补充、重新生成时检测冲突并阻塞发布，
/// 支持渲染离线 HTML 与 PDF。全流程只读配置库，不访问实时数据、不连接现场、不执行控制。
/// </summary>
public sealed class ManualService
{
    public const int MaxTitleLength = 200;
    public const int MaxHumanTextLength = 20000;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = false
    };

    private readonly IDbContextFactory<ConfigDbContext> _factory;
    private readonly IOptions<ScadaSettings> _options;
    private readonly ILogger<ManualService>? _logger;

    public ManualService(IDbContextFactory<ConfigDbContext> factory, IOptions<ScadaSettings> options,
        ILogger<ManualService>? logger = null)
    {
        _factory = factory;
        _options = options;
        _logger = logger;
    }

    public async Task<IReadOnlyList<ManualDocumentSummary>> ListAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var items = await db.ProjectManuals.AsNoTracking().OrderBy(item => item.Id).ToListAsync(ct);
        return items.Select(ToSummary).ToList();
    }

    public async Task<ManualDocumentView?> GetAsync(int id, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var entity = await db.ProjectManuals.AsNoTracking().FirstOrDefaultAsync(item => item.Id == id, ct);
        return entity is null ? null : ToView(entity);
    }

    public async Task<ManualDocumentView> GenerateAsync(ManualGenerateRequest request, string userName, CancellationToken ct = default)
    {
        var role = ManualSourceBuilder.NormalizeRole(request.Role);
        var source = await ManualSourceBuilder.BuildAsync(_factory, role, _options.Value.SiteName, ct);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await using var db = await _factory.CreateDbContextAsync(ct);
        var entity = await db.ProjectManuals.FirstOrDefaultAsync(item => item.Role == role, ct);
        var created = entity is null;
        if (entity is null)
        {
            entity = new ProjectManual
            {
                Role = role,
                Title = string.IsNullOrWhiteSpace(request.Title) ? $"{source.RoleLabel}操作手册" : Clip(request.Title, MaxTitleLength),
                Status = "draft",
                Version = 0,
                CreatedBy = userName,
                CreatedTs = now
            };
            db.ProjectManuals.Add(entity);
        }
        else if (!string.IsNullOrWhiteSpace(request.Title))
        {
            entity.Title = Clip(request.Title, MaxTitleLength);
        }

        var oldAuto = DeserializeList<ManualSectionSource>(entity.AutoSectionsJson);
        var oldHashByKey = oldAuto.GroupBy(item => item.Key).ToDictionary(group => group.Key, group => group.First().AutoHash);
        var edits = DeserializeEdits(entity.HumanEditsJson);
        var conflicts = new List<ManualConflictView>();
        var autoChanged = false;

        foreach (var section in source.Sections)
        {
            var oldHash = oldHashByKey.GetValueOrDefault(section.Key);
            if (oldHash is null || !string.Equals(oldHash, section.AutoHash, StringComparison.Ordinal))
                autoChanged = true;
            if (edits.TryGetValue(section.Key, out var edit) && !string.IsNullOrWhiteSpace(edit.Text)
                && oldHash is not null && !string.Equals(oldHash, section.AutoHash, StringComparison.Ordinal))
            {
                conflicts.Add(new ManualConflictView(section.Key, section.Title,
                    "自动内容已变化，人工补充仍保留；请确认保留人工内容或采用新的自动内容", edit.BaseAutoHash, section.AutoHash));
            }
        }

        entity.ProductVersion = ProductVersion.Current;
        entity.ConfigVersion = source.ConfigVersion;
        entity.ConfigContentHash = source.ConfigContentHash;
        entity.AutoSectionsJson = JsonSerializer.Serialize(source.Sections, Json);
        entity.HumanEditsJson = JsonSerializer.Serialize(edits, Json);
        entity.ConflictsJson = JsonSerializer.Serialize(conflicts, Json);
        entity.ScreenshotsJson = JsonSerializer.Serialize(source.Screenshots, Json);
        entity.SourceHash = ManualSourceBuilder.Sha256(entity.AutoSectionsJson + "\n" + entity.ScreenshotsJson);
        entity.UpdatedBy = userName;
        entity.UpdatedTs = now;
        if (!created && (autoChanged || conflicts.Count > 0) && entity.Status == "published")
            entity.Status = "draft";
        if (conflicts.Count > 0)
            entity.Status = "draft";

        await db.SaveChangesAsync(ct);
        _logger?.LogInformation("操作手册 {Id}（角色 {Role}）已生成：{SectionCount} 节，{Conflicts} 项冲突",
            entity.Id, role, source.Sections.Count, conflicts.Count);
        return ToView(entity);
    }

    public async Task<ManualDocumentView> SaveSectionAsync(int id, string sectionKey, ManualSectionUpdateRequest request,
        string userName, CancellationToken ct = default)
    {
        var text = (request.HumanText ?? "").Trim();
        if (text.Length > MaxHumanTextLength)
            throw new ArgumentException($"人工补充内容不能超过 {MaxHumanTextLength} 个字符");
        await using var db = await _factory.CreateDbContextAsync(ct);
        var entity = await db.ProjectManuals.FirstOrDefaultAsync(item => item.Id == id, ct)
            ?? throw new KeyNotFoundException($"未找到操作手册 {id}");
        var auto = DeserializeList<ManualSectionSource>(entity.AutoSectionsJson);
        var section = auto.FirstOrDefault(item => string.Equals(item.Key, sectionKey, StringComparison.Ordinal))
            ?? throw new ArgumentException($"未知的手册章节：{sectionKey}");
        var edits = DeserializeEdits(entity.HumanEditsJson);
        var conflicts = DeserializeConflicts(entity.ConflictsJson);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (text.Length == 0)
        {
            edits.Remove(sectionKey);
        }
        else
        {
            edits[sectionKey] = new ManualHumanEdit
            {
                Text = text,
                BaseAutoHash = section.AutoHash,
                UpdatedBy = userName,
                UpdatedTs = now
            };
        }
        conflicts.RemoveAll(item => string.Equals(item.SectionKey, sectionKey, StringComparison.Ordinal));
        entity.HumanEditsJson = JsonSerializer.Serialize(edits, Json);
        entity.ConflictsJson = JsonSerializer.Serialize(conflicts, Json);
        entity.Status = "draft";
        entity.UpdatedBy = userName;
        entity.UpdatedTs = now;
        await db.SaveChangesAsync(ct);
        return ToView(entity);
    }

    public async Task<ManualDocumentView> ResolveConflictAsync(int id, string sectionKey, bool acceptAuto,
        string userName, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var entity = await db.ProjectManuals.FirstOrDefaultAsync(item => item.Id == id, ct)
            ?? throw new KeyNotFoundException($"未找到操作手册 {id}");
        var auto = DeserializeList<ManualSectionSource>(entity.AutoSectionsJson);
        var conflict = DeserializeConflicts(entity.ConflictsJson)
            .FirstOrDefault(item => string.Equals(item.SectionKey, sectionKey, StringComparison.Ordinal))
            ?? throw new ArgumentException($"章节 {sectionKey} 没有待处理的冲突");
        var section = auto.FirstOrDefault(item => string.Equals(item.Key, sectionKey, StringComparison.Ordinal))
            ?? throw new ArgumentException($"未知的手册章节：{sectionKey}");
        var edits = DeserializeEdits(entity.HumanEditsJson);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (acceptAuto)
        {
            edits.Remove(sectionKey);
        }
        else if (edits.TryGetValue(sectionKey, out var edit))
        {
            edit.BaseAutoHash = section.AutoHash;
            edit.UpdatedBy = userName;
            edit.UpdatedTs = now;
        }
        var remaining = DeserializeConflicts(entity.ConflictsJson)
            .Where(item => !string.Equals(item.SectionKey, sectionKey, StringComparison.Ordinal)).ToList();
        entity.HumanEditsJson = JsonSerializer.Serialize(edits, Json);
        entity.ConflictsJson = JsonSerializer.Serialize(remaining, Json);
        entity.Status = "draft";
        entity.UpdatedBy = userName;
        entity.UpdatedTs = now;
        await db.SaveChangesAsync(ct);
        return ToView(entity);
    }

    public async Task<ManualDocumentView> PublishAsync(int id, string userName, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var entity = await db.ProjectManuals.FirstOrDefaultAsync(item => item.Id == id, ct)
            ?? throw new KeyNotFoundException($"未找到操作手册 {id}");
        var conflicts = DeserializeConflicts(entity.ConflictsJson);
        if (conflicts.Count > 0)
            throw new InvalidOperationException($"存在 {conflicts.Count} 项未处理的手册冲突，请先确认后再发布");
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        entity.Status = "published";
        entity.Version += 1;
        entity.PublishedBy = userName;
        entity.PublishedTs = now;
        entity.UpdatedBy = userName;
        entity.UpdatedTs = now;
        await db.SaveChangesAsync(ct);
        return ToView(entity);
    }

    public async Task<ManualDocumentView> RequireAsync(int id, CancellationToken ct = default) =>
        await GetAsync(id, ct) ?? throw new KeyNotFoundException($"未找到操作手册 {id}");

    public static byte[] RenderHtml(ManualDocumentView view) =>
        System.Text.Encoding.UTF8.GetBytes(ManualRenderer.Html(view));

    public static byte[] RenderPdf(ManualDocumentView view, string? fontPath) => ManualRenderer.Pdf(view, fontPath);

    private static ManualDocumentView ToView(ProjectManual entity)
    {
        var auto = DeserializeList<ManualSectionSource>(entity.AutoSectionsJson);
        var edits = DeserializeEdits(entity.HumanEditsJson);
        var conflicts = DeserializeList<ManualConflictView>(entity.ConflictsJson);
        var screenshots = DeserializeList<ManualScreenshotView>(entity.ScreenshotsJson);
        var conflictMap = conflicts.GroupBy(item => item.SectionKey).ToDictionary(group => group.Key, group => group.First());
        var sections = auto.OrderBy(item => item.Order).Select(item =>
        {
            edits.TryGetValue(item.Key, out var edit);
            var human = edit?.Text ?? "";
            var hasEdit = !string.IsNullOrWhiteSpace(human);
            conflictMap.TryGetValue(item.Key, out var conflict);
            return new ManualSectionView(item.Key, item.Title, item.Order, item.RequiredPermission, item.AutoText,
                item.AutoHash, human, edit?.BaseAutoHash ?? "", hasEdit, conflict is not null,
                conflict?.Reason, item.VisibleObjects);
        }).ToList();
        return new ManualDocumentView(entity.Id, entity.Role, ManualSourceBuilder.RoleLabel(entity.Role),
            entity.Title, entity.Status, entity.Version, entity.ProductVersion, entity.ConfigVersion,
            entity.ConfigContentHash, entity.SourceHash, entity.CreatedBy, entity.CreatedTs,
            entity.UpdatedBy, entity.UpdatedTs, entity.PublishedBy, entity.PublishedTs,
            sections, conflicts, screenshots);
    }

    private static ManualDocumentSummary ToSummary(ProjectManual entity)
    {
        var auto = DeserializeList<ManualSectionSource>(entity.AutoSectionsJson);
        var conflicts = DeserializeList<ManualConflictView>(entity.ConflictsJson);
        return new ManualDocumentSummary(entity.Id, entity.Role, ManualSourceBuilder.RoleLabel(entity.Role),
            entity.Title, entity.Status, entity.Version, entity.ProductVersion, entity.ConfigVersion,
            entity.UpdatedBy, entity.UpdatedTs, entity.PublishedBy, entity.PublishedTs,
            conflicts.Count, auto.Count);
    }

    private static List<T> DeserializeList<T>(string json)
    {
        try { return JsonSerializer.Deserialize<List<T>>(json, Json) ?? []; }
        catch (JsonException) { return []; }
    }

    private static List<ManualConflictView> DeserializeConflicts(string json) => DeserializeList<ManualConflictView>(json);

    private static Dictionary<string, ManualHumanEdit> DeserializeEdits(string json)
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, ManualHumanEdit>>(json, Json) ?? new(StringComparer.Ordinal); }
        catch (JsonException) { return new(StringComparer.Ordinal); }
    }

    private static string Clip(string text, int max) =>
        text.Trim().Length <= max ? text.Trim() : text.Trim()[..max];
}
