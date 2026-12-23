using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Versioning;
using Scada.Data;

namespace Scada.Engine.IncidentReplay;

/// <summary>时间线装配结果：事件、各来源可用性、触发时的工程版本与运行上下文快照。</summary>
public sealed record IncidentTimelineBuild(
    IReadOnlyList<IncidentTimelineEvent> Events,
    IReadOnlyList<IncidentSourceStatus> Sources,
    IncidentEngineeringSnapshot Engineering);

/// <summary>
/// 把报警发生顺序、操作员操作、通信质量、配方参数、设备运行状态合并成单一时间线。
/// 每个数据源独立捕获异常：来源不可用时给出 Available=false 与明确的 MissingEvidence 事件，绝不伪造"无事件"。
/// 只读取配置库与运行库，不写任何业务表。
/// </summary>
public sealed class IncidentTimelineService
{
    private readonly IDbContextFactory<ConfigDbContext>? _config;
    private readonly IDbContextFactory<RuntimeDbContext>? _runtime;
    private readonly string _siteName;

    public IncidentTimelineService(
        IDbContextFactory<ConfigDbContext>? config = null,
        IDbContextFactory<RuntimeDbContext>? runtime = null,
        string siteName = "SCADA")
    {
        _config = config;
        _runtime = runtime;
        _siteName = siteName;
    }

    public Task<IncidentTimelineBuild> BuildAsync(
        long fromTs, long toTs, IncidentTrigger trigger, CancellationToken cancellationToken = default)
        => BuildAsync(fromTs, toTs, trigger, null, cancellationToken);

    public async Task<IncidentTimelineBuild> BuildAsync(
        long fromTs, long toTs, IncidentTrigger trigger, IReadOnlyList<IncidentTrigger>? mergedTriggers,
        CancellationToken cancellationToken = default)
    {
        var events = new List<IncidentTimelineEvent>
        {
            new(trigger.TriggerTs, "trigger", "incident-recorder",
                $"故障触发：{trigger.Reason}",
                $"来源 {trigger.Kind}" + (trigger.Operator is null ? "" : $"，操作人 {trigger.Operator}"),
                trigger.TagId, trigger.DeviceId, trigger.AlarmEventId?.ToString() ?? trigger.DowntimeEventId?.ToString())
        };
        // 冷却窗口内被合并的其他触发（如同毫秒的多条报警）保留显式合并记录，不静默丢弃。
        foreach (var merged in mergedTriggers ?? [])
        {
            var eventId = merged.AlarmEventId?.ToString() ?? merged.DowntimeEventId?.ToString() ?? "—";
            events.Add(new IncidentTimelineEvent(merged.TriggerTs, "trigger-merged", "incident-trigger",
                $"触发合并：{merged.Reason}",
                $"来源 {merged.Kind}，事件 #{eventId}，在冷却窗口内并入本次捕获，未单独生成故障包",
                merged.TagId, merged.DeviceId, eventId == "—" ? null : eventId));
        }
        var sources = new List<IncidentSourceStatus>();
        var recipes = new List<IncidentRecipeSnapshot>();
        var screens = new List<IncidentScreenSnapshot>();
        var devices = new List<IncidentDeviceSnapshot>();
        int? configVersionId = null;
        string? configSha = null;
        string? configNote = null;
        long? configTs = null;

        // 1) 报警发生顺序（含窗口前已触发、窗口内未恢复的报警，保证首发不被漏掉）
        await CollectAsync(events, sources, "alarm-events", async () =>
        {
            if (_runtime is null) throw new InvalidOperationException("运行库未配置");
            await using var db = await _runtime.CreateDbContextAsync(cancellationToken);
            var alarms = await db.AlarmEvents.AsNoTracking()
                .Where(x => (x.StartTs >= fromTs && x.StartTs <= toTs) || (x.StartTs < fromTs && x.EndTs != null && x.EndTs >= fromTs))
                .OrderBy(x => x.StartTs).ThenBy(x => x.Id)
                .Take(500)
                .ToListAsync(cancellationToken);
            foreach (var a in alarms)
            {
                events.Add(new IncidentTimelineEvent(a.StartTs, "alarm", "alarm-engine",
                    $"[{a.Level}] {a.Message}",
                    $"报警 #{a.Id} 触发" + (a.FirstOut ? "（片段首出）" : "") + (a.FirstUp ? "（设备首出）" : "") +
                    (a.Suppressed ? "（被抑制）" : "") + (a.Simulated ? "（仿真）" : ""),
                    a.TagId, a.DeviceId, a.Id.ToString()));
                if (a.AckTs is long ackTs && ackTs >= fromTs && ackTs <= toTs)
                    events.Add(new IncidentTimelineEvent(ackTs, "alarm-ack", "alarm-service",
                        $"报警确认：{a.Message}", $"报警 #{a.Id} 由 {a.AckUser ?? "未知"} 确认",
                        a.TagId, a.DeviceId, a.Id.ToString()));
                if (a.EndTs is long endTs && endTs >= fromTs && endTs <= toTs)
                    events.Add(new IncidentTimelineEvent(endTs, "alarm-recover", "alarm-engine",
                        $"报警恢复：{a.Message}", $"报警 #{a.Id} 结束", a.TagId, a.DeviceId, a.Id.ToString()));
            }
        }, cancellationToken);

        // 2) 操作员操作记录（含写值、控制、确认、配方下发等全部审计）
        await CollectAsync(events, sources, "operation-log", async () =>
        {
            if (_runtime is null) throw new InvalidOperationException("运行库未配置");
            await using var db = await _runtime.CreateDbContextAsync(cancellationToken);
            var logs = await db.OperationLogs.AsNoTracking()
                .Where(x => x.Ts >= fromTs && x.Ts <= toTs)
                .OrderBy(x => x.Ts).ThenBy(x => x.Id)
                .Take(1000)
                .ToListAsync(cancellationToken);
            foreach (var log in logs)
                events.Add(new IncidentTimelineEvent(log.Ts, "operator-action", log.Source ?? "operation-log",
                    $"{log.Action}：{log.UserName}",
                    (log.Result is { Length: > 0 } ? $"结果 {log.Result}；" : "") +
                    (log.TargetType is null ? "" : $"对象 {log.TargetType}/{log.TargetId}；") +
                    (log.Reason is null ? "" : $"原因 {log.Reason}"),
                    log.TagId, RefId: log.CommandId ?? log.Id.ToString()));
        }, cancellationToken);

        // 3) 设备运行状态与停机事件
        await CollectAsync(events, sources, "downtime-events", async () =>
        {
            if (_runtime is null) throw new InvalidOperationException("运行库未配置");
            await using var db = await _runtime.CreateDbContextAsync(cancellationToken);
            var stops = await db.DowntimeEvents.AsNoTracking()
                .Where(x => (x.StartTs >= fromTs && x.StartTs <= toTs) || (x.EndTs != null && x.EndTs >= fromTs && x.EndTs <= toTs))
                .OrderBy(x => x.StartTs).ThenBy(x => x.Id)
                .Take(200)
                .ToListAsync(cancellationToken);
            foreach (var s in stops)
                events.Add(new IncidentTimelineEvent(s.StartTs, "equipment-stop", "oee",
                    $"产线 #{s.LineId} 停机（{s.State}）",
                    $"来源 {s.Source}" + (s.Note is null ? "" : $"；{s.Note}"),
                    RefId: s.Id.ToString()));
        }, cancellationToken);

        // 4) 通信质量：仅使用可核验的持久化证据（诊断类报警、采集路径切换、命令未知结果）。
        //    采样周期级毫秒延迟未持久化，不伪造曲线，并给出明确覆盖说明。
        await CollectAsync(events, sources, "communication-quality", async () =>
        {
            if (_runtime is null) throw new InvalidOperationException("运行库未配置");
            await using var db = await _runtime.CreateDbContextAsync(cancellationToken);
            var diagnostics = await db.AlarmEvents.AsNoTracking()
                .Where(x => x.Category == AlarmCategory.Diagnostic && x.StartTs >= fromTs && x.StartTs <= toTs)
                .OrderBy(x => x.StartTs).ThenBy(x => x.Id)
                .Take(200)
                .ToListAsync(cancellationToken);
            foreach (var d in diagnostics)
                events.Add(new IncidentTimelineEvent(d.StartTs, "communication", "device-diagnostics",
                    d.Message, $"诊断报警 #{d.Id}", d.TagId, d.DeviceId, d.Id.ToString()));
            var paths = await db.DeviceAcquisitionStates.AsNoTracking()
                .Where(x => x.ChangedTs >= fromTs && x.ChangedTs <= toTs)
                .OrderBy(x => x.ChangedTs)
                .Take(100)
                .ToListAsync(cancellationToken);
            foreach (var p in paths)
                events.Add(new IncidentTimelineEvent(p.ChangedTs, "communication", "acquisition-path",
                    $"设备 #{p.DeviceId} 采集路径切换至 {p.ActivePath}", p.Reason ?? "", DeviceId: p.DeviceId));
            var commands = await db.LocalControlCommands.AsNoTracking()
                .Where(x => x.CreatedTs >= fromTs && x.CreatedTs <= toTs)
                .OrderBy(x => x.CreatedTs)
                .Take(200)
                .ToListAsync(cancellationToken);
            foreach (var c in commands.Where(x => x.State is "Unknown" or "Failed" or "NotSent"))
                events.Add(new IncidentTimelineEvent(c.CreatedTs, "communication", "local-command-ledger",
                    $"命令 #{c.Id} 结果未知/失败", $"结果 {c.State}；{c.ResultJson ?? ""}", c.TagId, c.DeviceId, c.Id.ToString()));
            events.Add(new IncidentTimelineEvent(toTs, "precision-note", "incident-recorder",
                "通信质量口径说明",
                "仅含已持久化的诊断报警、采集路径切换与命令失败证据；采样周期级延迟与丢包率未持久化，本包不虚构该曲线。",
                MissingEvidence: true));
        }, cancellationToken);

        // 5) 配方下发与参数 + 工程版本 + 画面版本 + 设备清单
        await CollectAsync(events, sources, "engineering-snapshot", async () =>
        {
            if (_config is null) throw new InvalidOperationException("配置库未配置");
            await using var cfg = await _config.CreateDbContextAsync(cancellationToken);
            var cv = await cfg.ConfigVersions.AsNoTracking()
                .Where(x => x.CreatedTs <= toTs)
                .OrderByDescending(x => x.CreatedTs).ThenByDescending(x => x.Id)
                .FirstOrDefaultAsync(cancellationToken);
            configVersionId = cv?.Id;
            configSha = cv?.ContentSha256;
            configNote = cv?.Note;
            configTs = cv?.CreatedTs;

            var currentScreens = await cfg.ProcessScreenVersions.AsNoTracking()
                .Where(x => x.PublishedTs <= toTs)
                .OrderByDescending(x => x.PublishedTs).ThenByDescending(x => x.Id)
                .ToListAsync(cancellationToken);
            foreach (var g in currentScreens.GroupBy(x => x.ScreenId))
            {
                var v = g.First();
                screens.Add(new IncidentScreenSnapshot(v.ScreenId, v.Name, v.Id, v.Revision.ToString()));
            }
            var dev = await cfg.Devices.AsNoTracking().OrderBy(x => x.Id).Take(500).ToListAsync(cancellationToken);
            foreach (var d in dev)
                devices.Add(new IncidentDeviceSnapshot(d.Id, d.Name, d.Protocol.ToString(),
                    d.ChannelId is null ? $"{d.Host}:{d.Port}" : $"channel:{d.ChannelId}", null, null));

            if (_runtime is not null)
            {
                await using var rt = await _runtime.CreateDbContextAsync(cancellationToken);
                var downloads = await rt.RecipeDownloads.AsNoTracking()
                    .Where(x => x.CreatedTs >= fromTs && x.CreatedTs <= toTs)
                    .OrderBy(x => x.CreatedTs).ThenBy(x => x.Id)
                    .Take(100)
                    .ToListAsync(cancellationToken);
                var recipeIds = downloads.Select(x => x.RecipeId).Distinct().ToArray();
                var versions = recipeIds.Length == 0
                    ? []
                    : await cfg.RecipeVersions.AsNoTracking()
                        .Where(x => recipeIds.Contains(x.RecipeId))
                        .OrderByDescending(x => x.Version)
                        .ToListAsync(cancellationToken);
                var recipeNames = recipeIds.Length == 0
                    ? new Dictionary<int, string>()
                    : await cfg.Recipes.AsNoTracking().Where(x => recipeIds.Contains(x.Id))
                        .ToDictionaryAsync(x => x.Id, x => x.Name, cancellationToken);
                foreach (var dl in downloads)
                {
                    var ver = versions.FirstOrDefault(x => x.RecipeId == dl.RecipeId && x.Version == dl.Version);
                    var parameters = ParseRecipeValues(ver?.ValuesJson);
                    recipes.Add(new IncidentRecipeSnapshot(dl.RecipeId,
                        recipeNames.GetValueOrDefault(dl.RecipeId, dl.RecipeName),
                        ver?.Id, dl.Version.ToString(), parameters));
                    events.Add(new IncidentTimelineEvent(dl.CreatedTs, "recipe", "recipe-service",
                        $"配方下发：{dl.RecipeName} v{dl.Version}",
                        $"状态 {dl.Status}，已写入 {dl.Written} 项" +
                        (parameters.Count > 0 ? "；参数 " + string.Join("，", parameters.Select(x => $"{x.Key}={x.Value}")) : ""),
                        RefId: dl.Id.ToString()));
                }
            }
        }, cancellationToken);

        var engineering = new IncidentEngineeringSnapshot(
            ProductVersion.Current, _siteName, configVersionId, configSha, configNote, configTs,
            recipes, screens, devices);

        events.Sort(static (a, b) =>
        {
            var c = a.Ts.CompareTo(b.Ts);
            return c != 0 ? c : string.CompareOrdinal(a.Kind, b.Kind);
        });
        return new IncidentTimelineBuild(events, sources, engineering);
    }

    private static async Task CollectAsync(
        List<IncidentTimelineEvent> events, List<IncidentSourceStatus> sources,
        string source, Func<Task> action, CancellationToken cancellationToken)
    {
        try
        {
            await action();
            sources.Add(new IncidentSourceStatus(source, true));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            sources.Add(new IncidentSourceStatus(source, false, ex.Message));
            events.Add(new IncidentTimelineEvent(0, "data-gap", "incident-timeline",
                $"时间线来源不可用：{source}", ex.Message, MissingEvidence: true));
        }
    }

    private static Dictionary<string, string> ParseRecipeValues(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new Dictionary<string, string>();
        try
        {
            var values = JsonSerializer.Deserialize<List<RecipeValue>>(json);
            return values is null
                ? new Dictionary<string, string>()
                : values.ToDictionary(x => x.Key, x => x.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        catch (JsonException)
        {
            return new Dictionary<string, string>();
        }
    }
}
