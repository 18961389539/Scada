using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Alarms;
using Scada.Server.Endpoints;

namespace Scada.Server.Services;

public sealed record HandoverChecklistItem(
    string Key, string Category, string SourceType, string SourceId,
    string Title, string OriginalEvent, string LinkPath, string Owner, long DueTs, long EventTs,
    string? EventId = null, int? AreaId = null, string? DeviceName = null);

public sealed record HandoverChecklistSource(string Key, int Total, int Returned, bool Truncated, string? Error);

public sealed record HandoverChecklist(
    long GeneratedTs, long FromTs, long CutoffTs, int? AreaId,
    IReadOnlyList<HandoverChecklistItem> Items, IReadOnlyList<HandoverChecklistSource> Sources)
{
    public int Total => Sources.Sum(x => x.Total);
    public bool Truncated => Sources.Any(x => x.Truncated);
}

// 自动生成交班清单：把当前仍需要下一班接手的问题收敛成可引用的条目（原始事件 + 负责人 + 截止时间）。
// 六类来源：未恢复高优先级报警、重复报警、临时搁置、失联设备、未知命令、未完成工单。
// 每条都带 sourceType/sourceId 指向原始记录；前端/跟进事项只引用不复制。权限与区域过滤尽量下推到数据库。
public sealed class HandoverChecklistService(
    IDbContextFactory<RuntimeDbContext> runtime,
    IDbContextFactory<ConfigDbContext> factory,
    AlarmAnalyticsService analytics,
    ICollectorControl? collector = null)
{
    public const int PerCategoryLimit = 20;
    public const long DefaultWindowMs = 12 * 3_600_000L;

    public const string UnrecoveredAlarm = "unrecoveredAlarm";
    public const string RepeatedAlarm = "repeatedAlarm";
    public const string ShelvedAlarm = "shelvedAlarm";
    public const string OfflineDevice = "offlineDevice";
    public const string UnknownCommand = "unknownCommand";
    public const string OpenWorkOrder = "openWorkOrder";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string Serialize(HandoverChecklist checklist) => JsonSerializer.Serialize(checklist, Json);

    public async Task<HandoverChecklist> BuildAsync(AccessContext access, int? areaId, long fromTs, long cutoffTs,
        string? fallbackOwner, CancellationToken ct = default)
    {
        var now = ScadaTime.NowMs();
        if (cutoffTs <= 0) cutoffTs = now;
        if (fromTs <= 0 || fromTs >= cutoffTs) fromTs = cutoffTs - DefaultWindowMs;
        var owner = string.IsNullOrWhiteSpace(fallbackOwner) ? "on-duty" : Clean(fallbackOwner, 100);
        var filter = AlarmAnalyticsEndpoints.QueryFilter(access, areaId, null, null, null);
        var visibleAreas = areaId is int onlyArea ? new HashSet<int> { onlyArea } : access.AreasWith(Permission.View);

        bool AreaAllowed(int area) => visibleAreas is null || visibleAreas.Contains(area);
        bool DeviceAllowed(int deviceId) => access.Model.DeviceAreas.TryGetValue(deviceId, out var area)
            ? AreaAllowed(area) : access.HasAny(Permission.View);
        int? AreaOfAlarm(AlarmEvent row) => row.TagId is int tag ? access.Model.AreasOfTag(tag).FirstOrDefault()
            : row.DeviceId is int device ? access.Model.DeviceAreas.GetValueOrDefault(device, Area.DefaultId) : null;

        await using var runtimeDb = await runtime.CreateDbContextAsync(ct);
        await using var configDb = await factory.CreateDbContextAsync(ct);

        var all = new List<HandoverChecklistItem>();
        var sources = new List<HandoverChecklistSource>();
        async Task AddSourceAsync(string key, Func<Task<(List<HandoverChecklistItem> Items, int Total)>> load)
        {
            try
            {
                var (items, total) = await load();
                all.AddRange(items);
                sources.Add(new HandoverChecklistSource(key, total, items.Count, total > items.Count, null));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                sources.Add(new HandoverChecklistSource(key, 0, 0, false, ex.Message.Length > 300 ? ex.Message[..300] : ex.Message));
            }
        }

        await AddSourceAsync(UnrecoveredAlarm, async () =>
        {
            var q = filter.Apply(runtimeDb.AlarmEvents.AsNoTracking()
                .Where(x => !x.Simulated && x.EndTs == null && x.Level == AlarmLevel.Critical && !x.Shelved && !x.Suppressed));
            var total = await q.CountAsync(ct);
            var rows = await q.OrderBy(x => x.StartTs).ThenBy(x => x.Id).Take(PerCategoryLimit).ToListAsync(ct);
            return (rows.Select(row =>
            {
                var message = string.IsNullOrWhiteSpace(row.Message) ? $"#{row.Id}" : row.Message;
                var responseSec = Math.Clamp(row.ResponseTimeSec > 0 ? row.ResponseTimeSec : 600, 60, 86_400);
                return new HandoverChecklistItem(
                    $"alarm:{row.Id}", UnrecoveredAlarm, "alarm", row.Id.ToString(),
                    Clean(message, 200), Clean($"{message} · #{row.Id}", 500),
                    $"/alarms?state=active&simulated=false&focus={row.Id}",
                    string.IsNullOrWhiteSpace(row.AckUser) ? owner : Clean(row.AckUser, 100),
                    cutoffTs + responseSec * 1000L, row.StartTs, row.Id.ToString(), AreaOfAlarm(row));
            }).ToList(), total);
        });

        await AddSourceAsync(RepeatedAlarm, async () =>
        {
            var th = (await analytics.GetThresholdsAsync(ct)).Thresholds;
            var minCount = Math.Max(th.ChatterCount, 2);
            var q = filter.Apply(runtimeDb.AlarmEvents.AsNoTracking()
                .Where(x => !x.Simulated && x.StartTs >= fromTs && x.StartTs <= cutoffTs));
            var grouped = q.GroupBy(x => new { x.RuleId, x.TagId, x.DeviceId, x.GatewayId, x.Message })
                .Select(g => new
                {
                    g.Key.RuleId, g.Key.TagId, g.Key.DeviceId, g.Key.GatewayId, g.Key.Message,
                    Count = g.Count(), FirstTs = g.Min(x => x.StartTs), LastTs = g.Max(x => x.StartTs)
                })
                .Where(g => g.Count >= minCount);
            var total = await grouped.CountAsync(ct);
            var groups = await grouped.OrderByDescending(g => g.Count).ThenBy(g => g.Message).Take(PerCategoryLimit).ToListAsync(ct);
            var items = new List<HandoverChecklistItem>();
            foreach (var g in groups)
            {
                var ruleId = g.RuleId; var tagId = g.TagId; var deviceId = g.DeviceId; var gatewayId = g.GatewayId; var message = g.Message;
                var first = await q.Where(x => x.RuleId == ruleId && x.TagId == tagId && x.DeviceId == deviceId && x.GatewayId == gatewayId && x.Message == message)
                    .OrderBy(x => x.StartTs).ThenBy(x => x.Id).FirstAsync(ct);
                var source = AlarmSample.SourceOf(g.RuleId, g.TagId, g.DeviceId, g.GatewayId, g.Message);
                var text = string.IsNullOrWhiteSpace(g.Message) ? $"#{first.Id}" : g.Message;
                items.Add(new HandoverChecklistItem(
                    $"repeat:{source}", RepeatedAlarm, "repeatAlarm", Clean(source, 200),
                    Clean($"{text} ×{g.Count}", 200),
                    Clean($"{text} · #{first.Id} · ×{g.Count} · {g.FirstTs}–{g.LastTs}", 500),
                    $"/alarms?focus={first.Id}",
                    string.IsNullOrWhiteSpace(first.AckUser) ? owner : Clean(first.AckUser, 100),
                    cutoffTs + 3_600_000L, g.FirstTs, first.Id.ToString(), AreaOfAlarm(first), null));
            }
            return (items, total);
        });

        await AddSourceAsync(ShelvedAlarm, async () =>
        {
            var shelves = await configDb.AlarmShelves.AsNoTracking()
                .Where(x => x.ClearedTs == null && x.StartTs <= cutoffTs && x.UntilTs > cutoffTs)
                .OrderBy(x => x.UntilTs).ThenBy(x => x.Id).ToListAsync(ct);
            var ruleIds = shelves.Select(x => x.RuleId).Distinct().ToList();
            var rules = ruleIds.Count == 0 ? new Dictionary<int, (int TagId, string? Message)>()
                : await configDb.AlarmRules.AsNoTracking().Where(x => ruleIds.Contains(x.Id))
                    .Select(x => new { x.Id, x.TagId, x.Message }).ToDictionaryAsync(x => x.Id, x => (x.TagId, x.Message), ct);
            var visible = new List<(AlarmShelve Shelf, int TagId, string? Message, int Area)>();
            foreach (var shelf in shelves)
            {
                if (!rules.TryGetValue(shelf.RuleId, out var rule)) continue;
                var areas = access.Model.AreasOfTag(rule.TagId);
                if (!areas.Any(AreaAllowed) || !access.CanTag(Permission.View, rule.TagId)) continue;
                visible.Add((shelf, rule.TagId, rule.Message, areas[0]));
            }
            return (visible.Take(PerCategoryLimit).Select(x =>
            {
                var text = string.IsNullOrWhiteSpace(x.Message) ? $"#{x.Shelf.RuleId}" : x.Message!;
                return new HandoverChecklistItem(
                    $"shelf:{x.Shelf.Id}", ShelvedAlarm, "alarmShelf", x.Shelf.Id.ToString(),
                    Clean(text, 200), Clean($"{text} · {x.Shelf.Reason} · #{x.Shelf.Id}", 500),
                    "/config/rules", string.IsNullOrWhiteSpace(x.Shelf.User) ? owner : Clean(x.Shelf.User, 100),
                    x.Shelf.UntilTs, x.Shelf.StartTs, x.Shelf.Id.ToString(), x.Area);
            }).ToList(), visible.Count);
        });

        // 命令核对需要看到历史执行过的设备（即使现已停用）；失联设备只统计启用中的设备。
        var devices = await configDb.Devices.AsNoTracking()
            .Select(x => new { x.Id, x.Name, x.AreaId, x.Enabled })
            .ToDictionaryAsync(x => x.Id, x => new DeviceInfo(x.Name, x.AreaId, x.Enabled), ct);

        await AddSourceAsync(OfflineDevice, async () =>
        {
            var offline = new Dictionary<int, (string Name, int Area, string? Error, long Since)>();
            if (collector is not null)
            {
                foreach (var status in collector.GetStatuses())
                {
                    if (status.Online || !devices.TryGetValue(status.DeviceId, out var device) || !device.Enabled) continue;
                    if (!AreaAllowed(device.AreaId)) continue;
                    var since = status.LastPollTs > 0 ? status.LastPollTs : cutoffTs;
                    offline[status.DeviceId] = (device.Name, device.AreaId, status.Error, since);
                }
            }
            var health = await runtimeDb.GatewayDeviceHealth.AsNoTracking()
                .Where(x => !x.Online && (x.OfflineSinceTs != null || x.Error != null)).ToListAsync(ct);
            foreach (var row in health)
            {
                if (offline.ContainsKey(row.DeviceId) || !devices.TryGetValue(row.DeviceId, out var device) || !device.Enabled) continue;
                if (!AreaAllowed(device.AreaId)) continue;
                var since = row.OfflineSinceTs ?? (row.LastPollTs > 0 ? row.LastPollTs : cutoffTs);
                offline[row.DeviceId] = (device.Name, device.AreaId, row.Error, since);
            }
            var ordered = offline.Select(x => (Id: x.Key, x.Value.Name, x.Value.Area, x.Value.Error, x.Value.Since))
                .OrderBy(x => x.Since).ThenBy(x => x.Id).ToList();
            return (ordered.Take(PerCategoryLimit).Select(x =>
            {
                var detail = string.IsNullOrWhiteSpace(x.Error) ? $"{x.Name} · #{x.Id}" : $"{x.Name} · #{x.Id} · {x.Error}";
                return new HandoverChecklistItem(
                    $"device:{x.Id}", OfflineDevice, "device", x.Id.ToString(), Clean(x.Name, 200), Clean(detail, 500),
                    $"/config/devices?focus={x.Id}", owner, cutoffTs + 1_800_000L, x.Since, x.Id.ToString(), x.Area, Clean(x.Name, 200));
            }).ToList(), ordered.Count);
        });

        await AddSourceAsync(UnknownCommand, async () =>
        {
            var local = await runtimeDb.LocalControlCommands.AsNoTracking().Where(x => x.State == "Unknown").ToListAsync(ct);
            var gateway = await runtimeDb.GatewayCommands.AsNoTracking().Where(x => x.State == "Unknown").ToListAsync(ct);
            var rows = new List<(string Kind, Guid Id, int DeviceId, int TagId, string User, long Ts, string? Message, int? Area, string DeviceName)>();
            foreach (var row in local)
            {
                if (!devices.TryGetValue(row.DeviceId, out var device) || !AreaAllowed(device.AreaId)) continue;
                if (!DeviceAllowed(row.DeviceId)) continue;
                rows.Add(("local", row.Id, row.DeviceId, row.TagId, row.UserName, row.CompletedTs ?? row.CreatedTs, ExtractMessage(row.ResultJson), device.AreaId, device.Name));
            }
            foreach (var row in gateway)
            {
                if (!devices.TryGetValue(row.DeviceId, out var device) || !AreaAllowed(device.AreaId)) continue;
                if (!DeviceAllowed(row.DeviceId)) continue;
                rows.Add(("gateway", row.Id, row.DeviceId, row.TagId, row.UserName, row.CompletedTs ?? row.CreatedTs, ExtractMessage(row.ResultJson), device.AreaId, device.Name));
            }
            var ordered = rows.OrderByDescending(x => x.Ts).ThenBy(x => x.Id).ToList();
            var tagIds = ordered.Select(x => x.TagId).Distinct().ToList();
            var tags = tagIds.Count == 0 ? new Dictionary<int, string>()
                : await configDb.Tags.AsNoTracking().Where(x => tagIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
            return (ordered.Take(PerCategoryLimit).Select(x =>
            {
                var tagName = tags.GetValueOrDefault(x.TagId, $"#{x.TagId}");
                var detail = $"{x.DeviceName} · {tagName} · #{x.Id}" + (string.IsNullOrWhiteSpace(x.Message) ? "" : $" · {x.Message}");
                return new HandoverChecklistItem(
                    $"command:{x.Kind}:{x.Id}", UnknownCommand, "command", $"{x.Kind}:{x.Id}",
                    Clean($"{x.DeviceName} · {tagName} · #{x.Id}", 200), Clean(detail, 500),
                    "/control?tab=requests", string.IsNullOrWhiteSpace(x.User) ? owner : Clean(x.User, 100),
                    cutoffTs + 1_800_000L, x.Ts, x.Id.ToString(), x.Area, Clean(x.DeviceName, 200));
            }).ToList(), ordered.Count);
        });

        await AddSourceAsync(OpenWorkOrder, async () =>
        {
            var q = configDb.MaintenanceWorkOrders.AsNoTracking()
                .Where(x => x.Status == WorkOrderStatus.Open || x.Status == WorkOrderStatus.InProgress || x.Status == WorkOrderStatus.OnHold);
            if (areaId is int a) q = q.Where(x => x.AreaId == a);
            else if (visibleAreas is not null)
            {
                var areas = visibleAreas.ToArray();
                q = q.Where(x => areas.Contains(x.AreaId));
            }
            var total = await q.CountAsync(ct);
            var rows = await q.OrderBy(x => x.PlannedEndTs ?? long.MaxValue).ThenBy(x => x.Id).Take(PerCategoryLimit).ToListAsync(ct);
            return (rows.Select(order =>
            {
                var due = order.PlannedEndTs is > 0 ? order.PlannedEndTs.Value : cutoffTs + 86_400_000L;
                var title = string.IsNullOrWhiteSpace(order.Title) ? order.Number : $"{order.Number} · {order.Title}";
                return new HandoverChecklistItem(
                    $"workorder:{order.Id}", OpenWorkOrder, "workOrder", order.Id.ToString(),
                    Clean(title, 200), Clean($"{order.Number} · {order.Title} · {order.Status} · #{order.Id}", 500),
                    "/assets?tab=workOrders", string.IsNullOrWhiteSpace(order.Assignee) ? owner : Clean(order.Assignee, 100),
                    due, order.CreatedTs, order.Id.ToString(), order.AreaId);
            }).ToList(), total);
        });

        return new HandoverChecklist(ScadaTime.NowMs(), fromTs, cutoffTs, areaId, all, sources);
    }

    private sealed record DeviceInfo(string Name, int AreaId, bool Enabled);

    private static string Clean(string? value, int maxLength)
    {
        var text = (value ?? "").Trim();
        return text.Length > maxLength ? text[..maxLength] : text;
    }

    private static string? ExtractMessage(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("message", out var message)
                && message.ValueKind == JsonValueKind.String) return Clean(message.GetString(), 300);
            if (doc.RootElement.ValueKind == JsonValueKind.String) return Clean(doc.RootElement.GetString(), 300);
        }
        catch (JsonException) { }
        return Clean(json, 300);
    }
}
