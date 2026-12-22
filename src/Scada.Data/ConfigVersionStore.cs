using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Security;

namespace Scada.Data;

// 统一配置版本仓库的写入草稿：调用方在同一事务内先导出工程包并算好内容哈希/摘要。
public sealed record ConfigVersionDraft(
    string Kind,
    string? Note,
    string? ChangeReason,
    int? UserId,
    string? UserName,
    string PackageJson,
    string ContentSha256,
    string SummaryJson,
    long? CreatedTs = null);

public sealed record ConfigVersionQuery(
    int? Version = null,
    string? Note = null,
    string? CreatedBy = null,
    string? ChangeReason = null,
    long? FromTs = null,
    long? ToTs = null,
    string? Kind = null);

public sealed record ConfigVersionList(IReadOnlyList<ConfigVersion> Items, int Total, int Page, int PageSize);

/// <summary>
/// 厂级组态的统一配置版本入口：手动快照、导入/导入前、回滚/回滚前、画面发布都经这里追加版本。
/// <see cref="AppendAsync"/> 接收调用方事务里的 <see cref="ConfigDbContext"/>（不另开连接/事务），
/// 并自动维护版本链（PreviousVersionId）、操作人与变更原因，避免各入口各写一套字段。
/// </summary>
public sealed class ConfigVersionStore
{
    public const int MaxTextLength = 500;
    public const int MaxActorLength = 100;

    /// <summary>在调用方事务内追加一个配置版本（Id 由 SaveChanges 回填）。</summary>
    public async Task<ConfigVersion> AppendAsync(ConfigDbContext db, ConfigVersionDraft draft, CancellationToken ct = default)
    {
        var previousId = await db.ConfigVersions.AsNoTracking()
            .OrderByDescending(x => x.Id)
            .Select(x => (int?)x.Id)
            .FirstOrDefaultAsync(ct);
        var version = new ConfigVersion
        {
            Kind = Clip(draft.Kind, 32, "manual"),
            Note = Clip(draft.Note, MaxTextLength, "配置快照"),
            ChangeReason = Clip(draft.ChangeReason, MaxTextLength, string.Empty),
            CreatedTs = draft.CreatedTs ?? ScadaTime.NowMs(),
            CreatedByUserId = draft.UserId,
            CreatedBy = Clip(draft.UserName, MaxActorLength, "system"),
            PreviousVersionId = previousId,
            PackageJson = draft.PackageJson,
            ContentSha256 = draft.ContentSha256,
            SummaryJson = draft.SummaryJson
        };
        db.ConfigVersions.Add(version);
        return version;
    }

    public async Task<ConfigVersion?> FindAsync(int id, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await db.ConfigVersions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
    }

    public async Task<string?> LatestContentShaAsync(ConfigDbContext db, CancellationToken ct = default) =>
        await db.ConfigVersions.AsNoTracking().OrderByDescending(x => x.Id)
            .Select(x => x.ContentSha256).FirstOrDefaultAsync(ct);

    public async Task<ConfigVersionList> ListAsync(ConfigVersionQuery filter, int? page, int? pageSize, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var query = db.ConfigVersions.AsNoTracking();
        if (filter.Version is int id && id > 0) query = query.Where(x => x.Id == id);
        if (!string.IsNullOrWhiteSpace(filter.Note)) { var keyword = filter.Note.Trim(); query = query.Where(x => x.Note.Contains(keyword)); }
        if (!string.IsNullOrWhiteSpace(filter.CreatedBy)) { var user = filter.CreatedBy.Trim(); query = query.Where(x => x.CreatedBy.Contains(user)); }
        if (!string.IsNullOrWhiteSpace(filter.ChangeReason)) { var reason = filter.ChangeReason.Trim(); query = query.Where(x => x.ChangeReason.Contains(reason)); }
        if (filter.FromTs is long from && from > 0) query = query.Where(x => x.CreatedTs >= from);
        if (filter.ToTs is long to && to > 0) query = query.Where(x => x.CreatedTs <= to);
        if (!string.IsNullOrWhiteSpace(filter.Kind)) { var kind = filter.Kind.Trim(); query = query.Where(x => x.Kind == kind); }
        var total = await query.CountAsync(ct);
        var size = Math.Clamp(pageSize ?? 50, 1, 200);
        var current = Math.Max(page ?? 1, 1);
        var items = await query.OrderByDescending(x => x.Id).Skip((current - 1) * size).Take(size).ToListAsync(ct);
        return new ConfigVersionList(items, total, current, size);
    }

    private readonly IDbContextFactory<ConfigDbContext> _factory;

    public ConfigVersionStore(IDbContextFactory<ConfigDbContext> factory) => _factory = factory;

    private static string Clip(string? value, int max, string fallback)
    {
        var text = string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
        return text.Length <= max ? text : text[..max];
    }
}