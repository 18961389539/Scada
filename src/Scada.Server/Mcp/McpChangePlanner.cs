using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Data;
using Scada.Engine.Control;
using Scada.Server.Services;
using static Scada.Server.Mcp.McpActors;

namespace Scada.Server.Mcp;

public sealed record McpChangePlan(
    string TargetType,
    string? TargetId,
    string ObjectVersion,
    string Summary,
    JsonObject Impact,
    JsonArray Diff);

// 变更工具预览的内容全部来自数据库当前状态与入参：影响（impact）说清楚会动到什么，
// 差异（diff）逐字段列出旧值→新值，objectVersion 是对象当前状态的摘要，确认时重新计算并比对，
// 任何版本变化（别人改过、状态变化）都会让旧预览失效。
internal static class McpChangePlanner
{
    public static async Task<McpChangePlan> PlanAsync(IServiceProvider services, string tool, JsonObject args, CancellationToken ct)
    {
        McpToolTiers.AssertChangeEligible(tool);
        var configFactory = services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        var runtimeFactory = services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
        return tool switch
        {
            "confirm_downtime" => await ConfirmDowntime(runtimeFactory, args, ct),
            "save_report_template" => await SaveReportTemplate(configFactory, args, ct),
            "generate_report" => await GenerateReport(configFactory, args, ct),

            "create_area" => await CreateArea(configFactory, args, ct),
            "update_area" => await UpdateArea(configFactory, args, ct),
            "delete_area" => await DeleteArea(configFactory, args, ct),
            "create_device" => await CreateDevice(configFactory, args, ct),
            "update_device" => await UpdateDevice(configFactory, args, ct),
            "delete_device" => await DeleteDevice(configFactory, args, ct),
            "create_tag" => await CreateTag(configFactory, args, ct),
            "update_tag" => await UpdateTag(configFactory, args, ct),
            "delete_tag" => await DeleteTag(configFactory, args, ct),
            "create_alarm_rule" => await CreateAlarmRule(configFactory, args, ct),
            "update_alarm_rule" => await UpdateAlarmRule(configFactory, args, ct),
            "delete_alarm_rule" => await DeleteAlarmRule(configFactory, args, ct),

            "create_screen" => CreateScreen(args),
            "save_screen_draft" => await SaveScreenDraft(configFactory, args, ct),
            "publish_screen" => await PublishScreen(configFactory, args, ct),
            "save_hmi_layout" => await SaveHmiLayout(configFactory, args, ct),
            "publish_hmi_layout" => await PublishHmiLayout(configFactory, args, ct),
            "save_object_template" => await SaveObjectTemplate(configFactory, args, ct),
            "publish_object_template" => await PublishObjectTemplate(configFactory, args, ct),

            "acknowledge_alarm" => await AcknowledgeAlarm(runtimeFactory, args, ct),
            "annotate_alarm" => await AnnotateAlarm(runtimeFactory, args, ct),
            "shelve_alarm_rule" => await ShelveAlarmRule(configFactory, args, ct),
            "unshelve_alarm_rule" => await UnshelveAlarmRule(configFactory, args, ct),
            "write_tag_value" => await WriteTagValue(services, configFactory, args, ct),
            "write_tag_text" => await WriteTagText(configFactory, args, ct),
            "start_control_sequence" => await StartControlSequence(configFactory, runtimeFactory, args, ct),
            "abort_control_sequence" => await AbortControlSequence(runtimeFactory, args, ct),
            "apply_recipe" => await ApplyRecipe(services, configFactory, args, ct),
            "set_device_control_mode" => await SetDeviceControlMode(configFactory, runtimeFactory, args, ct),
            "place_control_lockout" => await PlaceControlLockout(configFactory, runtimeFactory, args, ct),
            "remove_control_lockout" => await RemoveControlLockout(runtimeFactory, args, ct),
            "reconnect_device" => await ReconnectDevice(configFactory, args, ct),
            _ => throw new McpToolException(McpErrorCodes.InvalidArgument, $"Unknown change tool: {tool}")
        };
    }

    // ---------- 生产记录写 ----------

    private static async Task<McpChangePlan> ConfirmDowntime(
        IDbContextFactory<RuntimeDbContext> factory, JsonObject args, CancellationToken ct)
    {
        var id = RequireLong(args, "downtimeId");
        var reasonId = OptionalInt(args, "reasonId");
        if (reasonId is <= 0) throw new McpToolException(McpErrorCodes.InvalidArgument, "reasonId must be positive.");
        var note = OptionalString(args, "note");
        await using var runtime = await factory.CreateDbContextAsync(ct);
        var row = await runtime.DowntimeEvents.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new McpToolException(McpErrorCodes.NotFound, "Downtime event does not exist.");
        var snapshot = SnapshotOf(row, "Id", "LineId", "StartTs", "EndTs", "ReasonId", "State", "Confirmed", "Source", "Note", "UpdatedTs");
        var b = new PlanBuilder("DowntimeEvent", id.ToString(), $"downtime:{HashJson(snapshot)}",
            $"Confirm downtime #{id} on line #{row.LineId}; {(row.Confirmed ? "already confirmed" : "schedules an OEE rollup rebuild from the event start")}.");
        b.AddDiff("confirmed", row.Confirmed, true);
        if (reasonId is not null) b.AddDiff("reasonId", row.ReasonId, reasonId.Value);
        if (note is not null) b.AddDiff("note", row.Note, note);
        b.Impact["action"] = "confirm";
        b.Impact["downtimeId"] = id;
        b.Impact["lineId"] = row.LineId;
        b.Impact["alreadyConfirmed"] = row.Confirmed;
        b.Impact["affectsOeeRollup"] = !row.Confirmed;
        b.Impact["rollupFromTs"] = row.Confirmed ? null : row.StartTs;
        return b.Build();
    }

    private static async Task<McpChangePlan> SaveReportTemplate(
        IDbContextFactory<ConfigDbContext> factory, JsonObject args, CancellationToken ct)
    {
        var name = RequireString(args, "name");
        var areaId = RequireInt(args, "areaId");
        var templateId = OptionalInt(args, "templateId");
        if (templateId is <= 0) throw new McpToolException(McpErrorCodes.InvalidArgument, "templateId must be positive.");
        var revision = OptionalLong(args, "revision") ?? 0;
        await using var db = await factory.CreateDbContextAsync(ct);
        ReportTemplate? row = null;
        PlanBuilder b;
        if (templateId is int tid)
        {
            row = await db.ReportTemplates.AsNoTracking().SingleOrDefaultAsync(x => x.Id == tid, ct)
                ?? throw new McpToolException(McpErrorCodes.NotFound, "Report template does not exist.");
            var before = SnapshotOf(row, "Name", "Period", "AreaId", "ShiftStarts", "ColumnsJson",
                "ScheduleEnabled", "ScheduleDelayMin", "EmailChannelId", "EmailRecipients", "Revision");
            b = new PlanBuilder("ReportTemplate", tid.ToString(), $"rev:{row.Revision}|{HashJson(before)}",
                $"Update report template #{tid} ({row.Name}) at revision {row.Revision}" +
                (revision == row.Revision ? "." : $"; supplied revision {revision} conflicts with current revision."));
            b.AddDiff("name", before["name"], JsonNode.Parse(JsonSerializer.Serialize(name, McpEndpoints.Json)));
            b.AddDiff("period", before["period"], CloneArg(args, "period"));
            b.AddDiff("areaId", before["areaId"], JsonValue.Create(areaId));
            b.AddDiff("shiftStarts", before["shiftStarts"], CloneArg(args, "shiftStarts"));
            b.AddDiff("columns", ColumnsDigest(row.ColumnsJson), ColumnsDigest(CloneArg(args, "columns")));
            b.AddDiff("scheduleEnabled", before["scheduleEnabled"], CloneArg(args, "scheduleEnabled"));
            b.AddDiff("scheduleDelayMin", before["scheduleDelayMin"], CloneArg(args, "scheduleDelayMin"));
            b.AddDiff("emailChannelId", before["emailChannelId"], CloneArg(args, "emailChannelId"));
            b.AddDiff("emailRecipients", before["emailRecipients"], CloneArg(args, "emailRecipients"));
            b.Impact["action"] = "update";
            b.Impact["revisionMatches"] = revision == row.Revision;
            b.Impact["currentRevision"] = row.Revision;
        }
        else
        {
            var after = new JsonObject
            {
                ["name"] = name,
                ["period"] = CloneArg(args, "period")?.DeepClone(),
                ["areaId"] = areaId,
                ["shiftStarts"] = CloneArg(args, "shiftStarts")?.DeepClone(),
                ["columns"] = ColumnsDigest(CloneArg(args, "columns")),
                ["scheduleEnabled"] = CloneArg(args, "scheduleEnabled")?.DeepClone(),
                ["scheduleDelayMin"] = CloneArg(args, "scheduleDelayMin")?.DeepClone(),
                ["emailChannelId"] = CloneArg(args, "emailChannelId")?.DeepClone(),
                ["emailRecipients"] = CloneArg(args, "emailRecipients")?.DeepClone()
            };
            b = new PlanBuilder("ReportTemplate", null, $"new|{HashJson(after)}", $"Create report template {name}.");
            AddCreateDiff(b, after);
            b.Impact["action"] = "create";
        }
        b.Impact["templateId"] = templateId;
        b.Impact["name"] = name;
        b.Impact["period"] = CloneArg(args, "period")?.DeepClone();
        b.Impact["areaId"] = areaId;
        b.Impact["scheduleEnabled"] = CloneArg(args, "scheduleEnabled")?.DeepClone();
        b.Impact["scheduleChangesApplyToFuturePeriods"] = true;
        b.Impact["columns"] = ColumnsDigest(CloneArg(args, "columns"));
        return b.Build();
    }

    private static async Task<McpChangePlan> GenerateReport(
        IDbContextFactory<ConfigDbContext> factory, JsonObject args, CancellationToken ct)
    {
        var templateId = RequireInt(args, "templateId");
        var at = OptionalLong(args, "at");
        if (at is < 0) throw new McpToolException(McpErrorCodes.InvalidArgument, "at must be non-negative Unix milliseconds.");
        await using var db = await factory.CreateDbContextAsync(ct);
        var row = await db.ReportTemplates.AsNoTracking().SingleOrDefaultAsync(x => x.Id == templateId, ct)
            ?? throw new McpToolException(McpErrorCodes.NotFound, "Report template does not exist.");
        var snapshot = SnapshotOf(row, "Id", "Name", "Period", "AreaId", "ShiftStarts", "ColumnsJson", "Revision");
        var b = new PlanBuilder("ReportTemplate", templateId.ToString(), $"rev:{row.Revision}|{HashJson(snapshot)}",
            $"Generate a report from template #{templateId} ({row.Name}) and append an immutable archive version.");
        b.ForceDiff("action", null, JsonValue.Create("generate"));
        b.ForceDiff("templateRevision", row.Revision, row.Revision);
        b.ForceDiff("period", row.Period.ToString(), row.Period.ToString());
        b.ForceDiff("at", null, at is long anchor ? anchor : "previous complete period");
        b.Impact["action"] = "generate";
        b.Impact["templateId"] = templateId;
        b.Impact["templateName"] = row.Name;
        b.Impact["templateRevision"] = row.Revision;
        b.Impact["period"] = row.Period.ToString();
        b.Impact["areaId"] = row.AreaId;
        b.Impact["createsImmutableArchiveVersion"] = true;
        return b.Build();
    }

    // ---------- 主数据修改 ----------

    private static readonly string[] AreaFields = ["Name", "Description", "Revision"];
    private static readonly string[] DeviceFields =
    [
        "Name", "Protocol", "Host", "Port", "StationNumber", "ByteOrder", "PollIntervalMs", "TimeoutMs", "Enabled",
        "AreaId", "SerialPort", "BaudRate", "DataBits", "Parity", "StopBits", "Cpu", "Rack", "Slot",
        "OpcEndpointUrl", "OpcSecurityMode", "OpcSecurityPolicy", "OpcUserName", "ProtocolOptions", "ChannelId",
        "SimulationEnabled", "Critical", "Revision"
    ];
    private static readonly string[] TagFields =
    [
        "Name", "DeviceId", "AreaId", "Kind", "Area", "DataType", "Address", "NodeId", "DbNumber", "BitOffset",
        "Scale", "Offset", "Unit", "Description", "Writable", "ArchiveMode", "Deadband", "ArchivePeriodSec",
        "MinValue", "MaxValue", "ScanRateMs", "TextLength", "CalculationRevision"
    ];
    private static readonly string[] AlarmRuleFields =
    [
        "Key", "TagId", "Type", "ActiveWhen", "Threshold", "Level", "Category", "Consequence", "ResponseTimeSec",
        "AutoPriority", "Revision", "DelaySec", "RecoverDeadband", "Enabled", "Message", "Cause", "Action",
        "BitIndex", "Expression", "OffDelaySec", "SuppressTagId", "SuppressMode", "OutOfService", "OutOfServiceReason"
    ];

    private static async Task<McpChangePlan> CreateArea(IDbContextFactory<ConfigDbContext> factory, JsonObject args, CancellationToken ct)
    {
        var name = RequireString(args, "name");
        await using var db = await factory.CreateDbContextAsync(ct);
        var existing = await db.Areas.AsNoTracking().CountAsync(ct);
        var after = new JsonObject { ["name"] = name, ["description"] = CloneArg(args, "description")?.DeepClone() };
        var b = new PlanBuilder("Area", null, $"new|{HashJson(after)}", $"Create area {name}.");
        AddCreateDiff(b, after);
        b.Impact["action"] = "create";
        b.Impact["entity"] = "Area";
        b.Impact["runtimeReload"] = true;
        b.Impact["existingAreas"] = existing;
        return b.Build();
    }

    private static async Task<McpChangePlan> UpdateArea(IDbContextFactory<ConfigDbContext> factory, JsonObject args, CancellationToken ct)
    {
        var id = RequireInt(args, "areaId");
        await using var db = await factory.CreateDbContextAsync(ct);
        var row = await db.Areas.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new McpToolException(McpErrorCodes.NotFound, "Area does not exist.");
        var before = SnapshotOf(row, AreaFields);
        var b = new PlanBuilder("Area", id.ToString(), $"rev:{row.Revision}|{HashJson(before)}",
            $"Update area #{id} ({row.Name}).");
        AddMergedDiff(b, before, args, AreaFields);
        b.Impact["action"] = "update";
        b.Impact["entity"] = "Area";
        b.Impact["areaId"] = id;
        b.Impact["runtimeReload"] = true;
        return b.Build();
    }

    private static async Task<McpChangePlan> DeleteArea(IDbContextFactory<ConfigDbContext> factory, JsonObject args, CancellationToken ct)
    {
        var id = RequireInt(args, "areaId");
        await using var db = await factory.CreateDbContextAsync(ct);
        var row = await db.Areas.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new McpToolException(McpErrorCodes.NotFound, "Area does not exist.");
        var before = SnapshotOf(row, AreaFields);
        var b = new PlanBuilder("Area", id.ToString(), $"rev:{row.Revision}|{HashJson(before)}",
            $"Delete area #{id} ({row.Name}).");
        AddDeleteDiff(b, before);
        b.Impact["action"] = "delete";
        b.Impact["entity"] = "Area";
        b.Impact["areaId"] = id;
        b.Impact["devices"] = await db.Devices.AsNoTracking().CountAsync(x => x.AreaId == id, ct);
        b.Impact["tagsInArea"] = await db.Tags.AsNoTracking().CountAsync(x => x.AreaId == id, ct);
        b.Impact["runtimeReload"] = true;
        return b.Build();
    }

    private static async Task<McpChangePlan> CreateDevice(IDbContextFactory<ConfigDbContext> factory, JsonObject args, CancellationToken ct)
    {
        var name = RequireString(args, "name");
        await using var db = await factory.CreateDbContextAsync(ct);
        var areaId = OptionalInt(args, "areaId");
        if (areaId is int aid)
        {
            if (aid <= 0) throw new McpToolException(McpErrorCodes.InvalidArgument, "areaId must be positive.");
            if (!await db.Areas.AsNoTracking().AnyAsync(x => x.Id == aid, ct))
                throw new McpToolException(McpErrorCodes.NotFound, "Area does not exist.");
        }
        var after = SafeArgs(args, "requestId", "opcPassword", "clearOpcPassword");
        var b = new PlanBuilder("Device", null, $"new|{HashJson(after)}", $"Create device {name}.");
        AddCreateDiff(b, after);
        b.Impact["action"] = "create";
        b.Impact["entity"] = "Device";
        b.Impact["areaId"] = areaId ?? Area.DefaultId;
        b.Impact["runtimeReload"] = true;
        if (args.ContainsKey("opcPassword"))
            b.Impact["opcPasswordChanged"] = true;
        return b.Build();
    }

    private static async Task<McpChangePlan> UpdateDevice(IDbContextFactory<ConfigDbContext> factory, JsonObject args, CancellationToken ct)
    {
        var id = RequireInt(args, "deviceId");
        await using var db = await factory.CreateDbContextAsync(ct);
        var row = await db.Devices.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new McpToolException(McpErrorCodes.NotFound, "Device does not exist.");
        var before = SnapshotOf(row, DeviceFields);
        var b = new PlanBuilder("Device", id.ToString(), $"rev:{row.Revision}|{HashJson(before)}",
            $"Update device #{id} ({row.Name}).");
        AddMergedDiff(b, before, args, DeviceFields);
        if (args.ContainsKey("opcPassword") && args["opcPassword"] is not null)
            b.ForceDiff("opcPassword", "***", "***");
        else if (OptionalBool(args, "clearOpcPassword") == true)
            b.ForceDiff("opcPassword", "***", null);
        var revision = OptionalLong(args, "revision");
        b.Impact["action"] = "update";
        b.Impact["entity"] = "Device";
        b.Impact["deviceId"] = id;
        b.Impact["runtimeReload"] = true;
        b.Impact["revisionMatches"] = revision is null || revision == row.Revision;
        return b.Build();
    }

    private static async Task<McpChangePlan> DeleteDevice(IDbContextFactory<ConfigDbContext> factory, JsonObject args, CancellationToken ct)
    {
        var id = RequireInt(args, "deviceId");
        await using var db = await factory.CreateDbContextAsync(ct);
        var row = await db.Devices.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new McpToolException(McpErrorCodes.NotFound, "Device does not exist.");
        var before = SnapshotOf(row, DeviceFields);
        var b = new PlanBuilder("Device", id.ToString(), $"rev:{row.Revision}|{HashJson(before)}",
            $"Delete device #{id} ({row.Name}).");
        AddDeleteDiff(b, before);
        b.Impact["action"] = "delete";
        b.Impact["entity"] = "Device";
        b.Impact["deviceId"] = id;
        b.Impact["tags"] = await db.Tags.AsNoTracking().CountAsync(x => x.DeviceId == id, ct);
        b.Impact["objectInstances"] = await db.ObjectInstances.AsNoTracking().CountAsync(x => x.DeviceId == id, ct);
        b.Impact["runtimeReload"] = true;
        return b.Build();
    }

    private static async Task<McpChangePlan> CreateTag(IDbContextFactory<ConfigDbContext> factory, JsonObject args, CancellationToken ct)
    {
        var deviceId = RequireInt(args, "deviceId");
        var name = RequireString(args, "name");
        await using var db = await factory.CreateDbContextAsync(ct);
        var device = await db.Devices.AsNoTracking().SingleOrDefaultAsync(x => x.Id == deviceId, ct)
            ?? throw new McpToolException(McpErrorCodes.NotFound, "Device does not exist.");
        var after = SafeArgs(args, "requestId");
        var b = new PlanBuilder("Tag", null, $"new|{HashJson(after)}", $"Create tag {name} on device #{deviceId} ({device.Name}).");
        AddCreateDiff(b, after);
        b.Impact["action"] = "create";
        b.Impact["entity"] = "Tag";
        b.Impact["deviceId"] = deviceId;
        b.Impact["areaId"] = device.AreaId;
        b.Impact["runtimeReload"] = true;
        return b.Build();
    }

    private static async Task<McpChangePlan> UpdateTag(IDbContextFactory<ConfigDbContext> factory, JsonObject args, CancellationToken ct)
    {
        var id = RequireInt(args, "tagId");
        await using var db = await factory.CreateDbContextAsync(ct);
        var row = await db.Tags.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new McpToolException(McpErrorCodes.NotFound, "Tag does not exist.");
        var before = SnapshotOf(row, TagFields);
        var b = new PlanBuilder("Tag", id.ToString(), $"rev:{row.CalculationRevision}|{HashJson(before)}",
            $"Update tag #{id} ({row.Name}).");
        AddMergedDiff(b, before, args, TagFields);
        var revision = OptionalLong(args, "revision");
        b.Impact["action"] = "update";
        b.Impact["entity"] = "Tag";
        b.Impact["tagId"] = id;
        b.Impact["deviceId"] = OptionalInt(args, "deviceId") ?? row.DeviceId;
        b.Impact["runtimeReload"] = true;
        b.Impact["revisionMatches"] = revision is null || revision == row.CalculationRevision;
        return b.Build();
    }

    private static async Task<McpChangePlan> DeleteTag(IDbContextFactory<ConfigDbContext> factory, JsonObject args, CancellationToken ct)
    {
        var id = RequireInt(args, "tagId");
        await using var db = await factory.CreateDbContextAsync(ct);
        var row = await db.Tags.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new McpToolException(McpErrorCodes.NotFound, "Tag does not exist.");
        var before = SnapshotOf(row, TagFields);
        var b = new PlanBuilder("Tag", id.ToString(), $"rev:{row.CalculationRevision}|{HashJson(before)}",
            $"Delete tag #{id} ({row.Name}).");
        AddDeleteDiff(b, before);
        b.Impact["action"] = "delete";
        b.Impact["entity"] = "Tag";
        b.Impact["tagId"] = id;
        b.Impact["alarmRules"] = await db.AlarmRules.AsNoTracking().CountAsync(x => x.TagId == id, ct);
        b.Impact["calculationDependencies"] = await db.TagDependencies.AsNoTracking().CountAsync(x => x.InputTagId == id, ct);
        b.Impact["runtimeReload"] = true;
        return b.Build();
    }

    private static async Task<McpChangePlan> CreateAlarmRule(IDbContextFactory<ConfigDbContext> factory, JsonObject args, CancellationToken ct)
    {
        var tagId = RequireInt(args, "tagId");
        await using var db = await factory.CreateDbContextAsync(ct);
        var tag = await db.Tags.AsNoTracking().SingleOrDefaultAsync(x => x.Id == tagId, ct)
            ?? throw new McpToolException(McpErrorCodes.NotFound, "Tag does not exist.");
        var after = SafeArgs(args, "requestId");
        var b = new PlanBuilder("AlarmRule", null, $"new|{HashJson(after)}", $"Create alarm rule on tag #{tagId} ({tag.Name}).");
        AddCreateDiff(b, after);
        b.Impact["action"] = "create";
        b.Impact["entity"] = "AlarmRule";
        b.Impact["tagId"] = tagId;
        b.Impact["level"] = CloneArg(args, "level")?.DeepClone();
        b.Impact["runtimeReload"] = true;
        return b.Build();
    }

    private static async Task<McpChangePlan> UpdateAlarmRule(IDbContextFactory<ConfigDbContext> factory, JsonObject args, CancellationToken ct)
    {
        var id = RequireInt(args, "ruleId");
        await using var db = await factory.CreateDbContextAsync(ct);
        var row = await db.AlarmRules.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new McpToolException(McpErrorCodes.NotFound, "Alarm rule does not exist.");
        var before = SnapshotOf(row, AlarmRuleFields);
        var b = new PlanBuilder("AlarmRule", id.ToString(), $"rev:{row.Revision}|{HashJson(before)}",
            $"Update alarm rule #{id} ({row.Key}).");
        AddMergedDiff(b, before, args, AlarmRuleFields);
        var revision = OptionalLong(args, "revision");
        b.Impact["action"] = "update";
        b.Impact["entity"] = "AlarmRule";
        b.Impact["ruleId"] = id;
        b.Impact["tagId"] = OptionalInt(args, "tagId") ?? row.TagId;
        b.Impact["runtimeReload"] = true;
        b.Impact["revisionMatches"] = revision is null || revision == row.Revision;
        return b.Build();
    }

    private static async Task<McpChangePlan> DeleteAlarmRule(IDbContextFactory<ConfigDbContext> factory, JsonObject args, CancellationToken ct)
    {
        var id = RequireInt(args, "ruleId");
        await using var db = await factory.CreateDbContextAsync(ct);
        var row = await db.AlarmRules.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new McpToolException(McpErrorCodes.NotFound, "Alarm rule does not exist.");
        var before = SnapshotOf(row, AlarmRuleFields);
        var b = new PlanBuilder("AlarmRule", id.ToString(), $"rev:{row.Revision}|{HashJson(before)}",
            $"Delete alarm rule #{id} ({row.Key}).");
        AddDeleteDiff(b, before);
        b.Impact["action"] = "delete";
        b.Impact["entity"] = "AlarmRule";
        b.Impact["ruleId"] = id;
        b.Impact["tagId"] = row.TagId;
        b.Impact["runtimeReload"] = true;
        return b.Build();
    }

    // ---------- 工程发布 ----------

    private static McpChangePlan CreateScreen(JsonObject args)
    {
        var name = RequireString(args, "name");
        var areaId = OptionalInt(args, "areaId");
        if (areaId is <= 0) throw new McpToolException(McpErrorCodes.InvalidArgument, "areaId must be positive.");
        var b = new PlanBuilder("ProcessScreen", null, $"new|{HashJson(new JsonObject { ["name"] = name, ["areaId"] = areaId })}",
            $"Create screen draft {name}; drafts do not affect the operator HMI.");
        b.ForceDiff("name", null, name);
        b.ForceDiff("areaId", null, areaId);
        b.Impact["action"] = "create";
        b.Impact["screenId"] = null;
        b.Impact["name"] = name;
        b.Impact["areaId"] = areaId;
        b.Impact["affectsRunningHmi"] = false;
        return b.Build();
    }

    private static async Task<McpChangePlan> SaveScreenDraft(IDbContextFactory<ConfigDbContext> factory, JsonObject args, CancellationToken ct)
    {
        var id = RequireInt(args, "screenId");
        var name = RequireString(args, "name");
        var revision = OptionalInt(args, "revision") ?? 0;
        await using var db = await factory.CreateDbContextAsync(ct);
        var row = await db.ProcessScreens.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new McpToolException(McpErrorCodes.NotFound, "Screen does not exist.");
        var before = new JsonObject
        {
            ["name"] = row.Name,
            ["areaId"] = row.AreaId,
            ["document"] = Digest(row.DraftJson),
            ["revision"] = row.Revision,
            ["publishedRevision"] = row.PublishedRevision,
            ["publishedDocument"] = Digest(row.PublishedJson)
        };
        var clearArea = OptionalBool(args, "clearArea") == true;
        var areaId = OptionalInt(args, "areaId");
        var after = (JsonObject)before.DeepClone();
        after["name"] = name;
        if (clearArea) after["areaId"] = null;
        else if (areaId is not null) after["areaId"] = areaId;
        after["document"] = Digest(CloneArg(args, "document"));
        var b = new PlanBuilder("ProcessScreen", id.ToString(), $"rev:{row.Revision}|{HashJson(before)}",
            $"Save draft of screen #{id} ({row.Name}); the running HMI is unchanged until publish_screen.");
        b.AddDiff("name", before["name"], after["name"]);
        b.AddDiff("areaId", before["areaId"], after["areaId"]);
        b.AddDiff("document", before["document"], after["document"]);
        b.Impact["action"] = "saveDraft";
        b.Impact["screenId"] = id;
        b.Impact["name"] = name;
        b.Impact["revisionMatches"] = revision == row.Revision;
        b.Impact["currentRevision"] = row.Revision;
        b.Impact["publishedRevision"] = row.PublishedRevision;
        b.Impact["affectsRunningHmi"] = false;
        return b.Build();
    }

    private static async Task<McpChangePlan> PublishScreen(IDbContextFactory<ConfigDbContext> factory, JsonObject args, CancellationToken ct)
    {
        var id = RequireInt(args, "screenId");
        var revision = OptionalInt(args, "revision") ?? 0;
        var rollback = OptionalInt(args, "rollbackToRevision");
        if (rollback is <= 0) throw new McpToolException(McpErrorCodes.InvalidArgument, "rollbackToRevision must be positive.");
        await using var db = await factory.CreateDbContextAsync(ct);
        var row = await db.ProcessScreens.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new McpToolException(McpErrorCodes.NotFound, "Screen does not exist.");
        var before = new JsonObject
        {
            ["name"] = row.Name,
            ["publishedName"] = row.PublishedName,
            ["areaId"] = row.AreaId,
            ["revision"] = row.Revision,
            ["publishedRevision"] = row.PublishedRevision,
            ["draft"] = Digest(row.DraftJson),
            ["published"] = Digest(row.PublishedJson)
        };
        ProcessScreenVersion? target = null;
        if (rollback is int restore)
        {
            target = await db.ProcessScreenVersions.AsNoTracking()
                .SingleOrDefaultAsync(x => x.ScreenId == id && x.Revision == restore, ct)
                ?? throw new McpToolException(McpErrorCodes.NotFound, "Screen version does not exist.");
        }
        var b = new PlanBuilder("ProcessScreen", id.ToString(),
            $"rev:{row.Revision}|pub:{row.PublishedRevision}|rb:{rollback?.ToString() ?? "-"}|{HashJson(before)}",
            rollback is null
                ? $"Publish screen #{id} ({row.Name}) to the running HMI; references are validated on confirm."
                : $"Roll back screen #{id} ({row.Name}) to publication revision {rollback} ({target!.Name}).");
        if (rollback is null)
        {
            b.AddDiff("publishedName", row.PublishedName, row.Name);
            b.AddDiff("publishedDocument", before["published"], before["draft"]);
            b.AddDiff("publishedRevision", row.PublishedRevision, row.Revision);
            b.Impact["action"] = "publish";
        }
        else
        {
            b.AddDiff("publishedRevision", row.PublishedRevision, rollback);
            b.AddDiff("publishedName", row.PublishedName, target!.Name);
            b.AddDiff("publishedDocument", before["published"], Digest(target.DocumentJson));
            b.Impact["action"] = "rollback";
            b.Impact["rollbackToRevision"] = rollback;
            b.Impact["targetName"] = target.Name;
            b.Impact["targetPublishedTs"] = target.PublishedTs;
        }
        b.Impact["screenId"] = id;
        b.Impact["name"] = row.Name;
        b.Impact["areaId"] = row.AreaId;
        b.Impact["revisionMatches"] = revision == row.Revision;
        b.Impact["affectsRunningHmi"] = true;
        b.Impact["validation"] = "References and screen structure are validated on confirm.";
        return b.Build();
    }

    private static async Task<McpChangePlan> SaveHmiLayout(IDbContextFactory<ConfigDbContext> factory, JsonObject args, CancellationToken ct)
    {
        var name = RequireString(args, "name");
        var layoutId = OptionalInt(args, "layoutId");
        if (layoutId is <= 0) throw new McpToolException(McpErrorCodes.InvalidArgument, "layoutId must be positive.");
        var revision = OptionalInt(args, "revision") ?? 0;
        var documentDigest = Digest(CloneArg(args, "document"));
        await using var db = await factory.CreateDbContextAsync(ct);
        PlanBuilder b;
        if (layoutId is int id)
        {
            var row = await db.HmiLayouts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new McpToolException(McpErrorCodes.NotFound, "Layout does not exist.");
            var before = new JsonObject
            {
                ["name"] = row.Name,
                ["document"] = Digest(row.DocumentJson),
                ["revision"] = row.Revision,
                ["publishedRevision"] = row.PublishedRevision,
                ["publishedDocument"] = Digest(row.PublishedJson)
            };
            b = new PlanBuilder("HmiLayout", id.ToString(), $"rev:{row.Revision}|{HashJson(before)}",
                $"Save draft of HMI layout #{id} ({row.Name}); workstations change only after publish_hmi_layout.");
            b.AddDiff("name", row.Name, name);
            b.AddDiff("document", before["document"], documentDigest);
            b.Impact["action"] = "saveDraft";
            b.Impact["layoutId"] = id;
            b.Impact["revisionMatches"] = revision == row.Revision;
            b.Impact["currentRevision"] = row.Revision;
            b.Impact["publishedRevision"] = row.PublishedRevision;
        }
        else
        {
            var after = new JsonObject { ["name"] = name, ["document"] = documentDigest, ["revision"] = 0 };
            b = new PlanBuilder("HmiLayout", null, $"new|{HashJson(after)}", $"Create HMI layout draft {name}.");
            b.ForceDiff("name", null, name);
            b.ForceDiff("document", null, documentDigest);
            b.Impact["action"] = "create";
            b.Impact["layoutId"] = null;
        }
        b.Impact["name"] = name;
        b.Impact["affectsWorkstations"] = false;
        return b.Build();
    }

    private static async Task<McpChangePlan> PublishHmiLayout(IDbContextFactory<ConfigDbContext> factory, JsonObject args, CancellationToken ct)
    {
        var id = RequireInt(args, "layoutId");
        var revision = OptionalInt(args, "revision") ?? 0;
        var rollback = OptionalInt(args, "rollbackToRevision");
        if (rollback is <= 0) throw new McpToolException(McpErrorCodes.InvalidArgument, "rollbackToRevision must be positive.");
        var note = RequireString(args, "note");
        await using var db = await factory.CreateDbContextAsync(ct);
        var row = await db.HmiLayouts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new McpToolException(McpErrorCodes.NotFound, "Layout does not exist.");
        HmiLayoutVersion? target = null;
        if (rollback is int restore)
        {
            target = await db.HmiLayoutVersions.AsNoTracking()
                .SingleOrDefaultAsync(x => x.LayoutId == id && x.Revision == restore, ct)
                ?? throw new McpToolException(McpErrorCodes.NotFound, "Layout version does not exist.");
        }
        var before = new JsonObject
        {
            ["name"] = row.Name,
            ["document"] = Digest(row.DocumentJson),
            ["revision"] = row.Revision,
            ["publishedRevision"] = row.PublishedRevision,
            ["publishedName"] = row.PublishedName,
            ["publishedDocument"] = Digest(row.PublishedJson)
        };
        var nextName = rollback is null ? row.Name : target!.Name;
        var nextDocument = rollback is null ? before["document"] : Digest(target!.DocumentJson);
        var b = new PlanBuilder("HmiLayout", id.ToString(),
            $"rev:{row.Revision}|pub:{row.PublishedRevision}|rb:{rollback?.ToString() ?? "-"}|{HashJson(before)}",
            rollback is null
                ? $"Publish HMI layout #{id} ({row.Name}) to assigned workstations."
                : $"Roll back HMI layout #{id} ({row.Name}) to revision {rollback}.");
        b.AddDiff("publishedRevision", row.PublishedRevision, rollback ?? row.Revision);
        b.AddDiff("publishedName", row.PublishedName, nextName);
        b.AddDiff("publishedDocument", before["publishedDocument"], nextDocument);
        b.Impact["action"] = rollback is null ? "publish" : "rollback";
        b.Impact["layoutId"] = id;
        b.Impact["name"] = row.Name;
        b.Impact["note"] = note;
        b.Impact["revisionMatches"] = revision == row.Revision;
        b.Impact["affectsWorkstations"] = true;
        b.Impact["assignedWorkstations"] = await db.HmiWorkstations.AsNoTracking().CountAsync(x => x.LayoutId == id, ct);
        b.Impact["rollbackToRevision"] = rollback;
        return b.Build();
    }

    private static async Task<McpChangePlan> SaveObjectTemplate(IDbContextFactory<ConfigDbContext> factory, JsonObject args, CancellationToken ct)
    {
        var name = RequireString(args, "name");
        var templateId = OptionalInt(args, "templateId");
        if (templateId is <= 0) throw new McpToolException(McpErrorCodes.InvalidArgument, "templateId must be positive.");
        var revision = OptionalInt(args, "revision") ?? 0;
        var documentDigest = Digest(CloneArg(args, "document"));
        await using var db = await factory.CreateDbContextAsync(ct);
        PlanBuilder b;
        if (templateId is int id)
        {
            var row = await db.ObjectTemplates.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new McpToolException(McpErrorCodes.NotFound, "Object template does not exist.");
            var before = new JsonObject
            {
                ["name"] = row.Name,
                ["document"] = Digest(row.DraftJson),
                ["revision"] = row.Revision,
                ["latestVersion"] = row.LatestVersion
            };
            b = new PlanBuilder("DeviceObjectTemplate", id.ToString(), $"rev:{row.Revision}|{HashJson(before)}",
                $"Save draft of object template #{id} ({row.Name}); publishes append immutable versions.");
            b.AddDiff("name", row.Name, name);
            b.AddDiff("document", before["document"], documentDigest);
            b.Impact["action"] = "saveDraft";
            b.Impact["templateId"] = id;
            b.Impact["revisionMatches"] = revision == row.Revision;
            b.Impact["currentRevision"] = row.Revision;
            b.Impact["latestVersion"] = row.LatestVersion;
        }
        else
        {
            var after = new JsonObject { ["name"] = name, ["document"] = documentDigest };
            b = new PlanBuilder("DeviceObjectTemplate", null, $"new|{HashJson(after)}", $"Create object template draft {name}.");
            b.ForceDiff("name", null, name);
            b.ForceDiff("document", null, documentDigest);
            b.Impact["action"] = "create";
            b.Impact["templateId"] = null;
        }
        b.Impact["name"] = name;
        b.Impact["instances"] = templateId is int tid
            ? await db.ObjectInstances.AsNoTracking().CountAsync(x => x.TemplateId == tid, ct)
            : 0;
        b.Impact["affectsInstances"] = false;
        return b.Build();
    }

    private static async Task<McpChangePlan> PublishObjectTemplate(IDbContextFactory<ConfigDbContext> factory, JsonObject args, CancellationToken ct)
    {
        var id = RequireInt(args, "templateId");
        var revision = OptionalInt(args, "revision") ?? 0;
        await using var db = await factory.CreateDbContextAsync(ct);
        var row = await db.ObjectTemplates.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new McpToolException(McpErrorCodes.NotFound, "Object template does not exist.");
        var latest = await db.ObjectTemplateVersions.AsNoTracking()
            .Where(x => x.TemplateId == id).OrderByDescending(x => x.Version).FirstOrDefaultAsync(ct);
        var before = new JsonObject
        {
            ["name"] = row.Name,
            ["document"] = Digest(row.DraftJson),
            ["revision"] = row.Revision,
            ["latestVersion"] = row.LatestVersion,
            ["latestDocument"] = Digest(latest?.DocumentJson)
        };
        var b = new PlanBuilder("DeviceObjectTemplate", id.ToString(), $"rev:{row.Revision}|{HashJson(before)}",
            $"Publish object template #{id} ({row.Name}); appends version {row.LatestVersion + 1}.");
        b.AddDiff("document", before["latestDocument"], before["document"]);
        b.AddDiff("latestVersion", row.LatestVersion, row.LatestVersion + 1);
        b.Impact["action"] = "publish";
        b.Impact["templateId"] = id;
        b.Impact["name"] = row.Name;
        b.Impact["revisionMatches"] = revision == row.Revision;
        b.Impact["nextVersion"] = row.LatestVersion + 1;
        b.Impact["instances"] = await db.ObjectInstances.AsNoTracking().CountAsync(x => x.TemplateId == id, ct);
        b.Impact["affectsInstances"] = true;
        return b.Build();
    }

    // ---------- 现场控制 ----------

    private static async Task<McpChangePlan> AcknowledgeAlarm(
        IDbContextFactory<RuntimeDbContext> factory, JsonObject args, CancellationToken ct)
    {
        var id = RequireInt(args, "alarmId");
        var note = OptionalString(args, "note");
        await using var runtime = await factory.CreateDbContextAsync(ct);
        var row = await runtime.AlarmEvents.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new McpToolException(McpErrorCodes.NotFound, "Alarm does not exist.");
        var activityCount = await runtime.AlarmActivities.AsNoTracking().CountAsync(x => x.AlarmEventId == id, ct);
        var snapshot = SnapshotOf(row, "Id", "TagId", "AckUser", "AckTs", "EndTs", "Shelved", "Suppressed", "Message");
        var b = new PlanBuilder("AlarmEvent", id.ToString(),
            $"alarm:{HashJson(snapshot)}|activities:{activityCount}",
            row.AckTs is null
                ? $"Acknowledge alarm #{id} as {McpActorName}."
                : $"Alarm #{id} is already acknowledged; this only appends a note.");
        b.AddDiff("ackUser", row.AckUser, row.AckUser ?? McpActorName);
        b.AddDiff("ackTs", row.AckTs, row.AckTs is long ackTs ? (object)ackTs : "now");
        if (note is not null) b.AddDiff("note", null, note);
        b.Impact["action"] = "acknowledge";
        b.Impact["alarmId"] = id;
        b.Impact["tagId"] = row.TagId;
        b.Impact["alreadyAcknowledged"] = row.AckTs is not null;
        b.Impact["active"] = row.EndTs is null;
        b.Impact["level"] = row.Level.ToString();
        return b.Build();
    }

    private static async Task<McpChangePlan> AnnotateAlarm(
        IDbContextFactory<RuntimeDbContext> factory, JsonObject args, CancellationToken ct)
    {
        var id = RequireInt(args, "alarmId");
        var note = RequireString(args, "note");
        await using var runtime = await factory.CreateDbContextAsync(ct);
        var row = await runtime.AlarmEvents.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new McpToolException(McpErrorCodes.NotFound, "Alarm does not exist.");
        var activityCount = await runtime.AlarmActivities.AsNoTracking().CountAsync(x => x.AlarmEventId == id, ct);
        var snapshot = SnapshotOf(row, "Id", "TagId", "AckUser", "AckTs", "EndTs", "Shelved", "Suppressed");
        var b = new PlanBuilder("AlarmEvent", id.ToString(),
            $"alarm:{HashJson(snapshot)}|activities:{activityCount}",
            $"Append a note to alarm #{id} without changing alarm state.");
        b.AddDiff("note", null, note);
        b.Impact["action"] = "annotate";
        b.Impact["alarmId"] = id;
        b.Impact["tagId"] = row.TagId;
        b.Impact["active"] = row.EndTs is null;
        b.Impact["appendsTimelineEntry"] = true;
        return b.Build();
    }

    private static async Task<McpChangePlan> ShelveAlarmRule(IDbContextFactory<ConfigDbContext> factory, JsonObject args, CancellationToken ct)
    {
        var ruleId = RequireInt(args, "ruleId");
        var minutes = RequireInt(args, "minutes");
        var reason = RequireString(args, "reason");
        await using var db = await factory.CreateDbContextAsync(ct);
        var rule = await db.AlarmRules.AsNoTracking().SingleOrDefaultAsync(x => x.Id == ruleId, ct)
            ?? throw new McpToolException(McpErrorCodes.NotFound, "Alarm rule does not exist.");
        var now = ScadaTime.NowMs();
        var shelf = await db.AlarmShelves.AsNoTracking()
            .Where(x => x.RuleId == ruleId && x.ClearedTs == null && x.UntilTs > now)
            .OrderByDescending(x => x.UntilTs).FirstOrDefaultAsync(ct);
        var snapshot = SnapshotOf(rule, "Id", "Key", "TagId", "Enabled", "Level", "Revision");
        var b = new PlanBuilder("AlarmRule", ruleId.ToString(),
            $"rule:{HashJson(snapshot)}|shelf:{shelf?.Id.ToString() ?? "none"}",
            $"Shelve alarm rule #{ruleId} ({rule.Key}) for {minutes} minutes; alarms are recorded but not announced.");
        var untilTs = now + minutes * 60_000L;
        b.AddDiff("shelveUntilTs", shelf?.UntilTs, untilTs);
        b.AddDiff("shelveReason", shelf?.Reason, reason);
        b.Impact["action"] = "shelve";
        b.Impact["ruleId"] = ruleId;
        b.Impact["tagId"] = rule.TagId;
        b.Impact["minutes"] = minutes;
        b.Impact["untilTs"] = untilTs;
        b.Impact["suppressesAnnunciation"] = true;
        b.Impact["reason"] = reason;
        b.Impact["previouslyShelved"] = shelf is not null;
        return b.Build();
    }

    private static async Task<McpChangePlan> UnshelveAlarmRule(IDbContextFactory<ConfigDbContext> factory, JsonObject args, CancellationToken ct)
    {
        var ruleId = RequireInt(args, "ruleId");
        await using var db = await factory.CreateDbContextAsync(ct);
        var rule = await db.AlarmRules.AsNoTracking().SingleOrDefaultAsync(x => x.Id == ruleId, ct)
            ?? throw new McpToolException(McpErrorCodes.NotFound, "Alarm rule does not exist.");
        var now = ScadaTime.NowMs();
        var shelf = await db.AlarmShelves.AsNoTracking()
            .Where(x => x.RuleId == ruleId && x.ClearedTs == null && x.UntilTs > now)
            .OrderByDescending(x => x.UntilTs).FirstOrDefaultAsync(ct);
        var snapshot = SnapshotOf(rule, "Id", "Key", "TagId", "Enabled", "Level", "Revision");
        var b = new PlanBuilder("AlarmRule", ruleId.ToString(),
            $"rule:{HashJson(snapshot)}|shelf:{shelf?.Id.ToString() ?? "none"}",
            $"Unshelve alarm rule #{ruleId} ({rule.Key}); affected active alarms are re-announced.");
        b.AddDiff("shelveUntilTs", shelf?.UntilTs, null);
        b.Impact["action"] = "unshelve";
        b.Impact["ruleId"] = ruleId;
        b.Impact["tagId"] = rule.TagId;
        b.Impact["currentlyShelved"] = shelf is not null;
        b.Impact["reannouncesAffectedAlarms"] = true;
        return b.Build();
    }

    private static async Task<McpChangePlan> WriteTagValue(
        IServiceProvider services, IDbContextFactory<ConfigDbContext> factory, JsonObject args, CancellationToken ct)
    {
        var tagId = RequireInt(args, "tagId");
        var value = RequireDouble(args, "value");
        if (!double.IsFinite(value)) throw new McpToolException(McpErrorCodes.InvalidArgument, "value must be finite.");
        await using var db = await factory.CreateDbContextAsync(ct);
        var tag = await db.Tags.AsNoTracking().SingleOrDefaultAsync(x => x.Id == tagId, ct)
            ?? throw new McpToolException(McpErrorCodes.NotFound, "Tag does not exist.");
        var commands = services.GetRequiredService<ControlCommandService>();
        var check = await commands.CheckAsync(tagId, value, McpActor, ct)
            ?? throw new McpToolException(McpErrorCodes.NotFound, "Tag does not exist.");
        var snapshot = SnapshotOf(tag, "Id", "Name", "CalculationRevision", "Writable", "Kind", "DeviceId", "DataType",
            "MinValue", "MaxValue", "Scale", "Offset", "TextLength");
        var controlState = new JsonObject
        {
            ["mode"] = check.Mode.ToString(),
            ["refusals"] = JsonSerializer.SerializeToNode(check.Refusals, McpEndpoints.Json),
            ["lockouts"] = JsonSerializer.SerializeToNode(check.Lockouts, McpEndpoints.Json),
            ["requireConfirm"] = check.RequireConfirm,
            ["dualApproval"] = check.DualApproval,
            ["limitMin"] = check.LimitMin,
            ["limitMax"] = check.LimitMax,
            ["maxStep"] = check.MaxStep
        };
        var b = new PlanBuilder("Tag", tagId.ToString(),
            $"tag:{HashJson(snapshot)}|control:{HashJson(controlState)}",
            $"Write tag #{tagId} ({tag.Name}) = {value} through the control pipeline as {McpActorName}.");
        b.AddDiff("value", check.Current, value);
        b.Impact["action"] = "writeTagValue";
        b.Impact["tagId"] = tagId;
        b.Impact["tagName"] = tag.Name;
        b.Impact["current"] = check.Current;
        b.Impact["target"] = value;
        b.Impact["refusals"] = JsonSerializer.SerializeToNode(check.Refusals, McpEndpoints.Json);
        b.Impact["requireConfirm"] = check.RequireConfirm;
        b.Impact["dualApproval"] = check.DualApproval;
        b.Impact["mode"] = check.Mode.ToString();
        b.Impact["lockouts"] = JsonSerializer.SerializeToNode(check.Lockouts, McpEndpoints.Json);
        b.Impact["limitMin"] = check.LimitMin;
        b.Impact["limitMax"] = check.LimitMax;
        b.Impact["maxStep"] = check.MaxStep;
        b.Impact["affectsField"] = true;
        return b.Build();
    }

    private static async Task<McpChangePlan> WriteTagText(IDbContextFactory<ConfigDbContext> factory, JsonObject args, CancellationToken ct)
    {
        var tagId = RequireInt(args, "tagId");
        var text = RequireString(args, "text");
        await using var db = await factory.CreateDbContextAsync(ct);
        var tag = await db.Tags.AsNoTracking().SingleOrDefaultAsync(x => x.Id == tagId, ct)
            ?? throw new McpToolException(McpErrorCodes.NotFound, "Tag does not exist.");
        if (tag.DataType != TagDataType.String)
            throw new McpToolException(McpErrorCodes.InvalidArgument, "Tag is not a string tag.");
        var snapshot = SnapshotOf(tag, "Id", "Name", "CalculationRevision", "Kind", "DeviceId", "DataType", "TextLength");
        var b = new PlanBuilder("Tag", tagId.ToString(), $"tag:{HashJson(snapshot)}",
            $"Write text value to tag #{tagId} ({tag.Name}) through the control pipeline.");
        b.ForceDiff("text", null, text);
        b.Impact["action"] = "writeTagText";
        b.Impact["tagId"] = tagId;
        b.Impact["tagName"] = tag.Name;
        b.Impact["configuredTextLength"] = tag.TextLength;
        b.Impact["textBytes"] = Encoding.UTF8.GetByteCount(text);
        b.Impact["affectsField"] = true;
        return b.Build();
    }

    private static async Task<McpChangePlan> StartControlSequence(
        IDbContextFactory<ConfigDbContext> configFactory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        JsonObject args, CancellationToken ct)
    {
        var seqId = RequireInt(args, "sequenceId");
        await using var db = await configFactory.CreateDbContextAsync(ct);
        var seq = await db.ControlSequences.AsNoTracking().SingleOrDefaultAsync(x => x.Id == seqId, ct)
            ?? throw new McpToolException(McpErrorCodes.NotFound, "Control sequence does not exist.");
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var activeRuns = await runtime.ControlSequenceRuns.AsNoTracking()
            .CountAsync(x => x.SequenceId == seqId && x.Status == ControlRunStatus.Running, ct);
        var steps = ParseSteps(seq.StepsJson);
        var snapshot = SnapshotOf(seq, "Id", "Name", "AreaId", "Revision", "DualApproval", "StepsJson");
        var b = new PlanBuilder("ControlSequence", seqId.ToString(), $"seq:{HashJson(snapshot)}",
            $"Start control sequence #{seqId} ({seq.Name}) in area #{seq.AreaId}; each step still runs the full control checks.");
        b.ForceDiff("runStatus", null, "started");
        b.ForceDiff("steps", null, steps.Count);
        b.Impact["action"] = "start";
        b.Impact["sequenceId"] = seqId;
        b.Impact["sequenceName"] = seq.Name;
        b.Impact["areaId"] = seq.AreaId;
        b.Impact["revision"] = seq.Revision;
        b.Impact["dualApproval"] = seq.DualApproval;
        b.Impact["stepCount"] = steps.Count;
        b.Impact["steps"] = JsonSerializer.SerializeToNode(steps.Select(x => new { x.Type, x.Name, x.TagId, x.Value }).Take(50).ToArray(), McpEndpoints.Json);
        b.Impact["activeRuns"] = activeRuns;
        b.Impact["affectsField"] = true;
        return b.Build();
    }

    private static async Task<McpChangePlan> AbortControlSequence(
        IDbContextFactory<RuntimeDbContext> factory, JsonObject args, CancellationToken ct)
    {
        var runId = RequireInt(args, "runId");
        await using var runtime = await factory.CreateDbContextAsync(ct);
        var run = await runtime.ControlSequenceRuns.AsNoTracking().SingleOrDefaultAsync(x => x.Id == runId, ct);
        var snapshot = run is null
            ? new JsonObject { ["id"] = runId, ["exists"] = false }
            : SnapshotOf(run, "Id", "SequenceId", "SequenceName", "AreaId", "Status", "StartedTs", "EndedTs");
        var b = new PlanBuilder("ControlSequenceRun", runId.ToString(), $"run:{HashJson(snapshot)}",
            run is null
                ? $"Abort run #{runId}; the run does not exist or is not executing, confirm will report success=false."
                : $"Request abort of control sequence run #{runId} ({run.SequenceName}); the current step finishes before it stops.");
        b.AddDiff("status", run?.Status.ToString(), "AbortRequested");
        b.Impact["action"] = "abort";
        b.Impact["runId"] = runId;
        b.Impact["exists"] = run is not null;
        b.Impact["sequenceId"] = run?.SequenceId;
        b.Impact["currentStatus"] = run?.Status.ToString();
        b.Impact["note"] = "The current step finishes before it stops.";
        return b.Build();
    }

    private static async Task<McpChangePlan> ApplyRecipe(
        IServiceProvider services, IDbContextFactory<ConfigDbContext> factory, JsonObject args, CancellationToken ct)
    {
        var recipeId = RequireInt(args, "recipeId");
        var version = OptionalInt(args, "version") ?? 0;
        if (version < 0) throw new McpToolException(McpErrorCodes.InvalidArgument, "version must not be negative.");
        await using var db = await factory.CreateDbContextAsync(ct);
        RecipeTemplate template;
        Recipe recipe;
        RecipeVersion selected;
        try
        {
            (template, recipe, selected) = await RecipeService.LoadAsync(db, recipeId, version, ct);
        }
        catch (ControlWorkflowException ex) when (ex.Status == 404)
        {
            throw new McpToolException(McpErrorCodes.NotFound, ex.Message);
        }
        var recipes = services.GetRequiredService<RecipeService>();
        var check = await recipes.CheckAsync(template, recipe, selected, McpActor, ct);
        var snapshot = new JsonObject
        {
            ["templateId"] = template.Id,
            ["templateRevision"] = template.Revision,
            ["recipeId"] = recipe.Id,
            ["currentVersion"] = recipe.CurrentVersion,
            ["publishedVersion"] = recipe.PublishedVersion,
            ["selectedVersion"] = selected.Version,
            ["selectedStatus"] = selected.Status.ToString(),
            ["values"] = Digest(selected.ValuesJson),
            ["parameters"] = Digest(selected.ParametersJson),
            ["ok"] = check.Ok,
            ["dualApproval"] = check.DualApproval,
            ["refusals"] = JsonSerializer.SerializeToNode(check.Refusals, McpEndpoints.Json)
        };
        var b = new PlanBuilder("Recipe", recipeId.ToString(), $"recipe:{HashJson(snapshot)}",
            $"Download recipe #{recipeId} ({template.Name}) version {selected.Version} through the control pipeline.");
        b.ForceDiff("action", null, "download");
        b.ForceDiff("version", null, selected.Version);
        foreach (var p in check.Parameters.Take(50))
            b.AddDiff($"parameter.{p.Key}", p.Current, p.Target);
        b.Impact["action"] = "applyRecipe";
        b.Impact["recipeId"] = recipeId;
        b.Impact["recipeName"] = template.Name;
        b.Impact["version"] = selected.Version;
        b.Impact["areaId"] = template.AreaId;
        b.Impact["ok"] = check.Ok;
        b.Impact["dualApproval"] = check.DualApproval;
        b.Impact["refusals"] = JsonSerializer.SerializeToNode(check.Refusals, McpEndpoints.Json);
        b.Impact["parameters"] = JsonSerializer.SerializeToNode(check.Parameters.Select(p => new
        {
            p.Key, p.Name, p.TagId, p.TagName, p.Target, p.Current, p.DualApproval, p.Refusals
        }).ToArray(), McpEndpoints.Json);
        b.Impact["affectsField"] = true;
        return b.Build();
    }

    private static async Task<McpChangePlan> SetDeviceControlMode(
        IDbContextFactory<ConfigDbContext> configFactory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        JsonObject args, CancellationToken ct)
    {
        var deviceId = RequireInt(args, "deviceId");
        var mode = RequireString(args, "mode");
        var reason = RequireString(args, "reason");
        await using var db = await configFactory.CreateDbContextAsync(ct);
        var device = await db.Devices.AsNoTracking().SingleOrDefaultAsync(x => x.Id == deviceId, ct)
            ?? throw new McpToolException(McpErrorCodes.NotFound, "Device does not exist.");
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var state = await runtime.DeviceControlStates.AsNoTracking().SingleOrDefaultAsync(x => x.DeviceId == deviceId, ct);
        var current = state?.Mode.ToString() ?? DeviceControlMode.Remote.ToString();
        var snapshot = SnapshotOf(device, "Id", "Name", "AreaId", "Revision");
        snapshot["mode"] = current;
        var b = new PlanBuilder("Device", deviceId.ToString(), $"device:{HashJson(snapshot)}",
            $"Request control mode change on device #{deviceId} ({device.Name}) to {mode}; MCP policy refuses mode switches (preview only).");
        b.AddDiff("mode", current, mode);
        b.AddDiff("reason", state?.Reason, reason);
        b.Impact["action"] = "setDeviceControlMode";
        b.Impact["deviceId"] = deviceId;
        b.Impact["deviceName"] = device.Name;
        b.Impact["currentMode"] = current;
        b.Impact["requestedMode"] = mode;
        b.Impact["willRefuse"] = true;
        b.Impact["note"] = "MCP 没有区域用户，不能切换就地或远程。";
        return b.Build();
    }

    private static async Task<McpChangePlan> PlaceControlLockout(
        IDbContextFactory<ConfigDbContext> configFactory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        JsonObject args, CancellationToken ct)
    {
        var deviceId = OptionalInt(args, "deviceId");
        var tagId = OptionalInt(args, "tagId");
        if ((deviceId is null) == (tagId is null))
            throw new McpToolException(McpErrorCodes.InvalidArgument, "Supply exactly one of deviceId or tagId.");
        if (deviceId is <= 0 || tagId is <= 0)
            throw new McpToolException(McpErrorCodes.InvalidArgument, "Target ID must be positive.");
        var kind = RequireString(args, "kind");
        var reason = OptionalString(args, "reason");
        await using var db = await configFactory.CreateDbContextAsync(ct);
        string targetType;
        string targetName;
        int targetId;
        string targetSnapshot;
        if (deviceId is int d)
        {
            var device = await db.Devices.AsNoTracking().SingleOrDefaultAsync(x => x.Id == d, ct)
                ?? throw new McpToolException(McpErrorCodes.NotFound, "Target does not exist.");
            targetType = "Device";
            targetId = d;
            targetName = device.Name;
            targetSnapshot = HashJson(SnapshotOf(device, "Id", "Name", "AreaId", "Revision"));
        }
        else
        {
            var tag = await db.Tags.AsNoTracking().SingleOrDefaultAsync(x => x.Id == tagId!.Value, ct)
                ?? throw new McpToolException(McpErrorCodes.NotFound, "Target does not exist.");
            targetType = "Tag";
            targetId = tag.Id;
            targetName = tag.Name;
            targetSnapshot = HashJson(SnapshotOf(tag, "Id", "Name", "DeviceId", "CalculationRevision"));
        }
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var active = await runtime.ControlLockouts.AsNoTracking()
            .Where(x => x.RemovedTs == null &&
                ((deviceId != null && x.DeviceId == deviceId) || (tagId != null && x.TagId == tagId)))
            .Select(x => new { x.Id, x.Kind, x.Reason })
            .ToListAsync(ct);
        var b = new PlanBuilder(targetType, targetId.ToString(),
            $"target:{targetSnapshot}|active:{HashJson(JsonSerializer.SerializeToNode(active, McpEndpoints.Json))}",
            $"Place {kind} lockout on {targetType.ToLowerInvariant()} #{targetId} ({targetName}); central writes are blocked.");
        b.ForceDiff("lockout", null, kind);
        b.ForceDiff("target", null, $"{targetType.ToLowerInvariant()}:{targetId}");
        b.ForceDiff("reason", null, reason);
        b.Impact["action"] = "placeLockout";
        b.Impact["kind"] = kind;
        b.Impact["deviceId"] = deviceId;
        b.Impact["tagId"] = tagId;
        b.Impact["reason"] = reason;
        b.Impact["blocksCentralWrites"] = true;
        b.Impact["maintenanceAllowed"] = string.Equals(kind, nameof(ControlLockoutKind.NoOperate), StringComparison.OrdinalIgnoreCase);
        b.Impact["activeLockouts"] = JsonSerializer.SerializeToNode(active, McpEndpoints.Json);
        b.Impact["affectsField"] = true;
        return b.Build();
    }

    private static async Task<McpChangePlan> RemoveControlLockout(
        IDbContextFactory<RuntimeDbContext> factory, JsonObject args, CancellationToken ct)
    {
        var lockoutId = RequireInt(args, "lockoutId");
        var reason = RequireString(args, "reason");
        await using var runtime = await factory.CreateDbContextAsync(ct);
        var row = await runtime.ControlLockouts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == lockoutId, ct)
            ?? throw new McpToolException(McpErrorCodes.NotFound, "Lockout does not exist.");
        var snapshot = SnapshotOf(row, "Id", "Kind", "DeviceId", "TagId", "PlacedBy", "PlacedTs", "RemovedTs", "RemovedBy", "RemoveReason");
        var b = new PlanBuilder("ControlLockout", lockoutId.ToString(), $"lockout:{HashJson(snapshot)}",
            $"Remove {(row.RemovedTs is null ? "active " : "")}lockout #{lockoutId} ({row.Kind}); only MCP-placed NoOperate lockouts are removable.");
        b.AddDiff("removedTs", row.RemovedTs, row.RemovedTs is null ? "now" : row.RemovedTs);
        b.AddDiff("removeReason", row.RemoveReason, reason);
        b.Impact["action"] = "removeLockout";
        b.Impact["lockoutId"] = lockoutId;
        b.Impact["kind"] = row.Kind.ToString();
        b.Impact["deviceId"] = row.DeviceId;
        b.Impact["tagId"] = row.TagId;
        b.Impact["alreadyRemoved"] = row.RemovedTs is not null;
        b.Impact["placedBy"] = row.PlacedBy;
        b.Impact["placedByMcp"] = row.PlacedBy == McpActorName;
        b.Impact["affectsField"] = true;
        return b.Build();
    }

    private static async Task<McpChangePlan> ReconnectDevice(
        IDbContextFactory<ConfigDbContext> factory, JsonObject args, CancellationToken ct)
    {
        var deviceId = RequireInt(args, "deviceId");
        await using var db = await factory.CreateDbContextAsync(ct);
        var device = await db.Devices.AsNoTracking().SingleOrDefaultAsync(x => x.Id == deviceId, ct)
            ?? throw new McpToolException(McpErrorCodes.NotFound, "Device does not exist.");
        var snapshot = SnapshotOf(device, "Id", "Name", "Protocol", "Enabled", "GatewayId", "AreaId", "Revision");
        var b = new PlanBuilder("Device", deviceId.ToString(), $"device:{HashJson(snapshot)}",
            $"Request collector reconnect for device #{deviceId} ({device.Name}); no device configuration changes.");
        b.ForceDiff("action", null, "reconnect");
        b.Impact["action"] = "reconnect";
        b.Impact["deviceId"] = deviceId;
        b.Impact["deviceName"] = device.Name;
        b.Impact["protocol"] = device.Protocol.ToString();
        b.Impact["enabled"] = device.Enabled;
        b.Impact["remoteGateway"] = device.GatewayId is not null;
        b.Impact["note"] = "Reconnect runs after the current poll and queued commands; remote-gateway devices are unsupported.";
        return b.Build();
    }

    // ---------- 工具 ----------

    internal static string HashJson(JsonNode? node)
    {
        var text = Canonical(node);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    }

    private static string Canonical(JsonNode? node) => node switch
    {
        null => "null",
        JsonObject obj => "{" + string.Join(",", obj.OrderBy(x => x.Key, StringComparer.Ordinal)
            .Select(x => JsonSerializer.Serialize(x.Key) + ":" + Canonical(x.Value))) + "}",
        JsonArray arr => "[" + string.Join(",", arr.Select(Canonical)) + "]",
        _ => node.ToJsonString()
    };

    private static JsonObject SnapshotOf(object entity, params string[] properties)
    {
        var obj = new JsonObject();
        foreach (var name in properties)
        {
            var prop = entity.GetType().GetProperty(name);
            if (prop is null) continue;
            obj[JsonNamingPolicy.CamelCase.ConvertName(name)] =
                JsonSerializer.SerializeToNode(prop.GetValue(entity), McpEndpoints.Json);
        }
        return obj;
    }

    private static JsonObject SafeArgs(JsonObject args, params string[] remove)
    {
        var copy = (JsonObject)args.DeepClone();
        foreach (var key in remove) copy.Remove(key);
        return copy;
    }

    private static void AddCreateDiff(PlanBuilder b, JsonObject after)
    {
        foreach (var (key, value) in after)
            b.ForceDiff(key, null, value);
    }

    private static void AddDeleteDiff(PlanBuilder b, JsonObject before)
    {
        foreach (var (key, value) in before)
            if (key is not ("revision" or "calculationRevision"))
                b.ForceDiff(key, value, null);
        b.ForceDiff("action", null, "delete");
    }

    private static void AddMergedDiff(PlanBuilder b, JsonObject before, JsonObject args, string[] fields)
    {
        foreach (var field in fields)
        {
            var key = JsonNamingPolicy.CamelCase.ConvertName(field);
            if (!args.TryGetPropertyValue(key, out var raw) || raw is null) continue;
            b.AddDiff(key, before[key], raw);
        }
    }

    private static JsonObject Digest(string? text)
    {
        var content = text ?? "";
        return new JsonObject
        {
            ["length"] = content.Length,
            ["sha256"] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content))).ToLowerInvariant()
        };
    }

    private static JsonObject Digest(JsonNode? node) => Digest(node?.ToJsonString(McpEndpoints.Json) ?? "");

    private static JsonObject ColumnsDigest(string? columnsJson)
    {
        string normalized = columnsJson ?? "[]";
        try
        {
            var parsed = JsonNode.Parse(normalized);
            var count = parsed is JsonArray array ? array.Count : 0;
            return new JsonObject { ["count"] = count, ["sha256"] = HashJson(parsed) };
        }
        catch (JsonException)
        {
            return new JsonObject { ["count"] = 0, ["sha256"] = HashJson(null) };
        }
    }

    private static JsonObject ColumnsDigest(JsonNode? columns)
    {
        var array = columns as JsonArray;
        return new JsonObject { ["count"] = array?.Count ?? 0, ["sha256"] = HashJson(array) };
    }

    private static List<ControlSequenceStep> ParseSteps(string? json)
    {
        try { return JsonSerializer.Deserialize<List<ControlSequenceStep>>(json ?? "[]", McpEndpoints.Json) ?? []; }
        catch (JsonException) { return []; }
    }

    private static JsonNode? CloneArg(JsonObject args, string name) =>
        args.TryGetPropertyValue(name, out var node) ? node?.DeepClone() : null;

    private static string RequireString(JsonObject args, string name)
    {
        var text = OptionalString(args, name);
        if (string.IsNullOrWhiteSpace(text)) throw new McpToolException(McpErrorCodes.InvalidArgument, $"{name} is required.");
        return text;
    }

    private static string? OptionalString(JsonObject args, string name)
    {
        if (!args.TryGetPropertyValue(name, out var node) || node is null) return null;
        if (node is JsonValue value && value.TryGetValue<string>(out var text)) return text;
        if (node is JsonValue && node.ToJsonString().Trim('"') is var fallback) return fallback;
        throw new McpToolException(McpErrorCodes.InvalidArgument, $"{name} must be a string.");
    }

    private static int RequireInt(JsonObject args, string name)
    {
        var value = OptionalInt(args, name);
        if (value is null or <= 0) throw new McpToolException(McpErrorCodes.InvalidArgument, $"{name} must be positive.");
        return value.Value;
    }

    private static long RequireLong(JsonObject args, string name)
    {
        var value = OptionalLong(args, name);
        if (value is null or <= 0) throw new McpToolException(McpErrorCodes.InvalidArgument, $"{name} must be positive.");
        return value.Value;
    }

    private static double RequireDouble(JsonObject args, string name)
    {
        var value = OptionalDouble(args, name);
        if (value is null) throw new McpToolException(McpErrorCodes.InvalidArgument, $"{name} is required.");
        return value.Value;
    }

    private static int? OptionalInt(JsonObject args, string name)
    {
        var value = OptionalDouble(args, name);
        if (value is null) return null;
        if (value is not double d || Math.Abs(d - Math.Round(d)) > double.Epsilon || d > int.MaxValue || d < int.MinValue)
            throw new McpToolException(McpErrorCodes.InvalidArgument, $"{name} must be an integer.");
        return (int)Math.Round(d);
    }

    private static long? OptionalLong(JsonObject args, string name)
    {
        var value = OptionalDouble(args, name);
        if (value is null) return null;
        if (value is not double d || Math.Abs(d - Math.Round(d)) > double.Epsilon || d > long.MaxValue || d < long.MinValue)
            throw new McpToolException(McpErrorCodes.InvalidArgument, $"{name} must be an integer.");
        return (long)Math.Round(d);
    }

    private static double? OptionalDouble(JsonObject args, string name)
    {
        if (!args.TryGetPropertyValue(name, out var node) || node is null) return null;
        if (node is JsonValue value && value.TryGetValue<double>(out var number)) return number;
        if (node is JsonValue jsonValue && jsonValue.TryGetValue<long>(out var integer)) return integer;
        throw new McpToolException(McpErrorCodes.InvalidArgument, $"{name} must be a number.");
    }

    private static bool? OptionalBool(JsonObject args, string name)
    {
        if (!args.TryGetPropertyValue(name, out var node) || node is null) return null;
        if (node is JsonValue value && value.TryGetValue<bool>(out var flag)) return flag;
        throw new McpToolException(McpErrorCodes.InvalidArgument, $"{name} must be a boolean.");
    }

    private sealed class PlanBuilder
    {
        private readonly List<JsonObject> _diff = [];

        public PlanBuilder(string targetType, string? targetId, string versionSeed, string summary)
        {
            TargetType = targetType;
            TargetId = targetId;
            VersionSeed = versionSeed;
            Summary = summary;
        }

        private string TargetType { get; }
        private string? TargetId { get; }
        private string VersionSeed { get; }
        private string Summary { get; }
        public JsonObject Impact { get; } = new();

        public void AddDiff(string field, object? oldValue, object? newValue) =>
            AddDiff(field, JsonSerializer.SerializeToNode(oldValue, McpEndpoints.Json),
                JsonSerializer.SerializeToNode(newValue, McpEndpoints.Json));

        public void AddDiff(string field, JsonNode? oldNode, JsonNode? newNode)
        {
            if (JsonNode.DeepEquals(oldNode, newNode)) return;
            ForceDiff(field, oldNode, newNode);
        }

        public void ForceDiff(string field, object? oldValue, object? newValue) =>
            ForceDiff(field, JsonSerializer.SerializeToNode(oldValue, McpEndpoints.Json),
                JsonSerializer.SerializeToNode(newValue, McpEndpoints.Json));

        public void ForceDiff(string field, JsonNode? oldNode, JsonNode? newNode)
        {
            _diff.Add(new JsonObject
            {
                ["field"] = field,
                ["old"] = oldNode?.DeepClone(),
                ["new"] = newNode?.DeepClone()
            });
        }

        public McpChangePlan Build()
        {
            var diff = new JsonArray();
            foreach (var entry in _diff) diff.Add(entry.DeepClone());
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(VersionSeed))).ToLowerInvariant();
            return new McpChangePlan(TargetType, TargetId, "sha256:" + hash, Summary,
                (JsonObject)Impact.DeepClone(), diff);
        }
    }
}