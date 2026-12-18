using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core;
using Scada.Core.Configuration;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Protocols;
using Scada.Core.Options;
using Scada.Core.Simulation;
using Scada.Core.Acquisition;
using Scada.Data;
using Scada.Data.Infrastructure;
using Scada.Data.RuntimeCleanup;
using Scada.Engine.Control;

namespace Scada.Server.Services;

/// <summary>删除影响预览：只描述会阻止删除的引用，不写库、不释放点动租约。</summary>
public sealed record DeviceDeleteBlocker(string Code, int Count, IReadOnlyList<string>? Categories = null);
public sealed record DeviceDeleteImpact(int DeviceId, string Name, int TagCount, IReadOnlyList<DeviceDeleteBlocker> Blockers);

/// <summary>
/// 设备写入的唯一落地点，与 <see cref="TagCommandService"/> 同形：REST 端点与 MCP 工具
/// 共用同一套校验顺序（协议字段 → 本机采集隔离 → 通道站号 → 串口总线 → 全局重名）与落盘顺序
/// （配置库 → 审计 → 重载）。工程导入在通道端点下发之后调用同一套 <see cref="InspectIssuesAsync"/>，
/// 不走本服务的落盘与重载（导入由 ProjectApplier 在事务内统一提交，预览则回滚）。
///
/// 之前这两条路径各自把校验抄了一遍，顺序还不同：端点先查重名再校验协议，MCP 反过来。
/// 通道端点下发（<see cref="ApplyChannelEndpointIssuesAsync"/>）必须在校验之前跑——设备的
/// Host/Port/串口参数由通道覆盖后，协议校验才有意义。
/// </summary>
public sealed class DeviceCommandService(
    ConfigReloader reloader,
    IOptions<ScadaSettings> settings,
    IProtocolDriverAvailability drivers,
    ISimulationRuntime simulations,
    TagUsageService? usage = null,
    RuntimeCleanupRunner? cleanup = null,
    IConfiguredSerialProfiles? serialProfiles = null,
    MomentaryControlService? momentary = null)
{
    public const string DuplicateNameMessage = "设备名称已存在";
    public const string ActiveMomentaryLeaseMessage = "点动输出尚未释放，请核对现场后再删除";
    public const string DisableMomentaryLeaseMessage = "点动输出尚未释放，请核对现场后再停用";

    public async Task<DeviceCommandResult> CreateAsync(
        ConfigDbContext db, Device device, CancellationToken cancellationToken)
    {
        if (!await db.Areas.AnyAsync(x => x.Id == device.AreaId, cancellationToken))
            return DeviceCommandResult.Failed(DeviceCommandError.Validation,
                [new ValidationIssue("device.area.notFound", nameof(Device.AreaId), "区域不存在")]);

        SoftElementByteOrder.Normalize(device);
        var channelIssues = await ApplyChannelEndpointIssuesAsync(db, device, cancellationToken);
        if (channelIssues.Count > 0)
            return DeviceCommandResult.Failed(DeviceCommandError.Validation, channelIssues);
        var standbyChannelIssues = await ApplyStandbyChannelEndpointIssuesAsync(db, device, cancellationToken);
        if (standbyChannelIssues.Count > 0)
            return DeviceCommandResult.Failed(DeviceCommandError.Validation, standbyChannelIssues);

        var issues = await InspectIssuesAsync(db, device, null, cancellationToken);
        if (issues.Count > 0)
            return DeviceCommandResult.Failed(DeviceCommandError.Validation, issues);

        db.Devices.Add(device);
        if (device.Revision < 1) device.Revision = Scada.Core.Configuration.ConfigRevision.Initial;
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            return DeviceCommandResult.Failed(DeviceCommandError.DuplicateName,
                [new ValidationIssue("device.name.duplicate", nameof(Device.Name), DuplicateNameMessage)]);
        }

        await ReloadAsync(cancellationToken);
        return DeviceCommandResult.Succeeded(device);
    }

    /// <summary>
    /// 调用方负责把请求字段合并到被跟踪的 <paramref name="device"/>（含 <c>DisabledSinceTs</c>），
    /// 本方法只做「通道下发 → 校验 → 已有测点重校验（含采集档位预算） → 落盘」。
    /// </summary>
    public async Task<DeviceCommandResult> UpdateAsync(
        ConfigDbContext db, Device device, CancellationToken cancellationToken, long? expectedRevision = null)
    {
        if (device.Revision < 1) device.Revision = ConfigRevision.Initial;
        if (!ConfigRevision.TryAccept(device.Revision, expectedRevision, out var revisionIssue))
            return DeviceCommandResult.Failed(DeviceCommandError.Conflict, [revisionIssue!.Value]);
        device.Revision = ConfigRevision.Next(device.Revision);
        SoftElementByteOrder.Normalize(device);
        var channelIssues = await ApplyChannelEndpointIssuesAsync(db, device, cancellationToken);
        if (channelIssues.Count > 0)
            return DeviceCommandResult.Failed(DeviceCommandError.Validation, channelIssues);
        var standbyChannelIssues = await ApplyStandbyChannelEndpointIssuesAsync(db, device, cancellationToken);
        if (standbyChannelIssues.Count > 0)
            return DeviceCommandResult.Failed(DeviceCommandError.Validation, standbyChannelIssues);

        var issues = await InspectIssuesAsync(db, device, device.Id, cancellationToken);
        if (issues.Count > 0)
            return DeviceCommandResult.Failed(DeviceCommandError.Validation, issues);

        // 切换协议/地址后，设备上已有的测点必须仍然合法，否则会留下静默采不到的坏点。
        foreach (var tag in await db.Tags.AsNoTracking().Where(x => x.DeviceId == device.Id).ToListAsync(cancellationToken))
        {
            var tagIssues = ConfigurationValidator.TagIssues(tag, device);
            if (tagIssues.Count > 0)
                return DeviceCommandResult.Failed(DeviceCommandError.Validation,
                [
                    new ValidationIssue($"device.tag.{tagIssues[0].Code}", "tags",
                        $"已有测点“{tag.Name}”：{tagIssues[0].Message}；请先调整测点再切换协议")
                ]);
        }

        // 设备默认周期也是一档：改 PollIntervalMs 后，跟随默认周期的测点会换档，必须按有效周期重算。
        var physicalRates = await db.Tags.AsNoTracking()
            .Where(x => x.DeviceId == device.Id && x.Kind == TagKind.Physical)
            .Select(x => x.ScanRateMs)
            .ToListAsync(cancellationToken);
        if (ScanCadence.ValidateLaneBudget(device, physicalRates) is string laneError)
            return DeviceCommandResult.Failed(DeviceCommandError.Validation,
                [new ValidationIssue("device.pollInterval.laneBudget", nameof(Device.PollIntervalMs), laneError)]);

        if (momentary is not null)
        {
            var entry = db.Entry(device);
            var original = entry.State != Microsoft.EntityFrameworkCore.EntityState.Detached
                ? entry.OriginalValues.ToObject() as Device
                : null;
            if (original is not null && MomentaryLeaseImpact.CutsDevice(original, device))
            {
                var tagIds = await db.Tags.AsNoTracking().Where(x => x.DeviceId == device.Id).Select(x => x.Id).ToListAsync(cancellationToken);
                if (tagIds.Count > 0)
                {
                    var release = await momentary.ReleaseBeforeChangeAsync(tagIds, "修改", cancellationToken);
                    if (!release.Success)
                        return DeviceCommandResult.Failed(DeviceCommandError.ActiveMomentaryLease,
                            release.Error ?? "点动输出尚未释放，请核对现场后再修改");
                }
            }
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            return DeviceCommandResult.Failed(DeviceCommandError.DuplicateName,
                [new ValidationIssue("device.name.duplicate", nameof(Device.Name), DuplicateNameMessage)]);
        }

        await ReloadAsync(cancellationToken);
        return DeviceCommandResult.Succeeded(device);
    }

    public async Task<DeviceCommandResult> DeleteAsync(
        ConfigDbContext db, Device device, CancellationToken cancellationToken)
    {
        if (await db.ObjectInstances.AnyAsync(x => x.DeviceId == device.Id, cancellationToken))
            return DeviceCommandResult.Failed(DeviceCommandError.Referenced, "此采集设备仍有模板对象，请先解除对象关联");

        if (await db.TagDependencies.AnyAsync(
                x => db.Tags.Any(t => t.Id == x.InputTagId && t.DeviceId == device.Id), cancellationToken))
            return DeviceCommandResult.Failed(DeviceCommandError.Referenced, "设备测点仍被计算定义引用，请先修改依赖定义");

        var tags = await db.Tags.AsNoTracking().Where(x => x.DeviceId == device.Id).Select(x => x.Id).ToListAsync(cancellationToken);
        if (usage is not null)
        {
            var scan = await usage.ScanManyAsync(db, tags, cancellationToken);
            if (scan.Unreadable)
                return DeviceCommandResult.Failed(DeviceCommandError.Referenced, "存在无法解析的画面或模板，无法确认测点引用，暂不能删除设备");
            if (scan.References.Count > 0)
            {
                var summary = string.Join("、", scan.References
                    .GroupBy(reference => reference.Category)
                    .OrderBy(group => group.Key)
                    .Select(group => $"{CategoryLabel(group.Key)} {group.Count()}"));
                return DeviceCommandResult.Failed(DeviceCommandError.Referenced,
                    $"设备测点仍被 {scan.References.Count} 处配置引用：{summary}。请先使用“替换测点”或修改这些配置");
            }
        }

        if (momentary is not null && tags.Count > 0)
        {
            var release = await momentary.ReleaseBeforeDeleteAsync(tags, cancellationToken);
            if (!release.Success)
                return DeviceCommandResult.Failed(DeviceCommandError.ActiveMomentaryLease, release.Error ?? ActiveMomentaryLeaseMessage);
        }

        db.Devices.Remove(device);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            return DeviceCommandResult.Failed(DeviceCommandError.Conflict, "设备测点引用已变化，请重新读取后修改依赖定义");
        }

        // 仿真运行时按设备号记账，删除后必须同时摘掉，否则下次同号设备会继承旧仿真状态。
        simulations.Remove(device.Id);
        if (cleanup is not null)
        {
            await cleanup.AfterDeletedAsync("Device", [device.Id], cancellationToken);
            await cleanup.AfterDeletedAsync("Tag", tags, cancellationToken);
        }
        await ReloadAsync(cancellationToken);
        return DeviceCommandResult.Succeeded(device);
    }

    /// <summary>
    /// 专用启停：只改 <see cref="Device.Enabled"/> 与停用时间，不重写协议、地址、关键设备等其它字段。
    /// 批量启停曾复用整份设备 PUT，前端漏带 critical 时会把关键设备标记清掉，因此单独走这里。
    /// </summary>
    public async Task<DeviceCommandResult> SetEnabledAsync(
        ConfigDbContext db, Device device, bool enabled, CancellationToken cancellationToken, long? expectedRevision = null)
    {
        if (device.Revision < 1) device.Revision = ConfigRevision.Initial;
        if (!ConfigRevision.TryAccept(device.Revision, expectedRevision, out var revisionIssue))
            return DeviceCommandResult.Failed(DeviceCommandError.Conflict, [revisionIssue!.Value]);
        device.Revision = ConfigRevision.Next(device.Revision);

        var disabling = device.Enabled && !enabled;
        if (disabling)
        {
            if (momentary is not null)
            {
                var tagIds = await db.Tags.AsNoTracking()
                    .Where(x => x.DeviceId == device.Id).Select(x => x.Id).ToListAsync(cancellationToken);
                if (tagIds.Count > 0)
                {
                    var release = await momentary.ReleaseBeforeChangeAsync(tagIds, "停用", cancellationToken);
                    if (!release.Success)
                        return DeviceCommandResult.Failed(DeviceCommandError.ActiveMomentaryLease,
                            release.Error ?? DisableMomentaryLeaseMessage);
                }
            }
            device.DisabledSinceTs = ScadaTime.NowMs();
        }

        device.Enabled = enabled;
        await db.SaveChangesAsync(cancellationToken);
        await ReloadAsync(cancellationToken);
        return DeviceCommandResult.Succeeded(device);
    }

    /// <summary>
    /// 删除前预览实际影响：测点数量以及会阻止删除的引用。与 <see cref="DeleteAsync"/> 使用同一套
    /// 引用检查，但只读；点动租约只统计当前打开的快照，真正删除时仍会强制释放。
    /// </summary>
    public async Task<DeviceDeleteImpact> InspectDeleteImpactAsync(
        ConfigDbContext db, Device device, CancellationToken cancellationToken)
    {
        var tags = await db.Tags.AsNoTracking()
            .Where(x => x.DeviceId == device.Id).Select(x => x.Id).ToListAsync(cancellationToken);
        var blockers = new List<DeviceDeleteBlocker>();

        var objectCount = await db.ObjectInstances.CountAsync(x => x.DeviceId == device.Id, cancellationToken);
        if (objectCount > 0) blockers.Add(new DeviceDeleteBlocker("objectInstances", objectCount));

        var dependencyCount = await db.TagDependencies.CountAsync(
            x => db.Tags.Any(t => t.Id == x.InputTagId && t.DeviceId == device.Id), cancellationToken);
        if (dependencyCount > 0) blockers.Add(new DeviceDeleteBlocker("calculatedTagDependencies", dependencyCount));

        if (usage is not null)
        {
            var scan = await usage.ScanManyAsync(db, tags, cancellationToken);
            if (scan.Unreadable)
                blockers.Add(new DeviceDeleteBlocker("unreadableReferences", 0));
            else if (scan.References.Count > 0)
                blockers.Add(new DeviceDeleteBlocker("configurationReferences", scan.References.Count,
                    scan.References.GroupBy(reference => reference.Category)
                        .OrderBy(group => group.Key).Select(group => group.Key).ToList()));
        }

        if (momentary is not null && tags.Count > 0)
        {
            var tagSet = tags.ToHashSet();
            var leaseCount = momentary.ListOpen().Count(lease => tagSet.Contains(lease.TagId));
            if (leaseCount > 0) blockers.Add(new DeviceDeleteBlocker("activeMomentaryLeases", leaseCount));
        }

        return new DeviceDeleteImpact(device.Id, device.Name, tags.Count, blockers);
    }

    private static string CategoryLabel(string category) => category switch
    {
        "screenDraft" => "画面草稿",
        "screenPublished" => "已发布画面",
        "template" => "图库模板",
        "alarmRule" => "报警规则",
        "sequence" => "顺控流程",
        "recipe" => "配方模板",
        "calculatedTag" => "计算测点",
        _ => category
    };

    /// <summary>校验顺序固定，REST、MCP 与工程导入共用。</summary>

    public Task<IReadOnlyList<ValidationIssue>> InspectIssuesAsync(
        ConfigDbContext db, Device device, int? excludeDeviceId, CancellationToken cancellationToken)
        => InspectIssuesAsync(db, device, excludeDeviceId, settings.Value, drivers, cancellationToken, serialProfiles);

    /// <summary>
    /// 协议字段、本机采集隔离、通道站号、串口总线与全局重名。通道端点须先下发。
    /// 工程导入没有本服务实例（避免预览路径触碰运行时重载），因此把同一套检查做成静态方法供两端调用。
    /// </summary>
    public static async Task<IReadOnlyList<ValidationIssue>> InspectIssuesAsync(
        ConfigDbContext db,
        Device device,
        int? excludeDeviceId,
        ScadaSettings? settings,
        IProtocolDriverAvailability? drivers,
        CancellationToken cancellationToken,
        IConfiguredSerialProfiles? serialProfiles = null)
    {
        var issues = ConfigurationValidator.DeviceIssues(device, settings, drivers);
        if (issues.Count > 0) return issues;
        var standbyStamp = await ApplyStandbyChannelEndpointIssuesAsync(db, device, cancellationToken);
        if (standbyStamp.Count > 0) return standbyStamp;
        if (settings is { LocalCollectionEnabled: false } && LocalCollection.IsUnassignedEnabled(device))
            return [new ValidationIssue("device.gateway.required", nameof(Device.GatewayId), LocalCollection.UnassignedDeviceMessage)];
        if (await ValidateChannelStationAsync(db, device, cancellationToken) is { } station) return [station];
        if (await ValidateSerialBusAsync(db, device, cancellationToken, serialProfiles) is { } bus) return [bus];
        if (DeviceAcquisitionRules.Validate(device) is string pathError)
            return [new ValidationIssue("device.standby.invalid", nameof(DeviceAcquisitionPath.Host), pathError)];
        if (await ValidateStandbyGatewayAsync(db, device, cancellationToken) is { } standbyGateway) return [standbyGateway];
        if (await ValidateStandbyChannelAsync(db, device, cancellationToken) is { } standbyChannel) return [standbyChannel];
        if (await ValidateSharedBusStandbyAsync(db, device, excludeDeviceId, cancellationToken) is { } sharedBus) return [sharedBus];

        var duplicate = excludeDeviceId is int exclude
            ? await db.Devices.AnyAsync(x => x.Id != exclude && x.Name == device.Name, cancellationToken)
            : await db.Devices.AnyAsync(x => x.Name == device.Name, cancellationToken);
        return duplicate
            ? [new ValidationIssue("device.name.duplicate", nameof(Device.Name), DuplicateNameMessage)]
            : [];
    }

    /// <summary>
    /// 通道是端点权威：绑定后把通道的端点参数下发到设备，写点、诊断、出站白名单、
    /// 工程导出等既有路径因此不需要理解"通道"。通道改端点时由通道接口统一回写。
    /// </summary>
    public static async Task<IReadOnlyList<ValidationIssue>> ApplyChannelEndpointIssuesAsync(
        ConfigDbContext db, Device device, CancellationToken ct)
    {
        if (device.ChannelId is not int channelId) return [];
        // 先判协议能否共享链路：OpcUa/S7 这类会话说协议绑通道本身就没有意义，
        // 报"协议不一致"会让人以为是选错了通道，而不是选错了做法。
        if (!ChannelProtocols.Supports(device.Protocol))
            return [new ValidationIssue("device.channel.protocol", nameof(Device.ChannelId),
                "该协议无法共享物理通道；只有 Modbus，以及汇川、信捷、台达的 RTU，支持绑定通道")];
        if (SoftElementByteOrder.Applies(device.Protocol) && !SoftElementByteOrder.IsRtu(device))
            return [new ValidationIssue("device.channel.serialOnly", nameof(Device.ChannelId),
                "汇川、信捷、台达只有 RTU 可以绑定通道，TCP 保持一设备一条连接")];
        var channel = await db.Channels.AsNoTracking().FirstOrDefaultAsync(x => x.Id == channelId, ct);
        if (channel is null)
            return [new ValidationIssue("device.channel.notFound", nameof(Device.ChannelId), "通道不存在")];
        if (channel.Protocol != device.Protocol)
            return [new ValidationIssue("device.channel.mismatch", nameof(Device.ChannelId),
                $"通道「{channel.Name}」使用 {channel.Protocol}，与设备协议 {device.Protocol} 不一致")];
        if (ChannelProtocols.UsesSerial(channel.Protocol))
        {
            device.SerialPort = channel.SerialPort;
            device.BaudRate = channel.BaudRate;
            device.DataBits = channel.DataBits;
            device.Parity = channel.Parity;
            device.StopBits = channel.StopBits;
        }
        else
        {
            device.Host = channel.Host;
            device.Port = channel.Port;
        }
        // 一条物理链路只有一个超时：成员设备的超时由通道统一决定。
        device.TimeoutMs = channel.TimeoutMs;
        return [];
    }

    /// <summary>备用通道同样是端点权威：保存时把通道端点写入备路径，运行时叠加才不会连到主键地址。</summary>
    public static async Task<IReadOnlyList<ValidationIssue>> ApplyStandbyChannelEndpointIssuesAsync(
        ConfigDbContext db, Device device, CancellationToken ct)
    {
        if (await ValidateStandbyChannelAsync(db, device, ct) is { } issue) return [issue];
        foreach (var path in DeviceAcquisitionRules.ExtraPaths(device))
        {
            if (path.ChannelId is not int channelId) continue;
            var channel = await db.Channels.AsNoTracking().FirstOrDefaultAsync(x => x.Id == channelId, ct);
            if (channel is null)
                return [new ValidationIssue("device.standby.channelNotFound", nameof(DeviceAcquisitionPath.ChannelId), "备用通道不存在")];
            DeviceAcquisitionRules.StampStandbyFromChannel(device, channel);
        }
        return [];
    }

    // 串口是独占资源：没有通道时，驱动为每台设备各打开一次 SerialPort，同一 COM 口上的
    // 第二台设备会在 Open() 失败后永久停留在重连退避（现场表现为"其中一台一直离线"）。
    // 绑定同一通道的设备共用一条链路（一次 Open、站号区分），因此只有"不同归属"才算冲突。
    private static async Task<ValidationIssue?> ValidateSerialBusAsync(ConfigDbContext db, Device device, CancellationToken ct, IConfiguredSerialProfiles? serialProfiles = null)
    {
        if (device.SimulationEnabled || !device.Enabled || !SoftElementByteOrder.OccupiesSerialPort(device)) return null;
        var port = device.SerialPort.Trim();
        var serial = ChannelProtocols.SerialCandidates;
        var others = (await db.Devices.AsNoTracking()
            .Where(x => x.Id != device.Id && x.Enabled && x.GatewayId == device.GatewayId && serial.Contains(x.Protocol))
            .ToListAsync(ct)).Where(SoftElementByteOrder.OccupiesSerialPort);
        var conflict = others.FirstOrDefault(x => string.Equals(x.SerialPort.Trim(), port, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
            && !SharesChannel(device, x));
        if (conflict is not null)
        {
            var owner = conflict.Name;
            var message = conflict.Protocol != device.Protocol
                ? $"串口 {port} 已被启用设备「{owner}」占用。不同协议不能共用同一条串口，请改用其它串口。"
                : device.ChannelId is null
                    ? $"串口 {port} 已被启用设备「{owner}」占用。要让同一 RS-485 总线上的多台从站共享串口，请创建「通道」并把两台设备绑定到同一通道；否则请改用其它串口，或改用 Modbus RTU over TCP。"
                    : conflict.ChannelId is null
                        ? $"串口 {port} 已被启用设备「{owner}」独占。请把该设备也绑定到同一通道，或改用其它串口。"
                        : $"串口 {port} 已被另一条通道上的设备「{owner}」占用。同一串口只能由一个通道独占，请改用其它串口。";
            return new ValidationIssue("device.serial.portConflict", nameof(Device.SerialPort), message);
        }

        var owners = await SerialPortOccupancyQuery.LoadAsync(db, serialProfiles, ct, exceptDeviceId: device.Id);
        var occupancy = SerialPortOccupancy.Conflict(owners, port, ignore: owner =>
            owner.Kind == SerialPortOccupancy.Device
            || (owner.Kind == SerialPortOccupancy.Channel && device.ChannelId is int bound && owner.Id == bound));
        return occupancy is null ? null : new ValidationIssue("device.serial.portConflict", nameof(Device.SerialPort), occupancy);
    }

    // 同一通道上的站号必须唯一：否则两台设备的请求会打到同一个从站，读数互相覆盖。
    private static async Task<ValidationIssue?> ValidateSharedBusStandbyAsync(ConfigDbContext db, Device device, int? excludeDeviceId, CancellationToken ct)
    {
        if (!device.Enabled) return null;
        var peers = (await db.Devices.AsNoTracking().IncludeAcquisitionPaths()
            .Where(x => x.Enabled && (excludeDeviceId == null || x.Id != excludeDeviceId) && x.Id != device.Id)
            .ToListAsync(ct)).Where(x => DeviceAcquisitionRules.SharesBusWith(device, x)).ToList();
        if (peers.Count == 0 && device.ChannelId is null && !DeviceAcquisitionRules.HasStandbyConfigured(device)) return null;
        return DeviceAcquisitionRules.ValidateSharedBusStandby(device, peers) is string message
            ? new ValidationIssue("device.standby.sharedBus", nameof(DeviceAcquisitionPath.ChannelId), message)
            : null;
    }

    private static async Task<ValidationIssue?> ValidateStandbyGatewayAsync(ConfigDbContext db, Device device, CancellationToken ct)
    {
        var ids = DeviceAcquisitionRules.ExtraPaths(device).Select(x => x.GatewayId).OfType<int>().ToList();
        foreach (var gatewayId in ids.Distinct())
        {
            if (!await db.Gateways.AnyAsync(x => x.Id == gatewayId, ct))
                return new ValidationIssue("device.standby.gatewayNotFound", nameof(DeviceAcquisitionPath.GatewayId), "备用网关不存在");
        }
        return null;
    }

    private static async Task<ValidationIssue?> ValidateStandbyChannelAsync(ConfigDbContext db, Device device, CancellationToken ct)
    {
        var channelIds = DeviceAcquisitionRules.ExtraPaths(device).Select(x => x.ChannelId).OfType<int>().ToList();
        foreach (var channelId in channelIds.Distinct())
        {
            if (!ChannelProtocols.Supports(device.Protocol))
                return new ValidationIssue("device.standby.channelProtocol", nameof(DeviceAcquisitionPath.ChannelId),
                    "该协议无法共享物理通道；备路径不能绑定通道");
            if (SoftElementByteOrder.Applies(device.Protocol) && !SoftElementByteOrder.IsRtu(device))
                return new ValidationIssue("device.standby.channelSerialOnly", nameof(DeviceAcquisitionPath.ChannelId),
                    "汇川、信捷、台达只有 RTU 可以绑定备用通道");
            var channel = await db.Channels.AsNoTracking().FirstOrDefaultAsync(x => x.Id == channelId, ct);
            if (channel is null)
                return new ValidationIssue("device.standby.channelNotFound", nameof(DeviceAcquisitionPath.ChannelId), "备用通道不存在");
            if (channel.Protocol != device.Protocol)
                return new ValidationIssue("device.standby.channelMismatch", nameof(DeviceAcquisitionPath.ChannelId),
                    $"备用通道「{channel.Name}」使用 {channel.Protocol}，与设备协议 {device.Protocol} 不一致");
        }
        return null;
    }

    private static async Task<ValidationIssue?> ValidateChannelStationAsync(ConfigDbContext db, Device device, CancellationToken ct)
    {
        if (device.ChannelId is not int channelId || !device.Enabled || !ChannelProtocols.Supports(device.Protocol)) return null;
        var others = await db.Devices.AsNoTracking()
            .Where(x => x.Id != device.Id && x.Enabled && x.ChannelId == channelId)
            .Select(x => new { x.Name, x.StationNumber })
            .ToListAsync(ct);
        var clash = others.FirstOrDefault(x => x.StationNumber == device.StationNumber);
        return clash is null
            ? null
            : new ValidationIssue("device.station.duplicate", nameof(Device.StationNumber),
                $"站号 {device.StationNumber} 已被同一通道上的设备「{clash.Name}」占用，请改用其它站号");
    }

    private static bool SharesChannel(Device left, Device right) =>
        left.ChannelId is int channelId && channelId == right.ChannelId && left.Protocol == right.Protocol;

    // 审计由 AuditInterceptor 在 SaveChanges 后自动落，这里只负责让运行时重新加载配置。
    private Task ReloadAsync(CancellationToken cancellationToken) => reloader.ReloadAsync(cancellationToken);
}

public enum DeviceCommandError
{
    None = 0,
    Validation,
    DuplicateName,
    Referenced,
    Conflict,
    ActiveMomentaryLease
}

public sealed record DeviceCommandResult(
    bool Success, DeviceCommandError Error, string Message, Device? Device,
    IReadOnlyList<ValidationIssue> Issues)
{
    public static DeviceCommandResult Succeeded(Device device) =>
        new(true, DeviceCommandError.None, string.Empty, device, []);

    public static DeviceCommandResult Failed(DeviceCommandError error, IReadOnlyList<ValidationIssue> issues) =>
        new(false, error, issues.Count > 0 ? issues[0].Message : string.Empty, null, issues);

    public static DeviceCommandResult Failed(DeviceCommandError error, string message) =>
        Failed(error, [new ValidationIssue(CodeFor(error), null, message)]);

    private static string CodeFor(DeviceCommandError error) => error switch
    {
        DeviceCommandError.Validation => "device.validation",
        DeviceCommandError.DuplicateName => "device.name.duplicate",
        DeviceCommandError.Referenced => "device.referenced",
        DeviceCommandError.Conflict => "device.conflict",
        DeviceCommandError.ActiveMomentaryLease => "device.momentary.unreleased",
        _ => "device.request"
    };
}
