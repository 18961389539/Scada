using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Replay;
using Scada.Core.Simulation;

namespace Scada.Collector.Simulation;

/// <summary>
/// 虚拟时钟驱动的确定性仿真场景执行器。一次运行只产生规范化输入、设备状态事件与显式缺口；
/// 报警/计算由引擎层在隔离内存中重算，避免采集层反向依赖引擎。
/// </summary>
public sealed class DeterministicScenarioRunner
{
    private sealed class PendingSample
    {
        public required ReplaySample Sample { get; init; }
        public required double LatencyMs { get; init; }
        public required int InjectionIndex { get; init; }
    }

    public ReplayPackage Run(ReplayConfiguration configuration, ReplayScenario scenario)
    {
        Validate(configuration, scenario);
        var start = scenario.StartUtcMs;
        var end = start + scenario.DurationMs;
        var package = new ReplayPackage
        {
            Manifest = new ReplayManifest
            {
                PackageId = $"sim-{scenario.Id}-{scenario.Seed}",
                Kind = ReplayFormat.KindSimulation,
                CreatedAtUtcMs = start,
                Seed = scenario.Seed
            },
            Scenario = scenario,
            Configuration = configuration
        };

        var devices = configuration.Devices.Where(x => x.Enabled && x.SimulationEnabled).OrderBy(x => x.Id).ToList();
        var tagsByDevice = configuration.Tags.Where(x => x.Kind == TagKind.Physical && x.DeviceId is not null)
            .GroupBy(x => x.DeviceId!.Value)
            .ToDictionary(g => g.Key, g => g.OrderBy(x => x.Id).ToList());
        var devicesById = devices.ToDictionary(x => x.Id);
        var nextPoll = devices.ToDictionary(x => x.Id, _ => start);
        var sequences = new Dictionary<int, long>();
        var globalSequence = 0L;
        var buffers = scenario.Injections.Select(_ => new List<PendingSample>()).ToArray();
        var forced = new HashSet<(int DeviceId, int TagId)>();
        var released = new HashSet<(int DeviceId, int TagId)>();
        var haStandby = new HashSet<int>();
        var started = new HashSet<int>();
        var online = new Dictionary<int, bool>();
        var now = start;
        var runtime = new SimulationRuntime(() => now);

        PrecomputeDeclaredEventsAndGaps(scenario, devices, tagsByDevice, package);

        for (var elapsed = 0L; elapsed <= scenario.DurationMs; elapsed += scenario.TickMs)
        {
            now = start + elapsed;
            ApplyForces(runtime, scenario, elapsed, forced, released);
            foreach (var injection in scenario.Injections.Where(x => x.Kind == ReplayInjectionKind.HaSwitch))
            {
                var endsAt = injection.AtMs + Math.Max(0, injection.DurationMs);
                if (endsAt != elapsed) continue;
                foreach (var device in devices.Where(x => injection.DeviceId is null || injection.DeviceId == x.Id))
                {
                    if (!haStandby.Add(device.Id)) continue;
                    package.DeviceEvents.Add(new ReplayDeviceEvent
                    {
                        Ts = now,
                        DeviceId = device.Id,
                        Kind = "standby_promoted",
                        Detail = string.IsNullOrWhiteSpace(injection.Target) ? "备用节点接管采集" : $"备用节点 {injection.Target} 接管采集"
                    });
                }
            }

            foreach (var device in devices)
            {
                if (!tagsByDevice.TryGetValue(device.Id, out var tags) || tags.Count == 0) continue;
                var poll = Math.Max(1, device.PollIntervalMs);
                if (now < nextPoll[device.Id]) continue;
                while (nextPoll[device.Id] <= now) nextPoll[device.Id] += poll;

                var unavailable = IsDeviceCutOff(scenario, device.Id, elapsed);
                if (!online.TryGetValue(device.Id, out var wasOnline))
                {
                    wasOnline = !unavailable;
                    online[device.Id] = wasOnline;
                }

                if (unavailable != !wasOnline)
                {
                    online[device.Id] = !unavailable;
                    package.DeviceEvents.Add(new ReplayDeviceEvent
                    {
                        Ts = now,
                        DeviceId = device.Id,
                        Kind = unavailable ? "offline" : "online",
                        Detail = unavailable ? "断线/接管窗口内暂停采集" : "恢复采集"
                    });
                }

                if (unavailable) continue;
                if (started.Add(device.Id))
                {
                    package.DeviceEvents.Add(new ReplayDeviceEvent
                    {
                        Ts = now,
                        DeviceId = device.Id,
                        Kind = "started",
                        Detail = "仿真设备开始采集"
                    });
                }

                var options = SimulationOptions.Parse(device);
                options.Seed = DeriveSeed(scenario.Seed, device.Id, options.Seed);
                IReadOnlyList<RawTagValue> raw;
                try
                {
                    raw = runtime.Read(device, options, tags);
                }
                catch (IOException ex)
                {
                    package.Gaps.Add(new ReplayGap { FromTs = now, ToTs = now + poll, DeviceId = device.Id, Reason = "read-failed", Detail = ex.Message });
                    continue;
                }

                var badQuality = ActiveInjections(scenario, ReplayInjectionKind.BadQuality, device.Id, elapsed).ToList();
                var latency = ActiveInjections(scenario, ReplayInjectionKind.Latency, device.Id, elapsed)
                    .Select(x => Math.Max(0, x.Value ?? 0)).DefaultIfEmpty(0).Max();
                var gatewayIndex = ActiveInjectionIndex(scenario, ReplayInjectionKind.GatewayRestart, device.Id, elapsed);
                var source = haStandby.Contains(device.Id) ? $"device:{device.Id}@standby" : $"device:{device.Id}";

                foreach (var item in raw.OrderBy(x => x.TagId))
                {
                    var tag = tags.First(x => x.Id == item.TagId);
                    var quality = item.Quality;
                    var error = item.Error;
                    if (badQuality.Any(x => x.TagId is null || x.TagId == item.TagId))
                    {
                        quality = TagQuality.Bad;
                        error = "注入：数据质量码异常";
                    }
                    if (!double.IsFinite(item.Value)) continue;
                    sequences.TryGetValue(item.TagId, out var perTag);
                    sequences[item.TagId] = ++perTag;
                    var sample = new ReplaySample
                    {
                        Sequence = ++globalSequence,
                        TagId = item.TagId,
                        Ts = now,
                        SourceTs = item.SourceTs ?? now,
                        ArrivalTs = now + (long)Math.Round(latency),
                        Value = item.Value,
                        Quality = quality,
                        Text = item.Text,
                        Error = error,
                        Simulated = true,
                        Source = source
                    };
                    if (gatewayIndex >= 0)
                    {
                        buffers[gatewayIndex].Add(new PendingSample { Sample = sample, LatencyMs = latency, InjectionIndex = gatewayIndex });
                    }
                    else
                    {
                        package.Samples.Add(sample);
                    }
                }
            }

            for (var i = 0; i < scenario.Injections.Count; i++)
            {
                var injection = scenario.Injections[i];
                if (injection.Kind != ReplayInjectionKind.GatewayRestart || buffers[i].Count == 0) continue;
                var endsAt = injection.AtMs + Math.Max(0, injection.DurationMs);
                if (elapsed < endsAt) continue;
                foreach (var pending in buffers[i])
                {
                    pending.Sample.ArrivalTs = Math.Max(now, pending.Sample.Ts + (long)Math.Round(pending.LatencyMs));
                    package.Samples.Add(pending.Sample);
                }
                buffers[i].Clear();
                package.DeviceEvents.Add(new ReplayDeviceEvent
                {
                    Ts = now,
                    DeviceId = injection.DeviceId,
                    Kind = "gateway_restart",
                    Detail = "网关重启完成，缓存样本按原始采样时间续传"
                });
            }

        }

        ReplayPackageCodec.Normalize(package);
        package.Manifest.CreatedAtUtcMs = end;
        return package;
    }

    private static void Validate(ReplayConfiguration configuration, ReplayScenario scenario)
    {
        if (scenario.TickMs <= 0 || scenario.TickMs > 60_000) throw new ArgumentException("场景步长须为 1～60000 毫秒");
        if (scenario.DurationMs <= 0 || scenario.DurationMs > 24 * 60 * 60 * 1000) throw new ArgumentException("场景时长须为 1 毫秒～24 小时");
        if (scenario.StartUtcMs <= 0) throw new ArgumentException("场景开始时间须为 UTC Unix 毫秒");
        if (scenario.DurationMs / scenario.TickMs > 2_000_000) throw new ArgumentException("场景步数过多，请增大步长或缩短时长");
        if (configuration.Devices.Count == 0) throw new ArgumentException("回放配置中没有设备");
        var deviceIds = configuration.Devices.Select(x => x.Id).ToHashSet();
        var tagIds = configuration.Tags.Select(x => x.Id).ToHashSet();
        if (tagIds.Count != configuration.Tags.Count) throw new ArgumentException("回放配置包含重复测点编号");
        foreach (var rule in configuration.AlarmRules)
            if (!tagIds.Contains(rule.TagId)) throw new ArgumentException($"报警规则 #{rule.Id} 引用了不存在的测点 #{rule.TagId}");
        foreach (var injection in scenario.Injections)
        {
            if (injection.AtMs < 0 || injection.AtMs > scenario.DurationMs) throw new ArgumentException("注入事件时间超出场景范围");
            if (injection.DurationMs < 0) throw new ArgumentException("注入持续时间不能为负数");
            if (injection.AtMs % scenario.TickMs != 0 || (injection.DurationMs > 0 && injection.DurationMs % scenario.TickMs != 0))
                throw new ArgumentException("注入开始时间和持续时间须落在场景步长边界上，保证虚拟时钟顺序确定");
            if (injection.DeviceId is int id && !deviceIds.Contains(id)) throw new ArgumentException($"注入事件引用了不存在的设备 #{id}");
            if (injection.TagId is int tagId && !tagIds.Contains(tagId)) throw new ArgumentException($"注入事件引用了不存在的测点 #{tagId}");
            if (injection.Kind == ReplayInjectionKind.Latency && injection.Value is < 0 or > 3_600_000) throw new ArgumentException("延迟注入须为 0～3600000 毫秒");
        }
    }

    private static int DeriveSeed(long scenarioSeed, int deviceId, int configuredSeed)
    {
        unchecked
        {
            var value = (ulong)scenarioSeed;
            value ^= (ulong)configuredSeed * 0x9E3779B97F4A7C15UL;
            value ^= (ulong)deviceId * 0xBF58476D1CE4E5B9UL;
            value ^= value >> 30;
            value *= 0xBF58476D1CE4E5B9UL;
            value ^= value >> 27;
            value *= 0x94D049BB133111EBUL;
            value ^= value >> 31;
            return (int)(value & 0x7FFFFFFF);
        }
    }

    private static void ApplyForces(SimulationRuntime runtime, ReplayScenario scenario, long elapsed, HashSet<(int, int)> forced, HashSet<(int, int)> released)
    {
        foreach (var injection in scenario.Injections.Where(x => x.Kind is ReplayInjectionKind.ForceValue or ReplayInjectionKind.ReleaseValue))
        {
            if (injection.TagId is not int tagId) continue;
            var deviceId = injection.DeviceId ?? 0;
            if (deviceId <= 0) continue;
            var key = (deviceId, tagId);
            if (injection.Kind == ReplayInjectionKind.ReleaseValue)
            {
                if (elapsed >= injection.AtMs && released.Add(key)) runtime.Release(deviceId, tagId);
                continue;
            }
            var endsAt = injection.DurationMs > 0 ? injection.AtMs + injection.DurationMs : long.MaxValue;
            if (elapsed >= injection.AtMs && elapsed < endsAt)
            {
                if (forced.Add(key)) runtime.Force(deviceId, tagId, injection.Value ?? 0);
            }
            else if (elapsed >= endsAt && forced.Remove(key))
            {
                runtime.Release(deviceId, tagId);
                released.Add(key);
            }
        }
    }

    private static bool IsDeviceCutOff(ReplayScenario scenario, int deviceId, long elapsed) =>
        ActiveInjections(scenario, ReplayInjectionKind.Disconnect, deviceId, elapsed).Any()
        || ActiveInjections(scenario, ReplayInjectionKind.HaSwitch, deviceId, elapsed).Any();

    private static IEnumerable<ReplayInjection> ActiveInjections(ReplayScenario scenario, ReplayInjectionKind kind, int? deviceId, long elapsed) =>
        scenario.Injections.Where(x => x.Kind == kind
            && (x.DeviceId is null || deviceId is null || x.DeviceId == deviceId)
            && elapsed >= x.AtMs && elapsed < x.AtMs + Math.Max(1, x.DurationMs));

    private static int ActiveInjectionIndex(ReplayScenario scenario, ReplayInjectionKind kind, int? deviceId, long elapsed)
    {
        for (var i = 0; i < scenario.Injections.Count; i++)
        {
            var x = scenario.Injections[i];
            if (x.Kind == kind && (x.DeviceId is null || deviceId is null || x.DeviceId == deviceId)
                && elapsed >= x.AtMs && elapsed < x.AtMs + Math.Max(1, x.DurationMs)) return i;
        }
        return -1;
    }

    private static void PrecomputeDeclaredEventsAndGaps(
        ReplayScenario scenario,
        IReadOnlyList<Device> devices,
        IReadOnlyDictionary<int, List<Tag>> tagsByDevice,
        ReplayPackage package)
    {
        var start = scenario.StartUtcMs;
        var end = start + scenario.DurationMs;
        foreach (var injection in scenario.Injections)
        {
            var from = Math.Clamp(start + injection.AtMs, start, end);
            var to = Math.Clamp(start + injection.AtMs + Math.Max(1, injection.DurationMs), start, end);
            if (injection.Kind == ReplayInjectionKind.GatewayRestart)
            {
                package.DeviceEvents.Add(new ReplayDeviceEvent
                {
                    Ts = from, DeviceId = injection.DeviceId, Kind = "gateway_restarting",
                    Detail = "网关重启窗口内样本进入持久缓存，不丢弃"
                });
            }
            else if (injection.Kind == ReplayInjectionKind.HaSwitch)
            {
                package.DeviceEvents.Add(new ReplayDeviceEvent
                {
                    Ts = from, DeviceId = injection.DeviceId, Kind = "primary_lost",
                    Detail = string.IsNullOrWhiteSpace(injection.Reason) ? "主节点失联，等待备节点接管" : injection.Reason
                });
                foreach (var device in devices.Where(x => injection.DeviceId is null || x.Id == injection.DeviceId))
                    package.Gaps.Add(new ReplayGap
                    {
                        FromTs = from, ToTs = to, DeviceId = device.Id, Reason = "ha-switchover",
                        Detail = "主备接管窗口内没有可用采集来源"
                    });
            }
            else if (injection.Kind == ReplayInjectionKind.Disconnect)
            {
                foreach (var device in devices.Where(x => injection.DeviceId is null || x.Id == injection.DeviceId))
                    package.Gaps.Add(new ReplayGap
                    {
                        FromTs = from, ToTs = to, DeviceId = device.Id, Reason = "device-disconnected",
                        Detail = string.IsNullOrWhiteSpace(injection.Reason) ? "注入设备断线" : injection.Reason
                    });
            }
        }
    }
}
