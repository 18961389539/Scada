using System.Globalization;
using Scada.Core.Entities;
using Scada.Core.Enums;

namespace Scada.Core.Acquisition;

public enum AcquisitionPathKind { Primary = 0, Standby = 1 }

public sealed record DeviceAcquisitionRoute(
    int PathId,
    int SortOrder,
    bool Enabled,
    int? GatewayId,
    int? ChannelId,
    string? Host,
    int? Port,
    string? SerialPort = null,
    int? BaudRate = null,
    int? DataBits = null,
    SerialParity? Parity = null,
    SerialStopBits? StopBits = null,
    int? TimeoutMs = null)
{
    public bool IsPrimary => PathId == DeviceAcquisitionRules.PrimaryPathId;
    public bool IsLocal => GatewayId is null;
    public AcquisitionPathKind Kind => IsPrimary ? AcquisitionPathKind.Primary : AcquisitionPathKind.Standby;
}

public interface IDeviceAcquisitionPaths
{
    DeviceAcquisitionRoute Resolve(Device device);
    Device Apply(Device device);
    bool HasStandby(Device device);
    AcquisitionPathKind Current(int deviceId);
    int CurrentPathId(int deviceId);
    event Action<int, AcquisitionPathKind, string>? PathChanged;
    /// <summary>活动路径集合变化时增加，供历史书写器等在配置版本未变时重载成员。</summary>
    int Version => 0;
}

public static class DeviceAcquisitionRules
{
    public const int DefaultFailoverHoldMs = 10_000;
    public const int DefaultSwitchbackHoldMs = 30_000;
    public const int MinHoldMs = 1_000;
    public const int MaxHoldMs = 600_000;
    public const int PrimaryPathId = 0;
    /// <summary>尚未入库的标量备路径合成标识，不与真实路径编号冲突。</summary>
    public const int LegacyStandbyPathId = -1;
    public const int MaxStandbyPaths = 3;

    public const string SharedBusStandbyMismatch = "共享通道上的设备必须使用相同的有序采集路径，否则切换时会把同一条总线拆到两个采集进程";
    public const string TooManyStandbyPaths = "一台设备最多配置 3 条采集备路径";
    public const string DuplicatePath = "备路径不能与主路径或其他备路径相同";
    public const string IncompletePath = "备路径需要备用通道，或备用主机和端口";
    public const string SimulationCannotHaveStandby = "仿真设备不能配置采集备路径";

    public static bool HasStandbyConfigured(Device device) => ExtraPaths(device).Count > 0;

    public static bool HasStandby(Device device) =>
        !device.SimulationEnabled && HasStandbyConfigured(device);

    public static IReadOnlyList<DeviceAcquisitionPath> StoredPaths(Device device) =>
        (device.AcquisitionPaths ?? []).OrderBy(x => x.SortOrder).ThenBy(x => x.Id).ToList();

    public static IReadOnlyList<DeviceAcquisitionPath> ExtraPaths(Device device)
    {
        var stored = StoredPaths(device);
        if (stored.Count > 0) return stored;
        if (!HasScalarStandby(device)) return [];
        return [ScalarAsPath(device)];
    }

    public static IReadOnlyList<DeviceAcquisitionRoute> AllRoutes(Device device, bool enabledOnly = false)
    {
        var list = new List<DeviceAcquisitionRoute> { PrimaryOf(device) };
        var order = 1;
        foreach (var path in ExtraPaths(device))
        {
            var route = RouteOf(path, order);
            order++;
            if (enabledOnly && !route.Enabled) continue;
            list.Add(route);
        }
        return list;
    }

    public static DeviceAcquisitionRoute? FindRoute(Device device, int pathId) =>
        AllRoutes(device).FirstOrDefault(x => x.PathId == pathId);

    public static DeviceAcquisitionRoute RouteOf(DeviceAcquisitionPath path, int? sortOrder = null)
    {
        var order = sortOrder ?? Math.Max(1, path.SortOrder);
        var id = path.Id > 0 ? path.Id : LegacyStandbyPathId - (order - 1);
        return new(
            id, order, path.Enabled, path.GatewayId, path.ChannelId,
            string.IsNullOrWhiteSpace(path.Host) ? null : path.Host.Trim(), path.Port,
            path.SerialPort, path.BaudRate, path.DataBits, path.Parity, path.StopBits, path.TimeoutMs);
    }

    public static string? Validate(Device device)
    {
        if (device.SimulationEnabled && HasStandbyConfigured(device))
            return SimulationCannotHaveStandby;
        if (device.FailoverHoldMs < MinHoldMs || device.FailoverHoldMs > MaxHoldMs)
            return $"切到备路径的保持时间须为 {MinHoldMs / 1000}～{MaxHoldMs / 1000} 秒";
        if (device.SwitchbackHoldMs < device.FailoverHoldMs || device.SwitchbackHoldMs > MaxHoldMs)
            return "回切保持时间须不短于切到备路径的保持时间，且不超过 600 秒";
        if (!HasStandby(device)) return null;

        var extras = ExtraPaths(device);
        if (extras.Count > MaxStandbyPaths) return TooManyStandbyPaths;
        var primaryKey = RouteKey(PrimaryOf(device));
        var seen = new HashSet<string> { primaryKey };
        foreach (var path in extras)
        {
            var route = RouteOf(path);
            if (path.ChannelId is null && (string.IsNullOrWhiteSpace(route.Host) || route.Port is not > 0))
                return IncompletePath;
            var key = RouteKey(route);
            if (key == primaryKey) return "备路径不能与主路径相同";
            if (!seen.Add(key)) return DuplicatePath;
        }
        return null;
    }

    public static bool SharesBusWith(Device left, Device right)
    {
        if (left.Id == right.Id) return false;
        if (left.ChannelId is int channel && channel == right.ChannelId) return true;
        var leftChannels = ExtraPaths(left).Select(x => x.ChannelId).OfType<int>().ToHashSet();
        var rightChannels = ExtraPaths(right).Select(x => x.ChannelId).OfType<int>().ToHashSet();
        if (left.ChannelId is int primary && rightChannels.Contains(primary)) return true;
        if (right.ChannelId is int otherPrimary && leftChannels.Contains(otherPrimary)) return true;
        return leftChannels.Overlaps(rightChannels);
    }

    public static bool SameStandbyRoute(Device left, Device right)
    {
        if (!HasStandby(left) && !HasStandby(right)) return true;
        if (HasStandby(left) != HasStandby(right)) return false;
        var a = AllRoutes(left, enabledOnly: false);
        var b = AllRoutes(right, enabledOnly: false);
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
        {
            if (a[i].Enabled != b[i].Enabled) return false;
            if (RouteKey(a[i]) != RouteKey(b[i])) return false;
            if (!SameSerial(a[i].SerialPort, b[i].SerialPort)) return false;
        }
        return true;
    }

    public static string? ValidateSharedBusStandby(Device device, IEnumerable<Device> peers)
    {
        if (!device.Enabled) return null;
        foreach (var peer in peers)
        {
            if (!peer.Enabled || !SharesBusWith(device, peer)) continue;
            if (!SameStandbyRoute(device, peer)) return SharedBusStandbyMismatch;
        }
        return null;
    }

    public static bool RouteIsLocal(Device device, AcquisitionPathKind path) =>
        path == AcquisitionPathKind.Standby
            ? (FindRoute(device, FirstStandbyPathId(device))?.IsLocal ?? StandbyOf(device).IsLocal)
            : PrimaryOf(device).IsLocal;

    public static bool RouteIsLocal(Device device, int pathId) =>
        FindRoute(device, pathId)?.IsLocal ?? pathId != PrimaryPathId && StandbyOf(device).IsLocal;

    public static List<List<Device>> SharedBusGroups(IEnumerable<Device> devices)
    {
        var list = devices.ToList();
        var parent = Enumerable.Range(0, list.Count).ToArray();
        int Find(int i) { while (parent[i] != i) i = parent[i] = parent[parent[i]]; return i; }
        void Union(int a, int b) { a = Find(a); b = Find(b); if (a != b) parent[b] = a; }
        for (var i = 0; i < list.Count; i++)
            for (var j = i + 1; j < list.Count; j++)
                if (SharesBusWith(list[i], list[j])) Union(i, j);
        return list.Select((device, i) => (device, root: Find(i)))
            .GroupBy(x => x.root)
            .Select(g => g.Select(x => x.device).ToList())
            .ToList();
    }

    public static bool SameAsPrimary(Device device)
    {
        if (!HasStandby(device)) return false;
        var primary = RouteKey(PrimaryOf(device));
        return ExtraPaths(device).Any(path => RouteKey(RouteOf(path)) == primary);
    }

    public static DeviceAcquisitionRoute PrimaryOf(Device device) =>
        new(PrimaryPathId, 0, true, device.GatewayId, device.ChannelId, device.Host, device.Port,
            device.SerialPort, device.BaudRate, device.DataBits, device.Parity, device.StopBits, device.TimeoutMs);

    public static int FirstStandbyPathId(Device device) =>
        ExtraPaths(device).Select(x => x.Id > 0 ? x.Id : LegacyStandbyPathId).DefaultIfEmpty(LegacyStandbyPathId).First();

    public static DeviceAcquisitionRoute StandbyOf(Device device)
    {
        var first = ExtraPaths(device).FirstOrDefault();
        if (first is not null) return RouteOf(first, 1);
        return RouteOf(ScalarAsPath(device), 1);
    }

    public static int ResolveStatePathId(Device device, DeviceAcquisitionState? state)
    {
        if (state is null) return PrimaryPathId;
        if (state.ActivePathId == PrimaryPathId && state.ActivePath != AcquisitionPathKind.Standby)
            return PrimaryPathId;
        if (state.ActivePathId != PrimaryPathId)
        {
            if (FindRoute(device, state.ActivePathId) is not null) return state.ActivePathId;
        }
        if (state.ActivePath == AcquisitionPathKind.Standby && HasStandby(device))
            return FirstStandbyPathId(device);
        return PrimaryPathId;
    }

    public static int? NextFailoverPathId(Device device, int currentPathId, bool localCollectionEnabled)
    {
        var routes = AllRoutes(device, enabledOnly: true);
        var index = -1;
        for (var i = 0; i < routes.Count; i++)
            if (routes[i].PathId == currentPathId) { index = i; break; }
        if (index < 0) index = 0;
        for (var i = index + 1; i < routes.Count; i++)
        {
            if (!localCollectionEnabled && routes[i].IsLocal) continue;
            return routes[i].PathId;
        }
        return null;
    }

    private static bool HasScalarStandby(Device device) =>
        device.StandbyGatewayId is not null || device.StandbyChannelId is not null
            || !string.IsNullOrWhiteSpace(device.StandbyHost) || device.StandbyPort is not null;

    private static DeviceAcquisitionPath ScalarAsPath(Device device)
    {
        var gateway = device.StandbyGatewayId is int standbyGateway
            ? standbyGateway
            : device.GatewayId is not null && HasStandbyEndpoint(device) ? null : device.GatewayId;
        var movingGateway = gateway != device.GatewayId;
        var channel = device.StandbyChannelId ?? (movingGateway ? null : device.ChannelId);
        var host = !string.IsNullOrWhiteSpace(device.StandbyHost) ? device.StandbyHost.Trim() : (movingGateway ? null : device.Host);
        var port = device.StandbyPort ?? (movingGateway ? null : device.Port);
        return new DeviceAcquisitionPath
        {
            Id = 0,
            DeviceId = device.Id,
            SortOrder = 1,
            Enabled = true,
            GatewayId = gateway,
            ChannelId = channel,
            Host = host,
            Port = port,
            SerialPort = device.StandbySerialPort,
            BaudRate = device.StandbyBaudRate,
            DataBits = device.StandbyDataBits,
            Parity = device.StandbyParity,
            StopBits = device.StandbyStopBits,
            TimeoutMs = device.StandbyTimeoutMs
        };
    }

    private static bool HasStandbyEndpoint(Device device) =>
        device.StandbyChannelId is not null || !string.IsNullOrWhiteSpace(device.StandbyHost) || device.StandbyPort is not null;

    public static Device Apply(Device device, DeviceAcquisitionRoute route)
    {
        var clone = device.Clone();
        clone.GatewayId = route.GatewayId;
        clone.ChannelId = route.ChannelId;
        if (route.Host is not null) clone.Host = route.Host;
        if (route.Port is int port) clone.Port = port;
        if (!route.IsPrimary)
        {
            if (!string.IsNullOrWhiteSpace(route.SerialPort))
            {
                clone.SerialPort = route.SerialPort;
                if (route.BaudRate is int baud) clone.BaudRate = baud;
                if (route.DataBits is int bits) clone.DataBits = bits;
                if (route.Parity is { } parity) clone.Parity = parity;
                if (route.StopBits is { } stop) clone.StopBits = stop;
            }
            if (route.TimeoutMs is int timeout) clone.TimeoutMs = timeout;
        }
        return clone;
    }

    public static void SyncScalarsFromPaths(Device device)
    {
        var first = StoredPaths(device).FirstOrDefault();
        if (first is null)
        {
            if (!HasScalarStandby(device)) return;
            return;
        }
        device.StandbyGatewayId = first.GatewayId;
        device.StandbyChannelId = first.ChannelId;
        device.StandbyHost = string.IsNullOrWhiteSpace(first.Host) ? null : first.Host.Trim();
        device.StandbyPort = first.Port;
        device.StandbySerialPort = first.SerialPort;
        device.StandbyBaudRate = first.BaudRate;
        device.StandbyDataBits = first.DataBits;
        device.StandbyParity = first.Parity;
        device.StandbyStopBits = first.StopBits;
        device.StandbyTimeoutMs = first.TimeoutMs;
    }

    public static void ReplaceStoredPaths(Device device, IEnumerable<DeviceAcquisitionPath> incoming)
    {
        device.AcquisitionPaths ??= [];
        var next = incoming.OrderBy(x => x.SortOrder).Take(MaxStandbyPaths).ToList();
        for (var i = 0; i < next.Count; i++) next[i].SortOrder = i + 1;
        var existing = device.AcquisitionPaths.OrderBy(x => x.SortOrder).ThenBy(x => x.Id).ToList();
        var keep = new HashSet<DeviceAcquisitionPath>();
        for (var i = 0; i < next.Count; i++)
        {
            var src = next[i];
            var row = i < existing.Count ? existing[i] : null;
            if (src.Id > 0)
                row = existing.FirstOrDefault(x => x.Id == src.Id) ?? row;
            if (row is null)
            {
                row = new DeviceAcquisitionPath { DeviceId = device.Id };
                device.AcquisitionPaths.Add(row);
            }
            row.SortOrder = src.SortOrder;
            row.Enabled = src.Enabled;
            row.GatewayId = src.GatewayId;
            row.ChannelId = src.ChannelId;
            row.Host = string.IsNullOrWhiteSpace(src.Host) ? null : src.Host.Trim();
            row.Port = src.Port;
            row.SerialPort = src.SerialPort;
            row.BaudRate = src.BaudRate;
            row.DataBits = src.DataBits;
            row.Parity = src.Parity;
            row.StopBits = src.StopBits;
            row.TimeoutMs = src.TimeoutMs;
            keep.Add(row);
        }
        foreach (var stale in existing.Where(x => !keep.Contains(x)).ToList())
            device.AcquisitionPaths.Remove(stale);
        SyncScalarsFromPaths(device);
    }

    public static void EnsureStoredPathFromScalars(Device device)
    {
        if (StoredPaths(device).Count > 0)
        {
            SyncScalarsFromPaths(device);
            return;
        }
        if (!HasScalarStandby(device)) return;
        device.AcquisitionPaths ??= [];
        device.AcquisitionPaths.Add(ScalarAsPath(device));
        var added = device.AcquisitionPaths[^1];
        added.Id = 0;
        added.SortOrder = 1;
        added.Enabled = true;
    }

    public static void ClearStandbyChannelEndpoint(Device device)
    {
        device.StandbySerialPort = null;
        device.StandbyBaudRate = null;
        device.StandbyDataBits = null;
        device.StandbyParity = null;
        device.StandbyStopBits = null;
        device.StandbyTimeoutMs = null;
        foreach (var path in StoredPaths(device))
        {
            path.SerialPort = null;
            path.BaudRate = null;
            path.DataBits = null;
            path.Parity = null;
            path.StopBits = null;
            path.TimeoutMs = null;
        }
    }

    public static bool NeedsStandbyChannelStamp(Device device, AcquisitionChannel? channel)
    {
        if (channel is null) return false;
        foreach (var path in PathsNeedingChannel(device, channel.Id))
        {
            if (ChannelProtocols.UsesSerial(channel.Protocol))
            {
                if (string.IsNullOrWhiteSpace(path.SerialPort)) return true;
            }
            else if (string.IsNullOrWhiteSpace(path.Host) && path.Port is null) return true;
        }
        return false;
    }

    public static bool TryStampUnstampedStandby(Device device, IReadOnlyDictionary<int, AcquisitionChannel> channels)
    {
        var needed = false;
        foreach (var channel in channels.Values)
            if (NeedsStandbyChannelStamp(device, channel)) needed = true;
        if (!needed) return false;
        EnsureStoredPathFromScalars(device);
        var changed = false;
        foreach (var path in StoredPaths(device))
        {
            if (path.ChannelId is not int channelId || !channels.TryGetValue(channelId, out var channel)) continue;
            if (ChannelProtocols.UsesSerial(channel.Protocol))
            {
                if (!string.IsNullOrWhiteSpace(path.SerialPort)) continue;
            }
            else if (!string.IsNullOrWhiteSpace(path.Host) || path.Port is not null) continue;
            StampPathFromChannel(path, channel);
            changed = true;
        }
        if (changed) SyncScalarsFromPaths(device);
        return changed;
    }

    public static int StampUnstampedStandby(IEnumerable<Device> devices, IReadOnlyDictionary<int, AcquisitionChannel> channels)
    {
        var count = 0;
        foreach (var device in devices)
            if (TryStampUnstampedStandby(device, channels)) count++;
        return count;
    }

    public static void StampStandbyFromChannel(Device device, AcquisitionChannel channel)
    {
        var path = StoredPaths(device).FirstOrDefault(x => x.ChannelId == channel.Id)
            ?? StoredPaths(device).FirstOrDefault();
        if (path is not null)
        {
            StampPathFromChannel(path, channel);
            SyncScalarsFromPaths(device);
            return;
        }
        if (ChannelProtocols.UsesSerial(channel.Protocol))
        {
            device.StandbySerialPort = channel.SerialPort;
            device.StandbyBaudRate = channel.BaudRate;
            device.StandbyDataBits = channel.DataBits;
            device.StandbyParity = channel.Parity;
            device.StandbyStopBits = channel.StopBits;
        }
        else
        {
            device.StandbyHost = channel.Host;
            device.StandbyPort = channel.Port;
            device.StandbySerialPort = null;
            device.StandbyBaudRate = null;
            device.StandbyDataBits = null;
            device.StandbyParity = null;
            device.StandbyStopBits = null;
        }
        device.StandbyTimeoutMs = channel.TimeoutMs;
    }

    private static void StampPathFromChannel(DeviceAcquisitionPath path, AcquisitionChannel channel)
    {
        if (ChannelProtocols.UsesSerial(channel.Protocol))
        {
            path.SerialPort = channel.SerialPort;
            path.BaudRate = channel.BaudRate;
            path.DataBits = channel.DataBits;
            path.Parity = channel.Parity;
            path.StopBits = channel.StopBits;
        }
        else
        {
            path.Host = channel.Host;
            path.Port = channel.Port;
            path.SerialPort = null;
            path.BaudRate = null;
            path.DataBits = null;
            path.Parity = null;
            path.StopBits = null;
        }
        path.TimeoutMs = channel.TimeoutMs;
    }

    private static IEnumerable<DeviceAcquisitionPath> PathsNeedingChannel(Device device, int channelId) =>
        ExtraPaths(device).Where(x => x.ChannelId == channelId);

    private static bool NeedsLegacyStamp(Device device, AcquisitionChannel channel)
    {
        if (device.StandbyChannelId != channel.Id) return false;
        if (ChannelProtocols.UsesSerial(channel.Protocol))
            return string.IsNullOrWhiteSpace(device.StandbySerialPort);
        return string.IsNullOrWhiteSpace(device.StandbyHost) && device.StandbyPort is null;
    }

    public static string RouteKey(DeviceAcquisitionRoute route)
    {
        var host = (route.Host ?? "").Trim().ToLowerInvariant();
        static string Id(int? value) => value is int number ? number.ToString(CultureInfo.InvariantCulture) : "_";
        return $"{Id(route.GatewayId)}|{Id(route.ChannelId)}|{host}|{Id(route.Port)}";
    }

    private static bool SameSerial(string? left, string? right)
    {
        var a = left ?? "";
        var b = right ?? "";
        if (a.Length == 0 && b.Length == 0) return true;
        return string.Equals(a, b, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }
}
