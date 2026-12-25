using Microsoft.EntityFrameworkCore;
using Scada.Core;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data;
using Scada.Data.Auditing;
using System.Text.Json;

namespace Scada.Server.Services;

/// <summary>
/// 对象模板草稿与发布的唯一落地点：REST 与 MCP 共用名称/草稿/发布校验、重名拒绝、乐观锁、
/// 版本追加、事务和成功审计。授权与 HTTP/MCP 返回形态仍由各入口负责。
/// </summary>
public enum ObjectTemplateCommandError
{
    None,
    InvalidName,
    InvalidDocument,
    DuplicateName,
    NotFound,
    Conflict
}

public sealed class ObjectTemplateCommandResult
{
    public bool Success { get; init; }
    public bool Created { get; init; }
    public ObjectTemplateCommandError Error { get; init; }
    public string? Message { get; init; }
    public DeviceObjectTemplate? Template { get; init; }
    public IReadOnlyList<string> Errors { get; init; } = [];

    public static ObjectTemplateCommandResult Failed(ObjectTemplateCommandError error, string? message = null,
        DeviceObjectTemplate? template = null, IReadOnlyList<string>? errors = null) =>
        new() { Error = error, Message = message, Template = template, Errors = errors ?? [] };

    public static ObjectTemplateCommandResult Ok(DeviceObjectTemplate template, bool created = false) =>
        new() { Success = true, Created = created, Template = template };
}

public sealed class ObjectTemplateCommandService
{
    public const string InvalidNameMessage = "模板名称须为 1～100 个字符";
    public const string DuplicateNameMessage = "Template name already exists.";
    public const string ConflictMessage = "名称冲突或版本已变化，请重新打开并预览";
    public const string InvalidDraftMessage = "模板定义无效";
    public const string InvalidPublishMessage = "模板发布校验未通过";
    public const string NavigationTargetMessage = "面板导航目标不存在或未发布";

    public async Task<ObjectTemplateCommandResult> SaveAsync(
        ConfigDbContext db, RuntimeDbContext runtime, int? templateId, string? name, ObjectTemplateDocument document,
        int revision, string actorName, int? actorUserId, CancellationToken cancellationToken)
    {
        var text = name?.Trim() ?? "";
        if (text.Length is 0 or > 100)
            return ObjectTemplateCommandResult.Failed(ObjectTemplateCommandError.InvalidName, InvalidNameMessage);
        var migration = ObjectTemplateCodec.Migrate(document);
        var errors = ObjectTemplateValidator.Validate(document, false).ToArray();
        if (errors.Length > 0)
            return ObjectTemplateCommandResult.Failed(ObjectTemplateCommandError.InvalidDocument, InvalidDraftMessage, errors: errors);

        var row = templateId is int id ? await db.ObjectTemplates.SingleOrDefaultAsync(x => x.Id == id, cancellationToken) : null;
        if (templateId is not null && row is null) return ObjectTemplateCommandResult.Failed(ObjectTemplateCommandError.NotFound, "Object template does not exist.");
        if (row is not null && row.Revision != revision)
            return ObjectTemplateCommandResult.Failed(ObjectTemplateCommandError.Conflict, ConflictMessage, row);
        if (await db.ObjectTemplates.AnyAsync(x => x.Name == text && x.Id != (templateId ?? 0), cancellationToken))
            return ObjectTemplateCommandResult.Failed(ObjectTemplateCommandError.DuplicateName, DuplicateNameMessage, row);

        var creating = row is null;
        var now = ScadaTime.NowMs();
        if (row is null)
        {
            row = new DeviceObjectTemplate { Revision = 1 };
            db.ObjectTemplates.Add(row);
        }
        else row.Revision++;
        row.Name = text;
        row.DraftJson = ObjectTemplateJson.Write(document);
        row.UpdatedTs = now;
        row.UpdatedBy = actorName;
        var action = creating ? $"创建对象模板 {row.Name}" : $"保存对象模板 {row.Name} r{row.Revision}";
        AuditOutbox.Enqueue(db, WriteAudit(actorName, actorUserId, action, row.Id, now,
            new { revision = row.Revision, schemaVersion = document.SchemaVersion, migration }), creating ? () => row.Id : null);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            return ObjectTemplateCommandResult.Failed(ObjectTemplateCommandError.DuplicateName, DuplicateNameMessage, row);
        }
        return ObjectTemplateCommandResult.Ok(row, created: creating);
    }

    public async Task<ObjectTemplateCommandResult> PublishAsync(
        ConfigDbContext db, RuntimeDbContext runtime, int templateId, int revision,
        string actorName, int? actorUserId, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var row = await db.ObjectTemplates.SingleOrDefaultAsync(x => x.Id == templateId, cancellationToken);
        if (row is null) return ObjectTemplateCommandResult.Failed(ObjectTemplateCommandError.NotFound, "Object template does not exist.");
        if (row.Revision != revision)
            return ObjectTemplateCommandResult.Failed(ObjectTemplateCommandError.Conflict, ConflictMessage, row);

        if (!ObjectTemplateCodec.TryParse(row.DraftJson, out var document, out var migration, out var parseError))
        {
            return ObjectTemplateCommandResult.Failed(ObjectTemplateCommandError.InvalidDocument,
                "Stored draft cannot be parsed: " + (parseError ?? "invalid"), row);
        }

        var errors = ObjectTemplateValidator.Validate(document, true).ToList();
        var targets = await db.ProcessScreens.Where(x => x.PublishedJson != null).Select(x => x.Id).ToListAsync(cancellationToken);
        if (document?.Panel?.Nodes?.Any(n => n?.Action?.Type is "navigate" or "popup" && !targets.Contains(n.Action.ScreenId ?? 0)) == true)
            errors.Add(NavigationTargetMessage);
        if (errors.Count > 0)
            return ObjectTemplateCommandResult.Failed(ObjectTemplateCommandError.InvalidDocument, InvalidPublishMessage, row, errors);

        var now = ScadaTime.NowMs();
        if (migration.Changed)
            row.DraftJson = ObjectTemplateJson.Write(document);
        row.LatestVersion++;
        row.Revision++;
        row.UpdatedTs = now;
        row.UpdatedBy = actorName;
        db.ObjectTemplateVersions.Add(new DeviceObjectTemplateVersion
        {
            TemplateId = row.Id, Version = row.LatestVersion, DocumentJson = row.DraftJson,
            CreatedTs = now, CreatedBy = actorName
        });
        AuditOutbox.Enqueue(db, WriteAudit(actorName, actorUserId, $"发布对象模板 {row.Name} v{row.LatestVersion}", row.Id, now,
            new { version = row.LatestVersion, revision = row.Revision, schemaVersion = document?.SchemaVersion, migration }));
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            return ObjectTemplateCommandResult.Failed(ObjectTemplateCommandError.Conflict, ConflictMessage, row);
        }
        return ObjectTemplateCommandResult.Ok(row);
    }

    private static OperationLog WriteAudit(string actorName, int? actorUserId, string action, int templateId, long ts, object? details = null) =>
        new()
        {
            UserId = actorUserId, UserName = actorName, Ts = ts, Action = action,
            Result = "成功", TargetType = "DeviceObjectTemplate", TargetId = templateId == 0 ? null : templateId.ToString(),
            Details = details is null ? null : JsonSerializer.Serialize(details, new JsonSerializerOptions(JsonSerializerDefaults.Web))
        };
}
