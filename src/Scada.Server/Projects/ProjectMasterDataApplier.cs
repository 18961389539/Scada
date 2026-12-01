using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Calculations;
using Scada.Core.Configuration;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Protocols;
using Scada.Core.Scripting;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Control;
using Scada.Engine.Calculations;
using Scada.Engine.Reports;
using Scada.Server.Endpoints;
using Scada.Server.Services;

using ExpressionMap = System.Collections.Generic.Dictionary<Scada.Core.Entities.Tag, (Scada.Server.Projects.PlanEntry Entry, string Expression)>;

namespace Scada.Server.Projects;

/// <summary>区域、角色、设备、测点、脚本库。</summary>
internal sealed class ProjectMasterDataApplier(ProjectApplyContext context) : ProjectSection(context)
{
    internal async Task ApplyAreasAsync(IReadOnlyList<PlanEntry> work, CancellationToken ct)
    {
        foreach (var entry in Upserts(work, "areas"))
        {
            NeedGlobal(Permission.Configure, entry);
            var incoming = entry.Data!.Deserialize<Area>(ProjectFormat.Json)!;
            var area = entry.Action == "update" ? await Db.Areas.SingleAsync(x => x.Name == entry.FinalKey, ct) : Db.Areas.Add(new Area()).Entity;
            area.Name = incoming.Name.Trim(); area.Description = incoming.Description;
            if (area.Name.Length is 0 or > 100) Error(entry, "区域名称须为 1～100 个字符");
        }
        await SaveAsync(ct); await LoadAsync(ct);
    }

    internal async Task ApplyRolesAsync(IReadOnlyList<PlanEntry> work, CancellationToken ct)
    {
        foreach (var entry in Upserts(work, "roles"))
        {
            NeedGlobal(Permission.ManageUsers, entry);
            var incoming = entry.Data!.Deserialize<AccessRole>(ProjectFormat.Json)!;
            var role = entry.Action == "update" ? await Db.AccessRoles.SingleAsync(x => x.Name == entry.FinalKey, ct) : Db.AccessRoles.Add(new AccessRole()).Entity;
            role.Name = incoming.Name.Trim(); role.Description = incoming.Description; role.Permissions = incoming.Permissions;
        }
        await SaveAsync(ct);
    }

    internal async Task ApplyChannelsAsync(IReadOnlyList<PlanEntry> work, CancellationToken ct)
    {
        foreach (var entry in Upserts(work, "channels"))
        {
            var incoming = entry.Data!.Deserialize<AcquisitionChannel>(ProjectFormat.Json)!;
            var existing = entry.Action == "update" ? await Db.Channels.SingleOrDefaultAsync(x => x.Name == entry.FinalKey, ct) : null;
            if (entry.Areas.Length == 0) NeedGlobal(Permission.Configure, entry);
            else Need(Permission.Configure, entry, entry.Areas.Select(name => Ctx.AreaIdsByName.TryGetValue(name, out var id) ? id : 0).Where(id => id > 0));
            if (existing is not null)
            {
                if (ChannelProtocols.UsesSerial(existing.Protocol) != ChannelProtocols.UsesSerial(incoming.Protocol))
                { Error(entry, "通道协议与本机端点介质不一致，请先在本机修改通道"); continue; }
                var sameEndpoint = existing.Host == incoming.Host && existing.Port == incoming.Port && existing.SerialPort == incoming.SerialPort
                    && existing.BaudRate == incoming.BaudRate && existing.DataBits == incoming.DataBits && existing.Parity == incoming.Parity && existing.StopBits == incoming.StopBits;
                incoming.Host = existing.Host;
                incoming.Port = existing.Port;
                incoming.SerialPort = existing.SerialPort;
                incoming.BaudRate = existing.BaudRate;
                incoming.DataBits = existing.DataBits;
                incoming.Parity = existing.Parity;
                incoming.StopBits = existing.StopBits;
                if (!sameEndpoint) Ctx.WarningList.Add($"采集通道 {incoming.Name} 已存在，保留本机端点");
            }
            if (ConfigurationValidator.Channel(incoming, Settings) is string error) { Error(entry, error); continue; }
            if (existing is null) Db.Channels.Add(incoming);
            else { incoming.Id = existing.Id; incoming.Revision = Scada.Core.Configuration.ConfigRevision.Next(existing.Revision); Db.Entry(existing).CurrentValues.SetValues(incoming); }
        }
        await SaveAsync(ct); await LoadAsync(ct);
    }

    internal async Task ApplyDevicesAsync(IReadOnlyList<PlanEntry> work, CancellationToken ct)
    {
        foreach (var entry in Upserts(work, "devices"))
        {
            var data = Resolve(entry, entry.Data!); if (data is null) continue;
            PromoteLegacyStandby(data);
            var incoming = data.Deserialize<Device>(ProjectFormat.Json)!;
            SoftElementByteOrder.Normalize(incoming);
            var existing = entry.Action == "update" ? await Db.Devices.IncludeAcquisitionPaths().SingleAsync(x => x.Name == entry.FinalKey, ct) : null;
            Need(Permission.Configure, entry, [incoming.AreaId, .. existing is null ? Array.Empty<int>() : [existing.AreaId]]);
            // 旧工程包只带数据库编号。本机还有这条通道就沿用，否则解开绑定，避免指到别的通道。
            if (incoming.ChannelId is int legacy && !entry.Data!.ContainsKey("acquisitionChannelRef") && !await Db.Channels.AnyAsync(x => x.Id == legacy, ct))
            {
                incoming.ChannelId = null;
                Ctx.WarningList.Add($"设备 {incoming.Name} 的通道编号在本机不存在，已忽略绑定");
            }
            if (incoming.ChannelId is not null)
            {
                // 通道绑定的失败原因可能不止一条（协议不支持 + 端点不一致），导入时全部带出来，
                // 只报首条会让现场改一处、再导一次才发现下一处。
                var channelIssues = await DeviceCommandService.ApplyChannelEndpointIssuesAsync(Db, incoming, ct);
                if (channelIssues.Count > 0)
                {
                    Error(entry, string.Join("；", channelIssues.Select(x => x.Message)));
                    continue;
                }
            }
            if (incoming.AcquisitionPaths is { Count: > 0 })
            {
                var target = existing ?? incoming;
                Scada.Core.Acquisition.DeviceAcquisitionRules.ReplaceStoredPaths(target, incoming.AcquisitionPaths.ToList());
                if (!ReferenceEquals(target, incoming)) incoming.AcquisitionPaths = target.AcquisitionPaths;
            }
            var standbyChannelIssues = await DeviceCommandService.ApplyStandbyChannelEndpointIssuesAsync(Db, existing ?? incoming, ct);
            if (standbyChannelIssues.Count > 0)
            {
                Error(entry, string.Join("；", standbyChannelIssues.Select(x => x.Message)));
                continue;
            }
            // 更新项必须先带上本机编号，否则站号/串口检查会把自己当成冲突对象。
            if (existing is not null) incoming.Id = existing.Id;
            // 通道绑定完成后走与 REST/MCP 同一套 InspectIssuesAsync（本机采集隔离、站号、串口、重名）。
            // 协议字段校验也收在这里，并且在端点下发之后执行，避免空 Host/串口被通道覆盖前误拒。
            var issues = await DeviceCommandService.InspectIssuesAsync(Db, incoming, existing?.Id, Settings, Drivers, ct, SerialProfiles);
            if (issues.Count > 0)
            {
                Error(entry, string.Join("；", issues.Select(x => x.Message)));
                continue;
            }
            if (existing is null)
            {
                incoming.DisabledSinceTs = incoming.Enabled ? 0 : Now; Db.Devices.Add(incoming);
            }
            else
            {
                if (MomentaryLeaseImpact.CutsDevice(existing, incoming))
                {
                    if (Ctx.DryRun)
                    {
                        Ctx.WarningList.Add($"设备 {incoming.Name} 的变更将先释放其上的点动输出");
                    }
                    else if (Ctx.Momentary is { } momentary)
                    {
                        var tagIds = await Db.Tags.AsNoTracking().Where(x => x.DeviceId == existing.Id).Select(x => x.Id).ToListAsync(ct);
                        if (tagIds.Count > 0)
                        {
                            var release = await momentary.ReleaseBeforeChangeAsync(tagIds, "修改", ct);
                            if (!release.Success)
                            {
                                Error(entry, release.Error ?? "点动输出尚未释放，请核对现场后再修改");
                                continue;
                            }
                        }
                    }
                }
                incoming.OpcPasswordProtected = existing.OpcPasswordProtected;
                incoming.DisabledSinceTs = incoming.Enabled ? 0 : existing.Enabled ? Now : existing.DisabledSinceTs;
                incoming.Revision = Scada.Core.Configuration.ConfigRevision.Next(existing.Revision);
                Db.Entry(existing).CurrentValues.SetValues(incoming);
            }
            // 同一包内后一条设备的站号/串口检查要能看到本条已接受的写入；失败时由外层事务回滚。
            await SaveAsync(ct);
        }
        await LoadAsync(ct);
    }

    internal async Task<ExpressionMap> ApplyTagsAsync(IReadOnlyList<PlanEntry> work, CancellationToken ct)
    {
        // 测点第一遍：计算测点先用占位表达式，待计算任务的派生测点生成后再写入真实表达式。
        var expressions = new Dictionary<Tag, (PlanEntry Entry, string Expression)>();
        // 同一包内尚未 Save 的物理测点，供后续条目做地址重叠与 NodeId 占用检查。
        var acceptedByDevice = new Dictionary<int, List<Tag>>();
        foreach (var entry in Upserts(work, "tags"))
        {
            var raw = (JsonObject)entry.Data!.DeepClone(); var expression = raw["expression"]?.GetValue<string>() ?? ""; raw["expression"] = "";
            var data = Resolve(entry, raw); if (data is null) continue;
            var incoming = data.Deserialize<Tag>(ProjectFormat.Json)!;
            if (incoming.Kind == TagKind.Derived) { Error(entry, "派生测点由计算任务维护，不能直接导入"); continue; }
            var existing = entry.Action == "update" ? await FindTagAsync(entry.FinalKey, ct) : null;
            if (existing is not null && existing.Kind != incoming.Kind) { Error(entry, "不能修改测点来源类型，请改名导入"); continue; }
            Need(Permission.Configure, entry, [.. await AreasOfAsync(incoming, ct), .. existing is null ? [] : await AreasOfAsync(existing, ct)]);
            if (incoming.Kind == TagKind.Calculated) incoming.Expression = "0";
            var device = incoming.DeviceId is int d ? await Db.Devices.AsNoTracking().SingleOrDefaultAsync(x => x.Id == d, ct) : null;
            if (ConfigurationValidator.Tag(incoming, device) is string error) { Error(entry, error); continue; }
            if (existing is not null) incoming.Id = existing.Id;
            if (incoming.Kind == TagKind.Physical && incoming.DeviceId is int deviceId && device is not null)
            {
                var peers = acceptedByDevice.GetValueOrDefault(deviceId) ?? [];
                var existingPhysical = await Db.Tags.AsNoTracking()
                    .Where(x => x.Kind == TagKind.Physical && x.DeviceId == deviceId && (existing == null || x.Id != existing.Id))
                    .ToListAsync(ct);
                var others = existingPhysical.Concat(peers);
                var overlaps = AddressOverlap.Conflicts(incoming, device, others, existing);
                if (overlaps.Count > 0) { Error(entry, AddressOverlap.FormatList(overlaps)); continue; }
                if (!string.IsNullOrEmpty(incoming.NodeId))
                {
                    var occupiedName = others.FirstOrDefault(x => string.Equals(x.NodeId, incoming.NodeId, StringComparison.Ordinal))?.Name;
                    if (occupiedName is not null)
                    {
                        Error(entry, $"设备上已存在相同 OPC 变量（测点「{occupiedName}」）");
                        continue;
                    }
                }
                if (!acceptedByDevice.TryGetValue(deviceId, out var accepted))
                    acceptedByDevice[deviceId] = accepted = [];
                accepted.Add(incoming);
            }
            Tag target;
            if (existing is null) { incoming.CalculationRevision = 1; Db.Tags.Add(incoming); target = incoming; }
            else
            {
                var engineeringChanged = existing.Kind != TagKind.Calculated
                    && (existing.Scale != incoming.Scale || existing.Offset != incoming.Offset || existing.Deadband != incoming.Deadband);
                if (existing.Kind == TagKind.Physical && MomentaryLeaseImpact.CutsOrRetargets(existing, incoming))
                {
                    if (Ctx.DryRun)
                    {
                        Ctx.WarningList.Add($"测点 {incoming.Name} 的变更将先释放点动输出");
                    }
                    else if (Ctx.Momentary is { } momentary)
                    {
                        var release = await momentary.ReleaseBeforeChangeAsync([existing.Id], "修改", ct);
                        if (!release.Success)
                        {
                            Error(entry, release.Error ?? "点动输出尚未释放，请核对现场后再修改");
                            continue;
                        }
                    }
                }
                incoming.Id = existing.Id; incoming.CalculationRevision = Scada.Core.Configuration.ConfigRevision.Next(existing.CalculationRevision);
                incoming.Expression = existing.Expression;
                Db.Entry(existing).CurrentValues.SetValues(incoming); target = existing;
            }
            if (incoming.Kind == TagKind.Calculated) expressions[target] = (entry, expression);
        }
        await SaveAsync(ct); await LoadAsync(ct);
        await ValidateImportedLaneBudgetsAsync(work, ct);
        // 计算测点的表达式要等计算任务的派生测点生成后才能解析，交给调用方带入下一段。
        return expressions;
    }

    // 设备默认周期变更与测点导入必须一起按有效周期重算：只在改周期时检查会漏掉随后改点表的工程包。
    private async Task ValidateImportedLaneBudgetsAsync(IReadOnlyList<PlanEntry> work, CancellationToken ct)
    {
        var deviceIds = new HashSet<int>();
        foreach (var entry in Upserts(work, "devices"))
        {
            if (DeviceIdsByName.TryGetValue(entry.FinalKey, out var id)) deviceIds.Add(id);
        }
        foreach (var entry in Upserts(work, "tags"))
        {
            var tag = await FindTagAsync(entry.FinalKey, ct);
            if (tag?.DeviceId is int id) deviceIds.Add(id);
        }
        if (deviceIds.Count == 0) return;

        var devices = await Db.Devices.AsNoTracking().Where(x => deviceIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var rates = await Db.Tags.AsNoTracking()
            .Where(x => x.Kind == TagKind.Physical && x.DeviceId != null && deviceIds.Contains(x.DeviceId.Value))
            .Select(x => new { x.DeviceId, x.ScanRateMs })
            .ToListAsync(ct);

        foreach (var deviceId in deviceIds)
        {
            if (!devices.TryGetValue(deviceId, out var device)) continue;
            if (ScanCadence.ValidateLaneBudget(device, rates.Where(x => x.DeviceId == deviceId).Select(x => x.ScanRateMs)) is not string error)
                continue;
            var deviceEntry = Upserts(work, "devices").FirstOrDefault(entry => DeviceIdsByName.GetValueOrDefault(entry.FinalKey) == deviceId);
            if (deviceEntry is not null) { Error(deviceEntry, error); continue; }
            var tagEntry = (await FindTagEntriesAsync(work, deviceId, ct)).FirstOrDefault();
            if (tagEntry is not null) Error(tagEntry, error);
            else Errors.Add(error);
        }
    }

    private async Task<List<PlanEntry>> FindTagEntriesAsync(IReadOnlyList<PlanEntry> work, int deviceId, CancellationToken ct)
    {
        var entries = new List<PlanEntry>();
        foreach (var entry in Upserts(work, "tags"))
        {
            var tag = await FindTagAsync(entry.FinalKey, ct);
            if (tag?.DeviceId == deviceId) entries.Add(entry);
        }
        return entries;
    }

    internal async Task ApplyScriptLibrariesAsync(IReadOnlyList<PlanEntry> work, CancellationToken ct)
    {
        foreach (var entry in Upserts(work, "scriptLibraries"))
        {
            NeedGlobal(Permission.Configure, entry);
            var data = Resolve(entry, entry.Data!); if (data is null) continue;
            var incoming = data.Deserialize<ScriptLibrary>(ProjectFormat.Json)!;
            if (incoming.Name.Length is 0 or > 64) { Error(entry, "脚本库名称无效"); continue; }
            if (incoming.Source.Length > 8192 || incoming.PublishedSource.Length > 8192) { Error(entry, "脚本库不能超过 8192 个字符"); continue; }
            if (incoming.PublishedRevision == 0)
            {
                incoming.PublishedSource = incoming.Source; incoming.PublishedRevision = 1;
            }
            var existing = entry.Action == "update" ? await Db.ScriptLibraries.SingleOrDefaultAsync(x => x.Name == entry.FinalKey, ct) : null;
            if (existing is null) { incoming.Id = 0; incoming.Revision = 1; incoming.UpdatedTs = Now; Db.ScriptLibraries.Add(incoming); }
            else { incoming.Id = existing.Id; incoming.Revision = existing.Revision + 1; incoming.UpdatedTs = Now; Db.Entry(existing).CurrentValues.SetValues(incoming); }
        }
        await SaveAsync(ct);
    }


    internal async Task ApplyProcessUnitsAsync(IReadOnlyList<PlanEntry> work, CancellationToken ct)
    {
        foreach (var entry in Upserts(work, "processUnits"))
        {
            var data = Resolve(entry, entry.Data!); if (data is null) continue;
            var incoming = data.Deserialize<ProcessUnit>(ProjectFormat.Json)!;
            if (ProcessUnitRules.ValidateName(incoming.Name) is string nameError) { Error(entry, nameError); continue; }
            if ((incoming.Description ?? "").Length > 200) { Error(entry, "说明最多 200 个字符"); continue; }
            var (modulesJson, moduleError) = ProcessUnitRules.SerializeModules(ProcessUnitRules.ParseModules(incoming.EquipmentModulesJson));
            if (moduleError is not null) { Error(entry, moduleError); continue; }
            incoming.EquipmentModulesJson = modulesJson;
            Need(Permission.Configure, entry, [incoming.AreaId]);
            if (!await Db.Areas.AnyAsync(x => x.Id == incoming.AreaId, ct)) { Error(entry, "区域不存在"); continue; }
            ProcessUnit? existing = null;
            if (entry.Action != "add")
            {
                if (Ctx.UnitIdsByKey.TryGetValue(entry.Key, out var existingId) || Ctx.UnitIdsByKey.TryGetValue(entry.FinalKey, out existingId))
                    existing = await Db.ProcessUnits.SingleOrDefaultAsync(x => x.Id == existingId, ct);
            }
            if (existing is not null && existing.AreaId != incoming.AreaId) { Error(entry, "过程单元所属区域不能修改"); continue; }
            if (await Db.ProcessUnits.AnyAsync(x => x.AreaId == incoming.AreaId && x.Name == incoming.Name && x.Id != (existing == null ? 0 : existing.Id), ct))
            { Error(entry, "同一区域已有同名过程单元"); continue; }
            incoming.UpdatedTs = Now; incoming.UpdatedBy = UserName;
            if (existing is null)
            {
                incoming.Id = 0;
                if (incoming.Revision < 1) incoming.Revision = ConfigRevision.Initial;
                Db.ProcessUnits.Add(incoming);
            }
            else
            {
                incoming.Id = existing.Id;
                incoming.Revision = ConfigRevision.Next(existing.Revision);
                Db.Entry(existing).CurrentValues.SetValues(incoming);
            }
        }
        await SaveAsync(ct);
    }

    // 旧工程包把备路径摊在设备上。读入时折成 AcquisitionPaths，写出不再带那些字段。
    private static void PromoteLegacyStandby(JsonObject data)
    {
        if (data["acquisitionPaths"] is JsonArray { Count: > 0 }) return;
        static bool Present(JsonNode? node)
        {
            if (node is not JsonValue value || value.GetValueKind() is JsonValueKind.Null or JsonValueKind.Undefined) return false;
            return !value.TryGetValue<string>(out var text) || !string.IsNullOrWhiteSpace(text);
        }
        if (!Present(data["standbyGatewayId"]) && !Present(data["standbyChannelId"]) && !Present(data["standbyHost"])
            && !Present(data["standbyPort"]) && !Present(data["standbySerialPort"]))
            return;
        JsonNode? Copy(string name) => data[name]?.DeepClone();
        data["acquisitionPaths"] = new JsonArray
        {
            new JsonObject
            {
                ["id"] = 0,
                ["sortOrder"] = 1,
                ["enabled"] = true,
                ["gatewayId"] = Copy("standbyGatewayId"),
                ["channelId"] = Copy("standbyChannelId"),
                ["host"] = Copy("standbyHost"),
                ["port"] = Copy("standbyPort"),
                ["serialPort"] = Copy("standbySerialPort"),
                ["baudRate"] = Copy("standbyBaudRate"),
                ["dataBits"] = Copy("standbyDataBits"),
                ["parity"] = Copy("standbyParity"),
                ["stopBits"] = Copy("standbyStopBits"),
                ["timeoutMs"] = Copy("standbyTimeoutMs")
            }
        };
    }
}
