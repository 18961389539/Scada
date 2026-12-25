using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Configuration;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Infrastructure.Paging;
using Scada.Server.Services;

namespace Scada.Server.Endpoints;

public sealed record HmiLibraryRequest(string Key, string Name, string? Category, string Kind, string? Svg, ScreenDocument? Document, List<string>? Placeholders, double Width, double Height, int Revision = 0);
public sealed record HmiLibraryPublishRequest(int Revision, string? ChangeNote);
public sealed record HmiLibraryRestoreRequest(int Revision);
public sealed record HmiLibraryPinnedReference(string Screen, int Version, string Scope);
public sealed record HmiLibraryUsageView(IReadOnlyList<string> DraftScreens, IReadOnlyList<HmiLibraryPinnedReference> PinnedReferences, IReadOnlyList<string> RepublishScreens, IReadOnlyList<string> TemplateUsers, IReadOnlyList<string> UsedBy);

// 图库：用户符号（SVG）与参数化模板。草稿按键引用，发布版本固化所需图元和符号。
public static partial class HmiLibraryEndpoints
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public const int MaxSvgLength = 200_000;
    // 引用统计与模板解析的辅助扫描上限，避免列表/校验随画面文档数量线性放大内存。
    private const int MaxUsageScan = 5000;

    public static void MapHmiLibraryEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/hmi/library").RequireAuthorization();
        group.MapGet("", async (int? take, HttpContext http, IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            var size = PageLimits.Resolve(await http.GetAccessAsync(), take);
            await using var db = await factory.CreateDbContextAsync(ct);
            var page = await PagedQuery.ExecuteAsync(http,
                db.HmiLibrary.AsNoTracking().OrderBy(x => x.Category).ThenBy(x => x.Name).ThenBy(x => x.Id),
                size, ct);
            var items = page.Items;
            // 一次扫描画面与模板，给列表补上“被谁引用”及分类，避免每行各扫一遍。
            var usage = await UsageMapAsync(db, items, ct);
            var checksums = await PublishedChecksumsAsync(db, items, ct);
            return Results.Ok(items.Select(x => View(x, usage.GetValueOrDefault(x.Id), HasUnpublishedChanges(x, checksums))));
        });
        group.MapPost("", (HmiLibraryRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) => SaveAsync(null, request, http, factory, ct))
            .RequireAuthorization(AccessPolicies.GlobalConfigure).MarkConfigurationWrite();
        group.MapPut("/{id:int}", (int id, HmiLibraryRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) => SaveAsync(id, request, http, factory, ct))
            .RequireAuthorization(AccessPolicies.GlobalConfigure).MarkConfigurationWrite();
        // 导入：按键新增或覆盖（整批先校验，任一项无效则不写入）。
        group.MapPost("/import", async (List<HmiLibraryRequest> items, HttpContext http, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            if (items is null || items.Count is 0 or > 500) return EndpointHelpers.BadRequest("导入须为 1～500 项");
            var dup = items.GroupBy(x => x.Key).FirstOrDefault(g => g.Count() > 1);
            if (dup is not null) return EndpointHelpers.BadRequest($"键重复：{dup.Key}");
            foreach (var item in items) if (Validate(item) is string error) return EndpointHelpers.BadRequest($"{item.Key}：{error}");
            await using var db = await factory.CreateDbContextAsync(ct);
            var existing = await db.HmiLibrary.ToDictionaryAsync(x => x.Key, ct);
            var stale = items.Where(item => existing.TryGetValue(item.Key, out var row) && row.Revision != item.Revision).Select(item => item.Key).ToList();
            if (stale.Count > 0) return ApiProblem.Conflict($"图库项已被他人修改，请刷新：{string.Join("、", stale.Take(8))}", extra: [("keys", stale)]);
            int added = 0, updated = 0;
            foreach (var item in items)
            {
                if (existing.TryGetValue(item.Key, out var row)) { Apply(row, item, http); row.Revision++; updated++; }
                else { row = new HmiLibraryItem { Key = item.Key }; Apply(row, item, http); db.HmiLibrary.Add(row); added++; }
            }
            Audit.Enqueue(db, http, $"导入图库 {added} 新增 {updated} 覆盖", "HmiLibrary", null, null, new { keys = items.Select(x => x.Key) });
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { added, updated });
        }).RequireAuthorization(AccessPolicies.GlobalConfigure).MarkConfigurationWrite();
        group.MapDelete("/{id:int}", async (int id, HttpContext http, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var row = await db.HmiLibrary.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (row is null) return Results.NotFound();
            var users = await UsersAsync(db, row, ct);
            if (users.Count > 0) return EndpointHelpers.BadRequest($"仍被画面引用：{string.Join("、", users.Take(5))}");
            db.HmiLibrary.Remove(row);
            Audit.Enqueue(db, http, $"删除图库项 {row.Key}", "HmiLibrary", row.Id, View(row), null);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization(AccessPolicies.GlobalConfigure).MarkConfigurationWrite();
        group.MapGet("/{id:int}/versions", async (int id, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            if (!await db.HmiLibrary.AnyAsync(x => x.Id == id, ct)) return Results.NotFound();
            var versions = await db.HmiLibraryVersions.AsNoTracking().Where(x => x.ItemId == id).OrderByDescending(x => x.Version).ToListAsync(ct);
            return Results.Ok(versions.Select(VersionView));
        }).Produces<object>(200);
        group.MapGet("/{id:int}/versions/{version:int}", async (int id, int version, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var row = await db.HmiLibraryVersions.AsNoTracking().SingleOrDefaultAsync(x => x.ItemId == id && x.Version == version, ct);
            return row is null ? Results.NotFound() : Results.Ok(VersionView(row));
        }).Produces<object>(200);
        // 图元/模板升级影响面：全部受影响画面（草稿、已发布、经由模板间接引用），可带目标版本号（缺省取当前草稿/最新内容）。
        group.MapGet("/{id:int}/upgrade-impact", async (int id, int? version, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var result = await HmiLibraryUpgradeAnalyzer.AnalyzeAsync(db, id, version, ct);
            if (result.ErrorCode is not null) return ApiProblem.NotFound(result.ErrorMessage ?? "图库项不存在");
            return Results.Ok(result.Impact);
        }).Produces<HmiLibraryUpgradeImpact>(200).RequireAuthorization(AccessPolicies.GlobalConfigure);
        // 图元升级预览：按目标版本生成画面文档（不写库），供前端以预览模式渲染。
        group.MapGet("/{id:int}/upgrade-preview/{screenId:int}", async (int id, int screenId, int? version, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var result = await HmiLibraryUpgradeAnalyzer.PreviewAsync(db, id, screenId, version, ct);
            if (result.ErrorCode is not null) return ApiProblem.NotFound(result.ErrorMessage ?? "图库项或画面不存在");
            return Results.Ok(result.Preview);
        }).Produces<HmiLibraryUpgradePreview>(200).RequireAuthorization(AccessPolicies.GlobalConfigure);
        group.MapPost("/{id:int}/publish", async (int id, HmiLibraryPublishRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var row = await db.HmiLibrary.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (row is null) return Results.NotFound();
            if (row.Revision != request.Revision) return ApiProblem.Conflict("图库项已被他人修改，请刷新");
            if ((request.ChangeNote ?? "").Length > 500) return EndpointHelpers.BadRequest("变更说明最多 500 个字符");
            var checksum = Checksum(row);
            var latest = await db.HmiLibraryVersions.Where(x => x.ItemId == id).OrderByDescending(x => x.Version).FirstOrDefaultAsync(ct);
            if (latest?.Checksum == checksum)
                return Results.Ok(new { item = View(row), version = VersionView(latest), unchanged = true });
            var version = (latest?.Version ?? 0) + 1;
            var now = ScadaTime.NowMs();
            var user = http.User.GetUserName();
            var snapshot = new HmiLibraryVersion
            {
                ItemId = row.Id, Version = version, Name = row.Name, Category = row.Category, Kind = row.Kind,
                Svg = row.Svg, DocumentJson = row.DocumentJson, PlaceholdersJson = row.PlaceholdersJson,
                Width = row.Width, Height = row.Height, Checksum = checksum, ChangeNote = (request.ChangeNote ?? "").Trim(),
                CreatedTs = now, CreatedBy = user, PublishedTs = now, PublishedBy = user
            };
            db.HmiLibraryVersions.Add(snapshot);
            row.LatestVersion = version; row.PublishedVersion = version;
            Audit.Enqueue(db, http, $"发布图库项 {row.Key} v{version}", "HmiLibrary", row.Id, null, VersionView(snapshot));
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { item = View(row), version = VersionView(snapshot), unchanged = false });
        }).Produces<object>(200).RequireAuthorization(AccessPolicies.GlobalConfigure).MarkConfigurationWrite();
        group.MapPost("/{id:int}/versions/{version:int}/restore", async (int id, int version, HmiLibraryRestoreRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var row = await db.HmiLibrary.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (row is null) return Results.NotFound();
            if (row.Revision != request.Revision) return ApiProblem.Conflict("图库项已被他人修改，请刷新");
            var snapshot = await db.HmiLibraryVersions.AsNoTracking().SingleOrDefaultAsync(x => x.ItemId == id && x.Version == version, ct);
            if (snapshot is null) return Results.NotFound();
            var before = View(row);
            row.Name = snapshot.Name; row.Category = snapshot.Category; row.Kind = snapshot.Kind; row.Svg = snapshot.Svg;
            row.DocumentJson = snapshot.DocumentJson; row.PlaceholdersJson = snapshot.PlaceholdersJson;
            row.Width = snapshot.Width; row.Height = snapshot.Height; row.Revision++; row.UpdatedTs = ScadaTime.NowMs(); row.UpdatedBy = http.User.GetUserName();
            Audit.Enqueue(db, http, $"恢复图库项 {row.Key} 到 v{version}", "HmiLibrary", row.Id, before, View(row));
            await db.SaveChangesAsync(ct);
            var checksums = await PublishedChecksumsAsync(db, [row], ct);
            return Results.Ok(new { item = View(row, null, HasUnpublishedChanges(row, checksums)), restoredVersion = version });
        }).Produces<object>(200).RequireAuthorization(AccessPolicies.GlobalConfigure).MarkConfigurationWrite();
        // 修改模板后可选同步已有画面草稿中的实例：按最新占位符与文字参数重建绑定/参数，保留同键已绑测点与已填值。
        group.MapPost("/{id:int}/sync-instances", async (int id, HttpContext http, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var row = await db.HmiLibrary.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (row is null) return Results.NotFound();
            if (row.Kind != "template") return EndpointHelpers.BadRequest("只有模板支持同步实例");
            var template = TryParse(row.DocumentJson) ?? new ScreenDocument();
            var textKeys = ScreenExpander.TextParamKeys(template.Nodes);
            var placeholders = JsonSerializer.Deserialize<List<string>>(row.PlaceholdersJson, Json) ?? [];
            var access = await http.GetAccessAsync();
            var screens = await db.ProcessScreens.ToListAsync(ct);
            var syncedScreens = new List<string>();
            var instanceCount = 0;
            foreach (var screen in screens)
            {
                if (!Screens.ScreenAreaRules.CanEdit(access, screen.AreaId)) continue;
                var document = TryParse(screen.DraftJson);
                if (document?.Nodes is not { Count: > 0 }) continue;
                var touched = false;
                foreach (var node in document.Nodes)
                {
                    if (node is null || node.Type != "template" || node.TemplateKey != row.Key) continue;
                    var bound = (node.Bindings ?? []).Where(x => x?.Key is not null)
                        .GroupBy(x => x!.Key).ToDictionary(g => g.Key, g => g.First()!.TagId);
                    node.Bindings = placeholders.Select(key => new ScreenBinding { Key = key, TagId = bound.GetValueOrDefault(key) }).ToList();
                    var parameters = new Dictionary<string, string>();
                    foreach (var key in textKeys)
                    {
                        var value = node.Params?.GetValueOrDefault(key);
                        if (!string.IsNullOrWhiteSpace(value)) parameters[key] = value!;
                    }
                    node.Params = parameters.Count > 0 ? parameters : null;
                    node.TemplateVersion = null;
                    touched = true; instanceCount++;
                }
                if (!touched) continue;
                screen.DraftJson = JsonSerializer.Serialize(document, Json);
                screen.Revision = (int)ConfigRevision.Next(screen.Revision);
                screen.DraftDirty = true;
                screen.UpdatedTs = ScadaTime.NowMs();
                screen.UpdatedBy = http.User.GetUserName();
                syncedScreens.Add(screen.Name);
            }
            if (syncedScreens.Count > 0)
            {
                Audit.Enqueue(db, http, $"同步模板 {row.Key} 实例到 {syncedScreens.Count} 个画面", "HmiLibrary", row.Id, null, new { screens = syncedScreens, instanceCount });
                await db.SaveChangesAsync(ct);
            }
            return Results.Ok(new { screens = syncedScreens, instanceCount });
        }).Produces<object>(200).RequireAuthorization(AccessPolicies.GlobalConfigure).MarkConfigurationWrite();
    }

    private static object VersionView(HmiLibraryVersion x) => new
    {
        x.Id, x.ItemId, x.Version, x.Name, x.Category, x.Kind, x.Svg, x.Width, x.Height, x.Checksum, x.ChangeNote,
        x.CreatedTs, x.CreatedBy, x.PublishedTs, x.PublishedBy,
        document = ParseDocument(x.DocumentJson),
        placeholders = JsonSerializer.Deserialize<List<string>>(x.PlaceholdersJson, Json) ?? []
    };

    public static string Checksum(HmiLibraryItem x)
    {
        var payload = string.Join('\u001f', x.Key, x.Name, x.Category, x.Kind, x.Svg, x.DocumentJson, x.PlaceholdersJson, x.Width, x.Height);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
    }

    private static async Task<IResult> SaveAsync(int? id, HmiLibraryRequest request, HttpContext http, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct)
    {
        if (Validate(request) is string error) return EndpointHelpers.BadRequest(error);
        await using var db = await factory.CreateDbContextAsync(ct);
        var row = id is int rid ? await db.HmiLibrary.SingleOrDefaultAsync(x => x.Id == rid, ct) : null;
        if (id is not null && row is null) return Results.NotFound();
        if (await db.HmiLibrary.AnyAsync(x => x.Key == request.Key && x.Id != (id ?? 0), ct)) return EndpointHelpers.BadRequest("键已存在");
        if (row is not null && row.Key != request.Key && (await UsersAsync(db, row, ct)).Count > 0) return EndpointHelpers.BadRequest("已被画面引用的图库项不能改键");
        if (row is not null && row.Kind != request.Kind) return EndpointHelpers.BadRequest("不能改变图库项类型");
        if (row is not null && row.Revision != request.Revision) return ApiProblem.Conflict("图库项已被他人修改，请刷新");
        var before = row is null ? null : View(row);
        row ??= db.HmiLibrary.Add(new HmiLibraryItem()).Entity;
        if (before is not null) row.Revision++;
        Apply(row, request, http);
        var after = View(row);
        Audit.Enqueue(db, http, $"{(before is null ? "新建" : "修改")}图库项 {row.Key}", "HmiLibrary",
            before is null ? null : row.Id, before, after, lateTargetId: before is null ? () => row.Id : null);
        await db.SaveChangesAsync(ct);
        var usage = (await UsageMapAsync(db, [row], ct)).GetValueOrDefault(row.Id);
        var checksums = await PublishedChecksumsAsync(db, [row], ct);
        var blockingUsers = usage is null ? [] : usage.DraftScreens.Concat(usage.RepublishScreens).Concat(usage.TemplateUsers).Distinct().ToList();
        return Results.Ok(new { item = View(row, usage, HasUnpublishedChanges(row, checksums)), usedBy = blockingUsers });
    }

    private static void Apply(HmiLibraryItem row, HmiLibraryRequest r, HttpContext http)
    {
        row.Key = r.Key; row.Name = r.Name.Trim(); row.Category = (r.Category ?? "").Trim(); row.Kind = r.Kind; row.Width = r.Width; row.Height = r.Height;
        row.Svg = r.Kind == "symbol" ? r.Svg : null;
        if (r.Kind == "template" && r.Document is not null) ScreenDocumentCodec.Migrate(r.Document);
        row.DocumentJson = r.Kind == "template" ? JsonSerializer.Serialize(r.Document, Json) : null;
        row.PlaceholdersJson = JsonSerializer.Serialize(r.Kind == "template" ? r.Placeholders ?? [] : [], Json);
        row.UpdatedTs = ScadaTime.NowMs(); row.UpdatedBy = http.User.GetUserName();
    }

    public static string? Validate(HmiLibraryRequest r)
    {
        if (r.Key is null || !ScreenValidator.KeyPattern().IsMatch(r.Key)) return "键须为字母开头的 1～64 个字母、数字、下划线或连字符";
        if (string.IsNullOrWhiteSpace(r.Name) || r.Name.Trim().Length > 100) return "名称须为 1～100 个字符";
        if ((r.Category ?? "").Length > 40) return "分类最多 40 个字符";
        if (!double.IsFinite(r.Width) || !double.IsFinite(r.Height) || r.Width is < 16 or > 4000 || r.Height is < 16 or > 4000) return "尺寸须为 16～4000";
        if (r.Kind == "symbol")
        {
            if (string.IsNullOrWhiteSpace(r.Svg) || r.Svg.Length > MaxSvgLength) return $"SVG 不能为空且不超过 {MaxSvgLength} 字符";
            return SvgError(r.Svg);
        }
        if (r.Kind != "template") return "类型须为 symbol 或 template";
        if (r.Document is null) return "模板内容不能为空";
        var placeholders = r.Placeholders ?? [];
        if (placeholders.Count > 50 || placeholders.Any(p => p is null || !ScreenValidator.KeyPattern().IsMatch(p)) || placeholders.Distinct().Count() != placeholders.Count) return "占位符须为不重复的键（最多 50 个）";
        var doc = new ScreenDocument { SchemaVersion = 1, Width = Math.Max(320, r.Width), Height = Math.Max(200, r.Height), Background = r.Document.Background ?? "#101b2d", Nodes = r.Document.Nodes, SymbolAssets = r.Document.SymbolAssets };
        if ((r.Document.Nodes?.Count ?? 0) > 200) return "模板最多 200 个图元";
        var issue = ScreenValidator.Validate(doc, templateDocument: true).FirstOrDefault(x => !x.Message.StartsWith("画布"));
        if (issue is not null) return $"图元 {issue.NodeId}：{issue.Message}";
        if (r.Document.Nodes!.Any(n => n.X + n.Width > r.Width + 0.01 || n.Y + n.Height > r.Height + 0.01)) return "图元超出模板尺寸";
        var used = r.Document.Nodes!.SelectMany(n => new[] { n.Bind, n.AlarmBind, n.Action?.Bind, n.AnimationBind }
            .Concat(n.Commands?.Select(command => command.Bind) ?? [])
            .Concat(n.TagBinds ?? [])).Where(x => x is not null).Distinct().ToList();
        var undeclared = used.Where(x => !placeholders.Contains(x!)).ToList();
        if (undeclared.Count > 0) return $"占位符未声明：{string.Join("、", undeclared)}";
        return null;
    }

    // 用户 SVG 只允许静态图形：拒绝脚本、事件属性、外部引用与嵌入 HTML（前端导入时也会清洗）。
    public static string? SvgError(string svg)
    {
        if (!SvgRoot().IsMatch(svg)) return "SVG 须以 <svg 开头";
        if (SvgForbidden().Match(svg) is { Success: true } m) return $"SVG 含不允许的内容：{m.Value.Trim()}";
        return null;
    }
    [GeneratedRegex(@"^\s*(<\?xml[^>]*\?>\s*)?<svg[\s>]", RegexOptions.IgnoreCase)]
    private static partial Regex SvgRoot();
    [GeneratedRegex(@"<\s*(script|foreignObject|iframe|object|embed|image|use|style|a|animate|animateMotion|animateTransform|set|feImage)\b|\son[a-z]+\s*=|javascript:|<!ENTITY|<!DOCTYPE|(href|src)\s*=\s*[""']?\s*(?!#)[a-z]+:|url\(\s*[""']?\s*(?!#)", RegexOptions.IgnoreCase)]
    private static partial Regex SvgForbidden();

    public static object View(HmiLibraryItem x, HmiLibraryUsageView? usage = null, bool hasUnpublishedChanges = false) => new
    {
        x.Id, x.Key, x.Name, x.Category, x.Kind, x.Svg, x.Width, x.Height, x.Revision, x.LatestVersion, x.PublishedVersion,
        hasUnpublishedChanges,
        x.UpdatedTs, x.UpdatedBy,
        document = ParseDocument(x.DocumentJson),
        placeholders = JsonSerializer.Deserialize<List<string>>(x.PlaceholdersJson, Json) ?? [],
        usedBy = usage?.UsedBy ?? [],
        usage = usage is null ? null : new { usage.DraftScreens, usage.PinnedReferences, usage.RepublishScreens, usage.TemplateUsers }
    };

    // 图库列表的批量引用统计：区分画面草稿、固定版本引用（草稿锁定或已发布固化）、仍依赖图库的旧发布版本，以及模板对符号的引用。
    private static async Task<Dictionary<int, HmiLibraryUsageView>> UsageMapAsync(ConfigDbContext db, IReadOnlyList<HmiLibraryItem> items, CancellationToken ct)
    {
        var screens = await db.ProcessScreens.AsNoTracking()
            .Select(x => new { x.Name, x.DraftJson, x.PublishedJson }).Take(MaxUsageScan).ToListAsync(ct);
        var parsedScreens = screens.Select(screen => new { screen.Name, Draft = TryParse(screen.DraftJson), Published = TryParse(screen.PublishedJson) }).ToList();
        var templates = await db.HmiLibrary.AsNoTracking().Where(x => x.Kind == "template")
            .Select(x => new { x.Id, x.Key, x.Name, x.DocumentJson }).Take(MaxUsageScan).ToListAsync(ct);
        var templateSymbols = new Dictionary<string, HashSet<string>>();
        foreach (var template in templates)
            foreach (var node in TryParse(template.DocumentJson)?.Nodes ?? [])
                if (node?.Symbol is { Length: > 5 } symbol && symbol.StartsWith("user:", StringComparison.Ordinal))
                    Add(templateSymbols, symbol[5..], $"模板 {template.Name}");
        static void Add(IDictionary<string, HashSet<string>> targets, string key, string owner)
        {
            if (!targets.TryGetValue(key, out var owners)) targets[key] = owners = [];
            owners.Add(owner);
        }
        static void AddPinned(List<HmiLibraryPinnedReference> list, string screen, int version, string scope)
        {
            if (!list.Any(x => x.Screen == screen && x.Version == version && x.Scope == scope))
                list.Add(new(screen, version, scope));
        }
        var result = new Dictionary<int, HmiLibraryUsageView>();
        foreach (var item in items)
        {
            var draftScreens = new HashSet<string>();
            var republishScreens = new HashSet<string>();
            var pinned = new List<HmiLibraryPinnedReference>();
            var templateUsers = new HashSet<string>();
            if (item.Kind == "template")
            {
                foreach (var screen in parsedScreens)
                {
                    var draftNodes = screen.Draft?.Nodes ?? [];
                    if (draftNodes.Any(n => n is not null && n.Type == "template" && n.TemplateKey == item.Key)) draftScreens.Add(screen.Name);
                    foreach (var node in draftNodes)
                        if (node is not null && node.Type == "template" && node.TemplateKey == item.Key && node.TemplateVersion is > 0)
                            AddPinned(pinned, screen.Name, node.TemplateVersion.Value, "draft");
                    if (screen.Published is not { } published) continue;
                    if (Screens.ScreenPublication.RequiresRepublish(published))
                    {
                        if ((published.Nodes ?? []).Any(n => n is not null && n.Type == "template" && n.TemplateKey == item.Key))
                            republishScreens.Add(screen.Name);
                    }
                    else if (published.SourceVersions is { } sourceVersions && sourceVersions.TryGetValue(item.Key, out var version) && version > 0)
                    {
                        AddPinned(pinned, screen.Name, version, "published");
                    }
                }
            }
            else
            {
                var symbol = $"user:{item.Key}";
                foreach (var screen in parsedScreens)
                {
                    var draftNodes = screen.Draft?.Nodes ?? [];
                    if (draftNodes.Any(n => n is not null && n.Symbol == symbol)) draftScreens.Add(screen.Name);
                    if (screen.Published is { } published && Screens.ScreenPublication.RequiresRepublish(published)
                        && (published.Nodes ?? []).Any(n => n is not null && n.Symbol == symbol))
                        republishScreens.Add(screen.Name);
                }
                foreach (var name in templateSymbols.GetValueOrDefault(item.Key) ?? []) templateUsers.Add(name);
            }
            var usedBy = draftScreens.Concat(republishScreens).Concat(templateUsers).Concat(pinned.Select(x => x.Screen)).Distinct().OrderBy(x => x).ToList();
            result[item.Id] = new HmiLibraryUsageView(
                draftScreens.OrderBy(x => x).ToList(),
                pinned.OrderBy(x => x.Screen).ThenBy(x => x.Scope).ThenBy(x => x.Version).ToList(),
                republishScreens.OrderBy(x => x).ToList(),
                templateUsers.OrderBy(x => x).ToList(),
                usedBy);
        }
        return result;
    }

    // 已发布版本的校验和用于判断当前草稿是否有未发布修改；未发布过返回空表。
    private static async Task<Dictionary<(int ItemId, int Version), string>> PublishedChecksumsAsync(ConfigDbContext db, IReadOnlyList<HmiLibraryItem> items, CancellationToken ct)
    {
        var ids = items.Where(x => x.PublishedVersion > 0).Select(x => x.Id).ToList();
        if (ids.Count == 0) return [];
        var rows = await db.HmiLibraryVersions.AsNoTracking().Where(x => ids.Contains(x.ItemId))
            .Select(x => new { x.ItemId, x.Version, x.Checksum }).ToListAsync(ct);
        return rows.GroupBy(x => (x.ItemId, x.Version)).ToDictionary(g => g.Key, g => g.First().Checksum);
    }

    private static bool HasUnpublishedChanges(HmiLibraryItem item, IReadOnlyDictionary<(int ItemId, int Version), string> checksums) =>
        item.PublishedVersion > 0 && checksums.TryGetValue((item.Id, item.PublishedVersion), out var checksum) && checksum != Checksum(item);
    private static ScreenDocument? TryParse(string? json)
        => ParseDocument(json);

    private static ScreenDocument? ParseDocument(string? json)
    {
        if (json is null) return null;
        return ScreenDocumentCodec.TryParse(json, false, out var document, out _, out _) ? document : null;
    }

    public static async Task<Func<string, int?, HmiTemplateDefinition?>> LookupAsync(ConfigDbContext db, CancellationToken ct)
    {
        var templates = await db.HmiLibrary.AsNoTracking().Where(x => x.Kind == "template").ToListAsync(ct);
        var versions = await db.HmiLibraryVersions.AsNoTracking().Take(MaxUsageScan * 4).ToListAsync(ct);
        var byKeyVersion = new Dictionary<(string Key, int Version), HmiTemplateDefinition>();
        var latest = new Dictionary<string, HmiTemplateDefinition>(StringComparer.Ordinal);
        static HmiTemplateDefinition Define(string key, int version, double width, double height, string? documentJson, string? placeholdersJson)
        {
            var doc = ParseDocument(documentJson) ?? new ScreenDocument();
            return new HmiTemplateDefinition(key, version, width, height, doc.Nodes ?? [],
                JsonSerializer.Deserialize<List<string>>(placeholdersJson ?? "[]", Json) ?? []);
        }
        foreach (var item in templates)
        {
            var own = versions.Where(x => x.ItemId == item.Id).OrderBy(x => x.Version).ToList();
            foreach (var version in own)
                byKeyVersion[(item.Key, version.Version)] = Define(item.Key, version.Version, version.Width, version.Height, version.DocumentJson, version.PlaceholdersJson);
            var published = own.FirstOrDefault(x => x.Version == item.PublishedVersion) ?? own.LastOrDefault();
            latest[item.Key] = published is null
                ? Define(item.Key, 0, item.Width, item.Height, item.DocumentJson, item.PlaceholdersJson)
                : Define(item.Key, published.Version, published.Width, published.Height, published.DocumentJson, published.PlaceholdersJson);
        }
        return (key, version) =>
        {
            if (string.IsNullOrEmpty(key)) return null;
            if (version is int pinned && byKeyVersion.TryGetValue((key, pinned), out var definition)) return definition;
            if (version is > 0) return null;
            return latest.GetValueOrDefault(key);
        };
    }

    public static async Task<HashSet<string>> SymbolKeysAsync(ConfigDbContext db, CancellationToken ct) =>
        (await db.HmiLibrary.AsNoTracking().Where(x => x.Kind == "symbol").Select(x => x.Key).ToListAsync(ct)).Select(x => $"user:{x}").ToHashSet();

    // 固化发布版本已自包含；只有草稿、未固化旧发布版本与图库模板仍依赖当前图库。
    private static async Task<List<string>> UsersAsync(ConfigDbContext db, HmiLibraryItem row, CancellationToken ct)
    {
        var usage = (await UsageMapAsync(db, [row], ct)).GetValueOrDefault(row.Id);
        return usage is null ? [] : usage.DraftScreens.Concat(usage.RepublishScreens).Concat(usage.TemplateUsers).Distinct().ToList();
    }
}
