using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;

namespace Scada.Core.Replay;

/// <summary>确定性仿真与现场回放包。回放只读输入并输出对比结果，不触碰实时总线、控制或现场设备。</summary>
public static class ReplayFormat
{
    public const int Version = 1;
    public const string Extension = ".scadareplay";
    public const string KindSimulation = "simulation";
    public const string KindFieldCapture = "field-capture";
}

public enum ReplayInjectionKind
{
    Disconnect,
    Latency,
    BadQuality,
    GatewayRestart,
    HaSwitch,
    ForceValue,
    ReleaseValue
}

/// <summary>注入时间均相对场景开始时刻；持续时间为 0 表示单点事件。</summary>
public sealed class ReplayInjection
{
    public long AtMs { get; set; }
    public long DurationMs { get; set; }
    public ReplayInjectionKind Kind { get; set; }
    public int? DeviceId { get; set; }
    public int? TagId { get; set; }
    /// <summary>延迟毫秒或强制写入值。</summary>
    public double? Value { get; set; }
    /// <summary>HA 目标节点等可选标识。</summary>
    public string? Target { get; set; }
    public string? Reason { get; set; }
}

public sealed class ReplayScenario
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public long Seed { get; set; }
    public long StartUtcMs { get; set; }
    public int TickMs { get; set; } = 1000;
    public int DurationMs { get; set; } = 60_000;
    public List<ReplayInjection> Injections { get; set; } = [];
}

/// <summary>回放所需的脱敏配置子集：设备、测点、报警规则。版本字段用于跨环境兼容核对。</summary>
public sealed class ReplayConfiguration
{
    public string ProductVersion { get; set; } = "unspecified";
    public string ConfigVersion { get; set; } = "unspecified";
    public string ConfigContentHash { get; set; } = "unspecified";
    public string AlarmRuleVersion { get; set; } = "unspecified";
    public string CalculationVersion { get; set; } = "unspecified";
    public string CalendarVersion { get; set; } = "unspecified";
    public string TimeZoneId { get; set; } = "UTC";
    public List<Device> Devices { get; set; } = [];
    public List<Tag> Tags { get; set; } = [];
    public List<AlarmRule> AlarmRules { get; set; } = [];
}

public sealed class ReplaySample
{
    /// <summary>确定性事件序号；同一包内唯一切用于稳定排序。</summary>
    public long Sequence { get; set; }
    public int TagId { get; set; }
    public long Ts { get; set; }
    public long SourceTs { get; set; }
    public long ArrivalTs { get; set; }
    public double Value { get; set; }
    public TagQuality Quality { get; set; }
    public string? Text { get; set; }
    public string? Error { get; set; }
    public bool Simulated { get; set; }
    public string? Source { get; set; }

    public TagValue ToTagValue() => new(TagId, Value, Quality, Ts, SourceTs, Error, null, Text, Simulated, null, null, Source, Sequence);
}

public sealed class ReplayDeviceEvent
{
    public long Ts { get; set; }
    public int? DeviceId { get; set; }
    public string Kind { get; set; } = "";
    public string Detail { get; set; } = "";
}

public sealed class ReplayGap
{
    public long FromTs { get; set; }
    public long ToTs { get; set; }
    public int? DeviceId { get; set; }
    public int? TagId { get; set; }
    public string Reason { get; set; } = "";
    public string? Detail { get; set; }
}

public sealed class ReplayAlarmEvent
{
    public int RuleId { get; set; }
    public int? TagId { get; set; }
    public string Kind { get; set; } = "";
    public long Ts { get; set; }
    public double Value { get; set; }
    public TagQuality Quality { get; set; }
    public AlarmLevel Level { get; set; }
    public bool Simulated { get; set; }
}

public sealed class ReplayCalcSample
{
    public int TagId { get; set; }
    public long Ts { get; set; }
    public double? Value { get; set; }
    public TagQuality Quality { get; set; }
    public string? Error { get; set; }
    public bool Simulated { get; set; }
}

public sealed class ReplayManifest
{
    public int FormatVersion { get; set; } = ReplayFormat.Version;
    public string PackageId { get; set; } = "";
    public string Kind { get; set; } = ReplayFormat.KindSimulation;
    public long CreatedAtUtcMs { get; set; }
    public bool Redacted { get; set; }
    public long TimeShiftMs { get; set; }
    public long? Seed { get; set; }
    public string ProductVersion { get; set; } = "unspecified";
    public string ConfigVersion { get; set; } = "unspecified";
    public string ConfigContentHash { get; set; } = "unspecified";
    public int SampleCount { get; set; }
    public int AlarmEventCount { get; set; }
    public int CalcSampleCount { get; set; }
    public int GapCount { get; set; }
    public string ContentSha256 { get; set; } = "";
}

public sealed class ReplayPackage
{
    public ReplayManifest Manifest { get; set; } = new();
    public ReplayScenario? Scenario { get; set; }
    public ReplayConfiguration Configuration { get; set; } = new();
    public List<ReplaySample> Samples { get; set; } = [];
    public List<ReplayDeviceEvent> DeviceEvents { get; set; } = [];
    public List<ReplayGap> Gaps { get; set; } = [];
    /// <summary>现场录制的基线，或仿真运行生成的基线。</summary>
    public List<ReplayAlarmEvent> AlarmEvents { get; set; } = [];
    public List<ReplayCalcSample> CalcSamples { get; set; } = [];
}

public static class ReplayPackageCodec
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true
    };

    public static void Normalize(ReplayPackage package)
    {
        package.Configuration.Devices = package.Configuration.Devices.OrderBy(x => x.Id).ToList();
        package.Configuration.Tags = package.Configuration.Tags.OrderBy(x => x.Id).ToList();
        package.Configuration.AlarmRules = package.Configuration.AlarmRules.OrderBy(x => x.Id).ToList();
        package.Samples = package.Samples.OrderBy(x => x.ArrivalTs).ThenBy(x => x.Sequence).ThenBy(x => x.TagId).ToList();
        package.DeviceEvents = package.DeviceEvents.OrderBy(x => x.Ts).ThenBy(x => x.DeviceId).ThenBy(x => x.Kind, StringComparer.Ordinal).ToList();
        package.Gaps = package.Gaps.OrderBy(x => x.FromTs).ThenBy(x => x.TagId).ThenBy(x => x.Reason, StringComparer.Ordinal).ToList();
        package.AlarmEvents = package.AlarmEvents.OrderBy(x => x.Ts).ThenBy(x => x.RuleId).ThenBy(x => x.Kind, StringComparer.Ordinal).ToList();
        package.CalcSamples = package.CalcSamples.OrderBy(x => x.Ts).ThenBy(x => x.TagId).ToList();
        package.Manifest.SampleCount = package.Samples.Count;
        package.Manifest.AlarmEventCount = package.AlarmEvents.Count;
        package.Manifest.CalcSampleCount = package.CalcSamples.Count;
        package.Manifest.GapCount = package.Gaps.Count;
        package.Manifest.ProductVersion = package.Configuration.ProductVersion;
        package.Manifest.ConfigVersion = package.Configuration.ConfigVersion;
        package.Manifest.ConfigContentHash = package.Configuration.ConfigContentHash;
    }

    public static string Seal(ReplayPackage package)
    {
        Normalize(package);
        package.Manifest.ContentSha256 = "";
        var digest = Sha256Hex(JsonSerializer.SerializeToUtf8Bytes(package, Json));
        package.Manifest.ContentSha256 = digest;
        return digest;
    }

    public static string Serialize(ReplayPackage package)
    {
        Seal(package);
        return JsonSerializer.Serialize(package, Json);
    }

    public static ReplayPackage Deserialize(string json)
    {
        var package = JsonSerializer.Deserialize<ReplayPackage>(json, Json)
            ?? throw new InvalidDataException("回放包为空或格式无效");
        if (package.Manifest.FormatVersion != ReplayFormat.Version)
            throw new InvalidDataException($"不支持的回放包格式版本：{package.Manifest.FormatVersion}，当前仅支持 {ReplayFormat.Version}");
        var declared = package.Manifest.ContentSha256;
        Normalize(package);
        package.Manifest.ContentSha256 = "";
        var actual = Sha256Hex(JsonSerializer.SerializeToUtf8Bytes(package, Json));
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(declared), Encoding.ASCII.GetBytes(actual)))
            throw new InvalidDataException("回放包内容摘要不匹配：文件可能损坏或被修改");
        package.Manifest.ContentSha256 = actual;
        return package;
    }

    public static string Sha256Hex(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}

/// <summary>报警产生/恢复或计算输出的可选观察者；现场采集录制器实现它，不改变原有落库与通知行为。</summary>
public interface IReplayEventSink
{
    void RecordAlarm(ReplayAlarmEvent alarm);
    void RecordCalculation(ReplayCalcSample sample);
}
