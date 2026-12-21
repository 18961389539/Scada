using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Data;
using Scada.Engine.Control;
using Scada.Engine.Health;
using Scada.Engine.History;
using Scada.Engine.Maintenance;
using Scada.Server.Services;

namespace Scada.Server.Ha;

public sealed record TakeoverReviewItem(string Kind, string Id, string Name, string Message, long? Ts);

public sealed record HealthTakeoverReview(
    int UnknownCommands,
    int InterruptedSequences,
    int InterruptedRecipes,
    IReadOnlyList<TakeoverReviewItem> Items,
    HistorySpoolPending? UnreplayedSpool = null,
    int LossWindows = 0,
    long? LossOldestFrom = null,
    int UnreleasedMomentary = 0,
    int InterruptedBatches = 0,
    int VerifiedCommands = 0);

public enum CommandReviewOutcome
{
    Recorded = 0,
    AlreadyConfirmed = 1,
    NotFound = 2,
    NotUnknown = 3,
    InvalidRequest = 4
}

public sealed record CommandReviewResult(
    CommandReviewOutcome Outcome,
    string Message,
    string Result,
    string Note,
    long Ts,
    int PendingUnknownCommands,
    int VerifiedCommands);

/// <summary>
/// 接管或重启后留下的结果未知 / 中断项，供健康页核对现场。不自动续跑顺控或配方。
/// 未回放的历史暂存与缺口日志一并列出，便于决定要不要从备份补；不做持续双写。
/// </summary>
public sealed class TakeoverReviewService(
    IDbContextFactory<RuntimeDbContext> runtime,
    INodeRole role,
    HistorySpool? spool = null,
    HistoryLossLog? historyLoss = null) : IHealthContributor
{
    public const int Limit = 50;
    public const string VerifyUnknownCommandAction = "接管核对：确认未知控制命令";
    public const string UnknownCommandTargetType = "LocalControlCommand";
    public const int VerifyNoteMaxLength = 500;
    private static readonly string[] ReviewResults = ["not_executed", "executed", "unresolved"];

    public async Task<HealthTakeoverReview> SnapshotAsync(CancellationToken ct = default)
    {
        var items = new List<TakeoverReviewItem>();
        var commands = 0;
        var sequences = 0;
        var recipes = 0;
        var batches = 0;
        var momentary = 0;
        var verifiedCommands = 0;

        await using (var db = await runtime.CreateDbContextAsync(ct))
        {
        if (role.IsActive)
        {
            var (commandRows, verified) = await PendingUnknownCommandsAsync(db, Limit, ct);
            verifiedCommands = verified;
            commands = commandRows.Count;
            items.AddRange(commandRows.Select(x => new TakeoverReviewItem("command", x.Id.ToString(), $"设备 {x.DeviceId} 测点 {x.TagId}", x.ResultJson ?? LocalCommandLedger.UnknownMessage, x.CompletedTs ?? x.CreatedTs)));

            var sequenceRows = await db.ControlSequenceRuns.AsNoTracking()
                .Where(x => (x.Status == ControlRunStatus.Failed || x.Status == ControlRunStatus.Aborted) && x.Message != null && (x.Message.Contains("结果未知") || x.Message.Contains("顺控中断")))
                .OrderByDescending(x => x.EndedTs ?? x.StartedTs)
                .Take(Limit)
                .ToListAsync(ct);
            sequences = sequenceRows.Count;
            items.AddRange(sequenceRows.Select(x => new TakeoverReviewItem("sequence", x.Id.ToString(), x.SequenceName, x.Message ?? "", x.EndedTs ?? x.StartedTs)));

            var recipeRows = await db.RecipeDownloads.AsNoTracking()
                .Where(x => (x.Status == RecipeDownloadStatus.Failed || x.Status == RecipeDownloadStatus.PartiallyApplied || x.Status == RecipeDownloadStatus.Aborted)
                            && x.Message != null && (x.Message.Contains("结果未知") || x.Message.Contains("配方下发中断")))
                .OrderByDescending(x => x.EndedTs ?? x.StartedTs ?? x.CreatedTs)
                .Take(Limit)
                .ToListAsync(ct);
            recipes = recipeRows.Count;
            items.AddRange(recipeRows.Select(x => new TakeoverReviewItem("recipe", x.Id.ToString(), x.RecipeName, x.Message ?? "", x.EndedTs ?? x.StartedTs ?? x.CreatedTs)));

            var batchRows = await db.ProductionBatches.AsNoTracking()
                .Where(x => x.Status == ProductionBatchStatus.NeedsConfirmation
                            || ((x.Status == ProductionBatchStatus.Failed || x.Status == ProductionBatchStatus.Aborted)
                                && x.Message != null && (x.Message.Contains("结果未知") || x.Message.Contains("不会自动续"))))
                .OrderByDescending(x => x.EndedTs ?? x.StartedTs)
                .Take(Limit)
                .ToListAsync(ct);
            batches = batchRows.Count;
            items.AddRange(batchRows.Select(x => new TakeoverReviewItem("batch", x.Id.ToString(), x.BatchNumber, x.Message ?? "", x.EndedTs ?? x.StartedTs)));
        }

            var leaseRows = await db.MomentaryLeases.AsNoTracking()
                .OrderBy(x => x.ExpiresTs)
                .Take(Limit)
                .ToListAsync(ct);
            momentary = leaseRows.Count;
            items.AddRange(leaseRows.Select(x => new TakeoverReviewItem(
                "momentary",
                x.Id.ToString(),
                $"测点 #{x.TagId}",
                $"点动输出未释放，释放值 {x.ReleaseValue}，来源 {x.Source}；看门狗正在重试，请核对现场。",
                x.CreatedTs)));
        }

        HistorySpoolPending? pending = null;
        var lossWindows = 0;
        long? lossOldest = null;
        if (spool is not null)
        {
            pending = spool.DescribePending();
            if (pending.ApproxCount > 0 || pending.Bytes > 0)
            {
                var window = pending.From is long from && pending.To is long to
                    ? $"时间窗 {from}–{to}"
                    : "时间窗未知";
                items.Add(new("history-spool", "pending", "未回放历史暂存",
                    $"约 {pending.ApproxCount} 条，{pending.Segments} 个分段，{pending.Bytes} 字节，{window}。最终同步超时与失败语义不变，不会持续双写。",
                    pending.From));
            }
        }

        if (historyLoss is not null)
        {
            var status = historyLoss.Status();
            lossWindows = status.Windows;
            lossOldest = status.OldestFrom;
            if (status.Windows > 0)
            {
                items.Add(new("history-loss", "log", "历史缺口日志",
                    $"{status.Windows} 个窗口" + (status.OldestFrom is long oldest ? $"，最早 {oldest}" : "") + "。" + status.Note,
                    status.OldestFrom));
            }
        }

        return new(commands, sequences, recipes, items.OrderByDescending(x => x.Ts ?? 0).Take(Limit).ToList(), pending, lossWindows, lossOldest, momentary, batches, verifiedCommands);
    }

    /// <summary>
    /// 授权人员逐条核对一条结果未知的本机控制命令：只在运行库 OperationLog 追加核对记录，
    /// 不修改命令状态、不重发、不改变命令号。未决列表排除已确认（executed / not_executed）的命令；
    /// unresolved 只追加核对经过，命令仍留在未决列表等待下一班继续核对。
    /// </summary>
    public async Task<CommandReviewResult> VerifyUnknownCommandAsync(Guid id, string? result, string? note, int? userId, string userName, CancellationToken ct = default)
    {
        var normalized = (result ?? "").Trim().ToLowerInvariant();
        if (!ReviewResults.Contains(normalized))
            return new(CommandReviewOutcome.InvalidRequest, "请选择核对结果（not_executed / executed / unresolved）", "", "", 0, 0, 0);
        note = note?.Trim();
        if (string.IsNullOrEmpty(note))
            return new(CommandReviewOutcome.InvalidRequest, "请填写核对依据", "", "", 0, 0, 0);
        if (note.Length > VerifyNoteMaxLength)
            return new(CommandReviewOutcome.InvalidRequest, $"核对说明最多 {VerifyNoteMaxLength} 字", "", "", 0, 0, 0);

        await using var db = await runtime.CreateDbContextAsync(ct);
        var command = await db.LocalControlCommands.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (command is null) return new(CommandReviewOutcome.NotFound, "未找到该命令", "", "", 0, 0, 0);
        if (command.State != "Unknown")
            return new(CommandReviewOutcome.NotUnknown, "仅结果未知的本机控制命令需要核对", "", "", 0, 0, 0);

        var targetId = id.ToString();
        var logs = await db.OperationLogs.AsNoTracking()
            .Where(x => x.Action == VerifyUnknownCommandAction && x.TargetType == UnknownCommandTargetType && x.TargetId == targetId)
            .OrderBy(x => x.Id)
            .Select(x => x.Details)
            .ToListAsync(ct);
        var last = logs.Count > 0 ? ParseReviewResult(logs[^1]) : null;
        if (last is "executed" or "not_executed")
            return new(CommandReviewOutcome.AlreadyConfirmed, "该命令已由授权人员核对确认，不会重复记录", last, "", 0, 0, 0);

        var now = ScadaTime.NowMs();
        var details = JsonSerializer.Serialize(new
        {
            commandId = id, command.DeviceId, command.TagId, command.Value, result = normalized, note
        }, HaReplication.Json);
        db.OperationLogs.Add(new OperationLog
        {
            UserId = userId,
            UserName = userName,
            Ts = now,
            Action = VerifyUnknownCommandAction,
            TargetType = UnknownCommandTargetType,
            TargetId = targetId,
            Result = $"{CommandResultLabel(normalized)}：{note}",
            Details = details
        });
        await db.SaveChangesAsync(ct);

        var (pending, verified) = await PendingUnknownCommandsAsync(db, 0, ct);
        return new(CommandReviewOutcome.Recorded, "", normalized, note, now, pending.Count, verified);
    }

    private static async Task<(List<LocalControlCommand> Pending, int Verified)> PendingUnknownCommandsAsync(RuntimeDbContext db, int limit, CancellationToken ct)
    {
        var unknown = await db.LocalControlCommands.AsNoTracking()
            .Where(x => x.State == "Unknown")
            .OrderByDescending(x => x.CreatedTs)
            .Take(500)
            .ToListAsync(ct);
        if (unknown.Count == 0) return ([], 0);
        var ids = unknown.Select(x => x.Id.ToString()).ToList();
        var reviews = await db.OperationLogs.AsNoTracking()
            .Where(x => x.Action == VerifyUnknownCommandAction && x.TargetType == UnknownCommandTargetType && x.TargetId != null && ids.Contains(x.TargetId))
            .OrderBy(x => x.Id)
            .Select(x => new { x.TargetId, x.Details })
            .ToListAsync(ct);
        var last = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var review in reviews) last[review.TargetId!] = ParseReviewResult(review.Details);
        var confirmed = last.Where(x => x.Value is "executed" or "not_executed").Select(x => x.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var pending = unknown.Where(x => !confirmed.Contains(x.Id.ToString())).ToList();
        var verified = unknown.Count - pending.Count;
        if (limit > 0 && pending.Count > limit) pending = pending.Take(limit).ToList();
        return (pending, verified);
    }

    private static string? ParseReviewResult(string? details)
    {
        if (string.IsNullOrWhiteSpace(details)) return null;
        try
        {
            using var doc = JsonDocument.Parse(details);
            return doc.RootElement.TryGetProperty("result", out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
        }
        catch (JsonException) { return null; }
    }

    private static string CommandResultLabel(string result) => result switch
    {
        "not_executed" => "现场确认未执行",
        "executed" => "现场确认已执行",
        _ => "现场暂无法确认"
    };

    public IEnumerable<SystemWarning> HealthWarnings()
    {
        HealthTakeoverReview review;
        try { review = SnapshotAsync().GetAwaiter().GetResult(); }
        catch { yield break; }
        var spoolPending = review.UnreplayedSpool is { } queued && (queued.ApproxCount > 0 || queued.Bytes > 0);
        var takeoverUnknown = review.UnknownCommands + review.InterruptedSequences + review.InterruptedRecipes + review.InterruptedBatches > 0;
        if (!takeoverUnknown && !spoolPending && review.LossWindows == 0 && review.UnreleasedMomentary == 0)
            yield break;
        var parts = new List<string>();
        if (takeoverUnknown)
            parts.Add($"有 {review.UnknownCommands} 条本机控制命令结果未知、{review.InterruptedSequences} 条顺控中断、{review.InterruptedRecipes} 条配方下发中断、{review.InterruptedBatches} 条生产批次待确认");
        if (spoolPending)
            parts.Add($"未回放历史暂存约 {review.UnreplayedSpool!.ApproxCount} 条");
        if (review.LossWindows > 0)
            parts.Add($"历史缺口 {review.LossWindows} 个窗口");
        if (review.UnreleasedMomentary > 0)
            parts.Add($"未释放点动 {review.UnreleasedMomentary} 个（看门狗正在重试，请核对现场；不计入官方工艺报警 KPI）");
        var suffix = takeoverUnknown || spoolPending || review.LossWindows > 0
            ? "，不会自动重发或续跑顺控、配方或批次，请核对现场后再用新命令执行。"
            : "。";
        yield return new("ha_takeover_review", string.Join("，", parts) + suffix);
    }
}
