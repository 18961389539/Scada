using System.Text.Json;
using Scada.Collector.Simulation;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Replay;
using Scada.Core.Simulation;
using Scada.Engine.Replay;
using Scada.Engine.Realtime;

namespace Scada.Collector.Tests;

public class DeterministicReplayTests
{
    private const long Start = 1_767_225_600_000;

    private static Device Device() => new()
    {
        Id = 1, Name = "现场测试台", Protocol = ProtocolType.ModbusTcp, Enabled = true,
        SimulationEnabled = true, PollIntervalMs = 1000, TimeoutMs = 3000,
        SimulationOptions = "{\"waveform\":0,\"periodSec\":10,\"min\":0,\"max\":100,\"noisePercent\":3,\"seed\":0}"
    };

    private static ReplayConfiguration Configuration() => new()
    {
        ProductVersion = "test-1",
        ConfigVersion = "cfg-1",
        ConfigContentHash = "abc123",
        Devices = [Device()],
        Tags =
        [
            new Tag
            {
                Id = 101, DeviceId = 1, Name = "炉温", Kind = TagKind.Physical,
                DataType = TagDataType.Float, MinValue = 0, MaxValue = 100, Unit = "℃"
            },
            new Tag
            {
                Id = 102, Name = "折算值", Kind = TagKind.Calculated, DataType = TagDataType.Double,
                Expression = "#101 * 2 + 1", CalculationEnabled = true, CalculationIntervalMs = 1000,
                InputMaxAgeMs = 5000, ArchiveMode = ArchiveMode.OnChange
            }
        ],
        AlarmRules =
        [
            new AlarmRule
            {
                Id = 201, Key = "high", TagId = 101, Type = AlarmRuleType.High, Threshold = 80,
                DelaySec = 2, RecoverDeadband = 2, OffDelaySec = 1, Level = AlarmLevel.Critical, Enabled = true
            },
            new AlarmRule
            {
                Id = 202, Key = "bad-quality", TagId = 101, Type = AlarmRuleType.BadQuality,
                DelaySec = 1, Level = AlarmLevel.Warning, Enabled = true
            }
        ]
    };

    private static ReplayScenario Scenario(
        long seed = 42,
        params ReplayInjection[] injections) => new()
    {
        Id = "case-1", Name = "现场问题复现", Seed = seed, StartUtcMs = Start,
        TickMs = 1000, DurationMs = 30_000, Injections = injections.ToList()
    };

    private static ReplayPackage Run(ReplayConfiguration configuration, ReplayScenario scenario)
    {
        var package = new DeterministicScenarioRunner().Run(configuration, scenario);
        var evaluated = new ReplayEvaluator().Evaluate(package);
        package.AlarmEvents = evaluated.AlarmEvents.ToList();
        package.CalcSamples = evaluated.CalcSamples.ToList();
        ReplayPackageCodec.Seal(package);
        return package;
    }

    [Fact]
    public void SimulationClockSeedNoiseAndSnapshotAreDeterministic()
    {
        var device = Device();
        var tags = new[] { new Tag { Id = 1, DeviceId = 1, Name = "t", Kind = TagKind.Physical, DataType = TagDataType.Float, MinValue = 0, MaxValue = 100 } };
        var options = new SimulationDeviceOptions { Waveform = SimulationWaveform.Random, PeriodSec = 5, Min = 0, Max = 100, NoisePercent = 25, Seed = 0 };
        var now = Start;
        var left = new SimulationRuntime(() => now);
        var right = new SimulationRuntime(() => now);

        var first = left.Read(device, options, tags);
        // 诊断快照与强制查询不得推进随机数，也不得改变下一次采集值。
        _ = left.Snapshot(device, options, tags);
        _ = left.Snapshot(device, options, tags);
        var expected = right.Read(device, options, tags);
        Assert.Equal(expected[0].Value, first[0].Value);
        Assert.Equal(first[0].Value, left.Read(device, options, tags)[0].Value);

        now += 1234;
        var laterLeft = left.Read(device, options, tags)[0].Value;
        var laterRight = right.Read(device, options, tags)[0].Value;
        Assert.Equal(laterLeft, laterRight);

        var zeroSeed = new SimulationDeviceOptions { Waveform = SimulationWaveform.Random, PeriodSec = 5, Min = 0, Max = 100, Seed = 0 };
        var zeroAgain = new SimulationDeviceOptions { Waveform = SimulationWaveform.Random, PeriodSec = 5, Min = 0, Max = 100, Seed = 0 };
        var a = new SimulationRuntime(() => Start).Read(device, zeroSeed, tags)[0].Value;
        var b = new SimulationRuntime(() => Start).Read(device, zeroAgain, tags)[0].Value;
        Assert.Equal(a, b);
    }

    [Fact]
    public void SameSeedProducesIdenticalPackageAndDifferentSeedDiffers()
    {
        var scenario = Scenario(42,
            new ReplayInjection { AtMs = 5_000, DurationMs = 2_000, Kind = ReplayInjectionKind.Disconnect, DeviceId = 1 },
            new ReplayInjection { AtMs = 10_000, DurationMs = 2_000, Kind = ReplayInjectionKind.BadQuality, DeviceId = 1, TagId = 101 },
            new ReplayInjection { AtMs = 14_000, DurationMs = 2_000, Kind = ReplayInjectionKind.Latency, DeviceId = 1, Value = 500 },
            new ReplayInjection { AtMs = 18_000, DurationMs = 2_000, Kind = ReplayInjectionKind.GatewayRestart, DeviceId = 1 },
            new ReplayInjection { AtMs = 22_000, DurationMs = 1_000, Kind = ReplayInjectionKind.HaSwitch, DeviceId = 1, Target = "standby" });

        var first = Run(Configuration(), scenario);
        var second = Run(Configuration(), Scenario(42,
            new ReplayInjection { AtMs = 5_000, DurationMs = 2_000, Kind = ReplayInjectionKind.Disconnect, DeviceId = 1 },
            new ReplayInjection { AtMs = 10_000, DurationMs = 2_000, Kind = ReplayInjectionKind.BadQuality, DeviceId = 1, TagId = 101 },
            new ReplayInjection { AtMs = 14_000, DurationMs = 2_000, Kind = ReplayInjectionKind.Latency, DeviceId = 1, Value = 500 },
            new ReplayInjection { AtMs = 18_000, DurationMs = 2_000, Kind = ReplayInjectionKind.GatewayRestart, DeviceId = 1 },
            new ReplayInjection { AtMs = 22_000, DurationMs = 1_000, Kind = ReplayInjectionKind.HaSwitch, DeviceId = 1, Target = "standby" }));
        var other = Run(Configuration(), Scenario(43));

        Assert.Equal(first.Manifest.ContentSha256, second.Manifest.ContentSha256);
        Assert.Equal(ReplayPackageCodec.Serialize(first), ReplayPackageCodec.Serialize(second));
        Assert.NotEqual(first.Manifest.ContentSha256, other.Manifest.ContentSha256);
        Assert.NotEqual(
            first.Samples.Select(x => x.Value).ToArray(),
            other.Samples.Select(x => x.Value).ToArray());
    }

    [Fact]
    public void InjectedFaultsHaveExplicitDeterministicSemantics()
    {
        var package = Run(Configuration(), Scenario(7,
            new ReplayInjection { AtMs = 3_000, DurationMs = 2_000, Kind = ReplayInjectionKind.Disconnect, DeviceId = 1 },
            new ReplayInjection { AtMs = 6_000, DurationMs = 2_000, Kind = ReplayInjectionKind.BadQuality, DeviceId = 1, TagId = 101 },
            new ReplayInjection { AtMs = 9_000, DurationMs = 2_000, Kind = ReplayInjectionKind.Latency, DeviceId = 1, Value = 500 },
            new ReplayInjection { AtMs = 12_000, DurationMs = 2_000, Kind = ReplayInjectionKind.GatewayRestart, DeviceId = 1 },
            new ReplayInjection { AtMs = 15_000, DurationMs = 1_000, Kind = ReplayInjectionKind.HaSwitch, DeviceId = 1, Target = "standby" }));

        Assert.Equal(2, package.Gaps.Count);
        Assert.Contains(package.Gaps, x => x.Reason == "device-disconnected" && x.FromTs == Start + 3_000 && x.ToTs == Start + 5_000);
        Assert.Contains(package.Gaps, x => x.Reason == "ha-switchover" && x.FromTs == Start + 15_000 && x.ToTs == Start + 16_000);
        Assert.DoesNotContain(package.Samples, x => x.TagId == 101 && x.Ts >= Start + 3_000 && x.Ts < Start + 5_000);
        Assert.Contains(package.Samples, x => x.TagId == 101 && x.Quality == TagQuality.Bad && x.Ts == Start + 6_000);
        Assert.Contains(package.Samples, x => x.ArrivalTs - x.Ts == 500 && x.Ts == Start + 9_000);
        Assert.Contains(package.Samples, x => x.Ts >= Start + 12_000 && x.Ts < Start + 14_000 && x.ArrivalTs >= Start + 14_000);
        Assert.Contains(package.DeviceEvents, x => x.Kind == "gateway_restart" && x.Ts == Start + 14_000);
        Assert.Contains(package.DeviceEvents, x => x.Kind == "standby_promoted" && x.Ts == Start + 16_000);
        Assert.Contains(package.Samples, x => x.Ts == Start + 16_000 && x.Source == "device:1@standby");
    }

    [Fact]
    public void DelayAlarmUsesVirtualTimersInsteadOfWallClock()
    {
        var configuration = Configuration();
        configuration.Tags = [configuration.Tags[0]];
        configuration.AlarmRules = [configuration.AlarmRules[0]];
        var package = Run(configuration, Scenario(1,
            new ReplayInjection { AtMs = 1_000, DurationMs = 5_000, Kind = ReplayInjectionKind.ForceValue, DeviceId = 1, TagId = 101, Value = 95 }));

        var raise = package.AlarmEvents.First(x => x.Kind == "raise");
        var recover = package.AlarmEvents.First(x => x.Kind == "recover");
        Assert.Equal(Start + 3_000, raise.Ts);
        Assert.Equal(Start + 7_000, recover.Ts);
        Assert.Equal("201", raise.RuleId.ToString());
    }

    [Fact]
    public void ReplayReevaluationMatchesAndChangedFormulaIsDetected()
    {
        var package = Run(Configuration(), Scenario(9,
            new ReplayInjection { AtMs = 4_000, DurationMs = 3_000, Kind = ReplayInjectionKind.Disconnect, DeviceId = 1 }));
        var evaluator = new ReplayEvaluator();
        var same = evaluator.Evaluate(package);
        var comparison = new ReplayComparisonService().Compare(
            package.AlarmEvents, same.AlarmEvents, package.CalcSamples, same.CalcSamples,
            inputGapCount: package.Gaps.Count);
        Assert.True(comparison.Equivalent, comparison.Summary);

        var changed = JsonSerializer.Deserialize<ReplayConfiguration>(JsonSerializer.Serialize(package.Configuration, ReplayPackageCodec.Json), ReplayPackageCodec.Json)!;
        changed.Tags.Single(x => x.Id == 102).Expression = "#101 * 3 + 1";
        var candidatePackage = new ReplayPackage
        {
            Configuration = changed, Scenario = package.Scenario, Samples = package.Samples, Gaps = package.Gaps
        };
        var candidate = evaluator.Evaluate(candidatePackage);
        var diff = new ReplayComparisonService().Compare(
            package.AlarmEvents, candidate.AlarmEvents, package.CalcSamples, candidate.CalcSamples,
            inputGapCount: package.Gaps.Count);
        Assert.False(diff.Equivalent);
        Assert.Contains(diff.Differences, x => x.Category == "calc-value" && x.TagId == 102);
    }

    [Fact]
    public void SanitizedPackageContainsNoSensitiveTermsAndStillReplays()
    {
        var configuration = Configuration();
        configuration.Devices[0].Name = "华东客户A-1号炉";
        configuration.Devices[0].Host = "10.20.30.40";
        configuration.Tags[0].Name = "客户专有温度点";
        configuration.AlarmRules[0].Message = "请立即联系张工";
        var package = Run(configuration, Scenario(11));
        package.Samples[0].Text = "批次SN-SECRET-9981";
        package.Samples[0].Error = "192.168.1.77 设备错误";
        package.Manifest.PackageId = "现场原始包";
        var result = new ReplaySanitizer().Sanitize(package, new ReplaySanitizeOptions
        {
            TimeShiftMs = 3_600_000,
            SensitiveTerms = ["华东客户A", "10.20.30.40", "张工", "SN-SECRET", "192.168.1.77", "现场原始包"]
        });

        var json = ReplayPackageCodec.Serialize(result.Package);
        foreach (var term in new[] { "华东客户A", "10.20.30.40", "张工", "SN-SECRET", "192.168.1.77", "现场原始包" })
            Assert.DoesNotContain(term, json, StringComparison.Ordinal);
        Assert.True(result.Package.Manifest.Redacted);
        Assert.Equal(3_600_000, result.Package.Manifest.TimeShiftMs);
        Assert.Null(result.Package.Samples[0].Text);
        Assert.All(result.Package.Samples, x => Assert.Equal(3_600_000, x.Ts - package.Samples.First(y => y.Sequence == x.Sequence).Ts));
        Assert.Equal(result.Package.Configuration.Devices[0].Name, result.LocalMap.Names["华东客户A-1号炉"]);
        Assert.Equal(result.Package.Configuration.Devices[0].Host, result.LocalMap.Hosts["10.20.30.40"]);

        var evaluated = new ReplayEvaluator().Evaluate(result.Package);
        var comparison = new ReplayComparisonService().Compare(
            result.Package.AlarmEvents, evaluated.AlarmEvents, result.Package.CalcSamples, evaluated.CalcSamples,
            inputGapCount: result.Package.Gaps.Count);
        Assert.True(comparison.Equivalent, comparison.Summary);

        var roundTrip = ReplayPackageCodec.Deserialize(json);
        Assert.Equal(result.Package.Manifest.ContentSha256, roundTrip.Manifest.ContentSha256);
        Assert.True(result.Package.Samples.Count > 0);
    }

    [Fact]
    public void TamperedPackageIsRejected()
    {
        var package = Run(Configuration(), Scenario(1));
        var json = ReplayPackageCodec.Serialize(package).Replace("\"value\":95", "\"value\":96", StringComparison.Ordinal);
        if (json == ReplayPackageCodec.Serialize(package))
        {
            // 演示正弦波形不含固定 95；直接篡改首个数值。
            var marker = $"\"value\":{package.Samples[0].Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}";
            json = ReplayPackageCodec.Serialize(package).Replace(marker, "\"value\":999.5", StringComparison.Ordinal);
        }
        Assert.Throws<InvalidDataException>(() => ReplayPackageCodec.Deserialize(json));
    }

    [Fact]
    public void FieldRecorderCapturesSamplesAlarmsCalculationsAndEvictionGap()
    {
        using var bus = new RealtimeBus();
        var now = Start;
        var recorder = new ReplayTraceRecorder(bus, new ReplayRecorderOptions { MaxSamples = 2 }, () => now);
        recorder.Record(new TagValue(101, 10, TagQuality.Good, Start, Start, Source: "device:1", Sequence: 1), Start + 10);
        recorder.Record(new TagValue(101, 20, TagQuality.Good, Start + 1000, Start + 1000, Source: "device:1", Sequence: 2), Start + 1010);
        recorder.Record(new TagValue(101, 30, TagQuality.Uncertain, Start + 2000, Start + 2000, Source: "device:1", Sequence: 3), Start + 2010);
        recorder.RecordAlarm(new ReplayAlarmEvent { RuleId = 201, TagId = 101, Kind = "raise", Ts = Start + 1500, Value = 20, Quality = TagQuality.Good, Level = AlarmLevel.Critical });
        recorder.RecordCalculation(new ReplayCalcSample { TagId = 102, Ts = Start + 1600, Value = 41, Quality = TagQuality.Good });
        now = Start + 3000;

        var package = recorder.Capture("field-1", Configuration(), Start, Start + 3000);
        Assert.Equal(ReplayFormat.KindFieldCapture, package.Manifest.Kind);
        Assert.Equal(2, package.Samples.Count);
        Assert.Equal([20d, 30d], package.Samples.Select(x => x.Value).ToArray());
        Assert.Single(package.AlarmEvents);
        Assert.Single(package.CalcSamples);
        Assert.Contains(package.Gaps, x => x.Reason == "recorder-buffer-evicted" && x.FromTs == Start && x.ToTs == Start);
        Assert.Equal(2, ReplayPackageCodec.Deserialize(ReplayPackageCodec.Serialize(package)).Samples.Count);
    }
}
