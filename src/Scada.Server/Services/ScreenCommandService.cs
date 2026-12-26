using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Data.Auditing;
using Scada.Server.Projects;
using Scada.Server.Screens;

namespace Scada.Server.Services;

/// <summary>
/// 画面草稿与发布的唯一落地点：REST 与 MCP 共用名称/区域/交叉区域测点/结构校验、
/// 乐观锁、发布冻结与历史追加。授权与返回形态仍由各入口负责。
/// </summary>
public enum ScreenCommandError
{
    None,
    InvalidName,
    InvalidNote,
    InvalidDocument,
    EmptyDocument,
    Unreadable,
    AreaMissing,
    AreaMismatch,
    NotFound,
    VersionNotFound,
    Conflict,
    ValidationFailed,
    // 发布前检查只存在警告：必须由调用方显式确认（ConfirmWarnings）后才能发布新版本。
    WarningsUnconfirmed,
    FolderInvalid
}

public sealed class ScreenCommandResult
{
    public bool Success { get; init; }
    public ScreenCommandError Error { get; init; }
    public string? Message { get; init; }
    public ProcessScreen? Screen { get; init; }
    public IReadOnlyList<ScreenIssue> Issues { get; init; } = [];
    public IReadOnlyList<ScreenIssue> Warnings { get; init; } = [];
    public int? ConfigVersionId { get; init; }
    public bool SnapshotFailed { get; init; }
    // 发布前检查的完整结果（规则编号、等级、耗时），供接口与审计查看。
    public ScreenValidationResult? Validation { get; init; }

    public static ScreenCommandResult Failed(ScreenCommandError error, string? message = null,
        IReadOnlyList<ScreenIssue>? issues = null, IReadOnlyList<ScreenIssue>? warnings = null, ProcessScreen? screen = null,
        ScreenValidationResult? validation = null) =>
        new() { Error = error, Message = message, Issues = issues ?? [], Warnings = warnings ?? [], Screen = screen, Validation = validation };

    public static ScreenCommandResult Ok(ProcessScreen screen, IReadOnlyList<ScreenIssue>? warnings = null,
        int? versionId = null, bool snapshotFailed = false, ScreenValidationResult? validation = null) =>
        new() { Success = true, Screen = screen, Warnings = warnings ?? [], ConfigVersionId = versionId, SnapshotFailed = snapshotFailed, Validation = validation };
}

public sealed class ScreenCommandService(ProjectService projects, ScreenPublicationNotifier notifier, ScreenValidationService validation)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<ScreenCommandResult> CreateAsync(
        ConfigDbContext db, RuntimeDbContext runtime, string? name, int? areaId,
        string actorName, int? actorUserId, CancellationToken cancellationToken,
        int? folderId = null)
    {
        if (!ValidName(name)) return ScreenCommandResult.Failed(ScreenCommandError.InvalidName, "画面名称须为 1～100 个字符");
        if (areaId is int area && !await db.Areas.AnyAsync(x => x.Id == area, cancellationToken))
            return ScreenCommandResult.Failed(ScreenCommandError.AreaMissing, "区域不存在");
        if (await Screens.ProcessScreenFolderRules.EnsureAssignableAsync(db, folderId, areaId, cancellationToken) is string folderError)
            return ScreenCommandResult.Failed(ScreenCommandError.FolderInvalid, folderError);

        var now = ScadaTime.NowMs();
        var screen = new ProcessScreen
        {
            Name = name!.Trim(),
            AreaId = areaId,
            FolderId = folderId,
            DraftJson = JsonSerializer.Serialize(new ScreenDocument(), Json),
            UpdatedTs = now,
            UpdatedBy = actorName
        };
        db.ProcessScreens.Add(screen);
        AuditOutbox.Enqueue(db, Audit(actorName, actorUserId, $"创建画面 {screen.Name}", screen.Id, now), () => screen.Id);
        await db.SaveChangesAsync(cancellationToken);
        return ScreenCommandResult.Ok(screen);
    }

    public async Task<ScreenCommandResult> SaveDraftAsync(
        ConfigDbContext db, RuntimeDbContext runtime, int screenId, string? name, int revision,
        ScreenDocument document, int? areaId, bool updateArea, string actorName, int? actorUserId,
        CancellationToken cancellationToken, int? folderId = null, bool updateFolder = false)
    {
        if (!ValidName(name)) return ScreenCommandResult.Failed(ScreenCommandError.InvalidName, "画面名称须为 1～100 个字符");
        if (document is null) return ScreenCommandResult.Failed(ScreenCommandError.EmptyDocument, "画面内容不能为空");
        var migration = ScreenDocumentCodec.Migrate(document);
        var shapeIssues = ScreenValidator.Validate(document);
        if (shapeIssues.Count > 0)
            return ScreenCommandResult.Failed(ScreenCommandError.InvalidDocument, "画面格式无效", shapeIssues);

        var screen = await db.ProcessScreens.FirstOrDefaultAsync(x => x.Id == screenId, cancellationToken);
        if (screen is null) return ScreenCommandResult.Failed(ScreenCommandError.NotFound, "Screen does not exist.");
        if (screen.Revision != revision)
            return ScreenCommandResult.Failed(ScreenCommandError.Conflict,
                $"Screen was changed by another editor (current revision {screen.Revision}); reload and retry.",
                screen: screen);

        var nextArea = updateArea ? areaId : screen.AreaId;
        if (nextArea is int next && !await db.Areas.AnyAsync(x => x.Id == next, cancellationToken))
            return ScreenCommandResult.Failed(ScreenCommandError.AreaMissing, "区域不存在", screen: screen);
        if (await ScreenAreaRules.MismatchAsync(db, nextArea, document, cancellationToken) is string mismatch)
            return ScreenCommandResult.Failed(ScreenCommandError.AreaMismatch, mismatch, screen: screen);

        var nextFolder = updateFolder ? folderId : screen.FolderId;
        if (await Screens.ProcessScreenFolderRules.EnsureAssignableAsync(db, nextFolder, nextArea, cancellationToken) is string folderError)
            return ScreenCommandResult.Failed(ScreenCommandError.FolderInvalid, folderError, screen: screen);

        var now = ScadaTime.NowMs();
        screen.AreaId = nextArea;
        screen.FolderId = nextFolder;
        screen.Name = name!.Trim();
        screen.DraftJson = JsonSerializer.Serialize(document, Json);
        screen.DraftDirty = true;
        screen.Revision++;
        screen.UpdatedTs = now;
        screen.UpdatedBy = actorName;
        AuditOutbox.Enqueue(db, Audit(actorName, actorUserId, $"保存画面 {screen.Name} r{screen.Revision}", screen.Id, now,
            new { revision = screen.Revision, schemaVersion = document.SchemaVersion, migration }));
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ScreenCommandResult.Failed(ScreenCommandError.Conflict,
                $"Screen was changed by another editor (current revision {screen.Revision}); reload and retry.",
                screen: screen);
        }
        return ScreenCommandResult.Ok(screen);
    }

    public async Task<ScreenCommandResult> PublishAsync(
        ConfigDbContext db, RuntimeDbContext runtime, int screenId, int revision, int? rollbackToRevision,
        string? note, string actorName, int? actorUserId, CancellationToken cancellationToken, AccessContext? access = null,
        bool confirmWarnings = false)
    {
        var text = note?.Trim() ?? "";
        if (text.Length > 500 || rollbackToRevision is not null && text.Length == 0)
            return ScreenCommandResult.Failed(ScreenCommandError.InvalidNote,
                rollbackToRevision is null ? "发布说明最多 500 个字符" : "回退说明须为 1～500 个字符");
        if (rollbackToRevision is <= 0)
            return ScreenCommandResult.Failed(ScreenCommandError.InvalidNote, "目标版本须为正整数");

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var screen = await db.ProcessScreens.FirstOrDefaultAsync(x => x.Id == screenId, cancellationToken);
        if (screen is null) return ScreenCommandResult.Failed(ScreenCommandError.NotFound, "Screen does not exist.");
        if (screen.Revision != revision)
            return ScreenCommandResult.Failed(ScreenCommandError.Conflict,
                $"Screen was changed by another editor (current revision {screen.Revision}); reload and retry.",
                screen: screen);

        var json = screen.DraftJson;
        var name = screen.Name;
        if (rollbackToRevision is int target)
        {
            var version = await db.ProcessScreenVersions.AsNoTracking()
                .SingleOrDefaultAsync(x => x.ScreenId == screenId && x.Revision == target, cancellationToken);
            if (version is null) return ScreenCommandResult.Failed(ScreenCommandError.VersionNotFound, "Screen version does not exist.");
            json = version.DocumentJson;
            name = version.Name;
        }

        if (!ScreenDocumentCodec.TryParse(json, requireNodes: true, out var document, out var migration, out var parseError))
        {
            return ScreenCommandResult.Failed(ScreenCommandError.Unreadable, parseError ?? "画面内容无法解析", screen: screen);
        }
        if (await ScreenAreaRules.MismatchAsync(db, screen.AreaId, document, cancellationToken) is string mismatch)
            return ScreenCommandResult.Failed(ScreenCommandError.AreaMismatch, mismatch, screen: screen);

        IReadOnlyList<ScreenIssue> warnings = [];
        ScreenValidationResult? checkedResult = null;
        if (rollbackToRevision is not null)
        {
            // 回退到历史已发布版本只做原有发布态校验：新增的发布前检查规则不会让旧画面失效。
            var issues = await ScreenPublication.ValidatePublishedAsync(db, document, screenId, cancellationToken, validation.Catalog);
            if (issues.Count > 0)
            {
                var message = ScreenPublication.RequiresRepublish(document) ? ScreenPublication.RepublishMessage : "回退校验未通过";
                return ScreenCommandResult.Failed(ScreenCommandError.ValidationFailed, message, issues, screen: screen);
            }
        }
        else
        {
            ScreenValidationResult checkedNow;
            try
            {
                checkedNow = await validation.ValidateAsync(db, document, screenId, cancellationToken, access: access);
            }
            catch (Exception)
            {
                // 检查本身失败：明确取消发布，不改动任何已发布数据，线上正在运行的画面继续使用上一发布版本。
                return ScreenCommandResult.Failed(ScreenCommandError.ValidationFailed,
                    "发布前检查执行失败，已取消发布，线上运行画面不受影响", screen: screen);
            }
            checkedResult = checkedNow;
            if (checkedNow.Issues.Count > 0 || checkedNow.Document is null)
                return ScreenCommandResult.Failed(ScreenCommandError.ValidationFailed, "发布校验未通过",
                    checkedNow.Issues, checkedNow.Warnings, screen, checkedNow);
            if (checkedNow.Warnings.Count > 0 && !confirmWarnings)
                return ScreenCommandResult.Failed(ScreenCommandError.WarningsUnconfirmed,
                    "发布前检查存在警告项，确认后才能发布新版本", [], checkedNow.Warnings, screen, checkedNow);
            warnings = checkedNow.Warnings;
            json = JsonSerializer.Serialize(checkedNow.Document, Json);
        }

        var now = ScadaTime.NowMs();
        var previousPublishedRevision = screen.PublishedRevision;
        await ProcessScreenHistory.PreserveCurrentAsync(db, screen, cancellationToken);
        screen.PublishedJson = json;
        screen.PublishedName = name;
        screen.Revision++;
        screen.PublishedRevision = screen.Revision;
        screen.DraftDirty = rollbackToRevision is not null;
        screen.UpdatedTs = now;
        screen.UpdatedBy = actorName;
        var kind = rollbackToRevision is null ? "publish" : "rollback";
        var action = rollbackToRevision is int from
            ? $"回退画面 {name} r{from} → r{screen.Revision}：{text}"
            : $"发布画面 {name} r{screen.Revision}";
        // 无版本号的旧草稿首次发布成功后，把可审阅的 v1 草稿写回；回滚不得改动用户草稿。
        if (rollbackToRevision is null && migration.Changed)
            screen.DraftJson = ScreenDocumentCodec.Serialize(document);
        ProcessScreenHistory.Record(db, screen, now, actorName, text, kind, rollbackToRevision);
        AuditOutbox.Enqueue(db, Audit(actorName, actorUserId, action, screen.Id, now, new
        {
            kind,
            fromRevision = rollbackToRevision,
            restoredFromRevision = rollbackToRevision,
            previousPublishedRevision,
            toRevision = screen.Revision,
            publishedRevision = screen.PublishedRevision,
            note = text,
            schemaVersion = document.SchemaVersion,
            migration
        }));
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await ProcessScreenHistory.TrimAsync(db, screen.Id, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ScreenCommandResult.Failed(ScreenCommandError.Conflict,
                $"Screen was changed by another editor (current revision {screen.Revision}); reload and retry.",
                screen: screen);
        }

        await notifier.NotifyAsync(screen.Id, screen.PublishedRevision, screen.PublishedName, CancellationToken.None);
        int? versionId = null;
        var snapshotFailed = false;
        try
        {
            versionId = (await projects.SnapshotAsync("screen-" + kind, action, actorUserId, actorName, CancellationToken.None)).Id;
        }
        catch (Exception ex)
        {
            projects.ReportSnapshotFailure(action, ex);
            snapshotFailed = true;
        }
        return ScreenCommandResult.Ok(screen, warnings, versionId, snapshotFailed, checkedResult);
    }

    private static bool ValidName(string? name) => !string.IsNullOrWhiteSpace(name) && name.Trim().Length <= 100;

    private static OperationLog Audit(string actorName, int? actorUserId, string action, int screenId, long ts, object? details = null) =>
        new()
        {
            UserId = actorUserId, UserName = actorName, Ts = ts, Action = action,
            Result = "成功", TargetType = "ProcessScreen", TargetId = screenId.ToString(),
            Details = details is null ? null : JsonSerializer.Serialize(details, Json)
        };
}
