using System.Text.Json;
using Scada.Core.Entities;
using Scada.Core.Replay;

namespace Scada.Engine.Replay;

public sealed class ReplaySanitizeOptions
{
    /// <summary>整体平移时间，用于隐藏真实发生日期；不改变任何间隔。</summary>
    public long TimeShiftMs { get; set; }
    /// <summary>额外的敏感词清单（客户名、站点名、人名等），导出后逐项确认不再出现。</summary>
    public List<string> SensitiveTerms { get; set; } = [];
}

/// <summary>现场本地保留的还原映射，不写入脱敏回放包。</summary>
public sealed class ReplayRedactionMap
{
    public Dictionary<string, string> Names { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> Hosts { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> Sources { get; set; } = new(StringComparer.Ordinal);
}

public sealed record ReplaySanitizeResult(
    ReplayPackage Package,
    ReplayRedactionMap LocalMap,
    int RemovedTextValues,
    int RemovedErrorDetails,
    int ShiftedTimestamps);

public sealed class ReplaySanitizer
{
    public ReplaySanitizeResult Sanitize(ReplayPackage source, ReplaySanitizeOptions? options = null)
    {
        options ??= new ReplaySanitizeOptions();
        var package = JsonSerializer.Deserialize<ReplayPackage>(JsonSerializer.Serialize(source, ReplayPackageCodec.Json), ReplayPackageCodec.Json)
            ?? throw new InvalidDataException("无法复制回放包");
        ReplayPackageCodec.Normalize(package);
        var map = new ReplayRedactionMap();
        var removedText = 0;
        var removedErrors = 0;
        var shifted = 0;
        var sequence = 0;
        string Token(string? original, string prefix, Dictionary<string, string> table)
        {
            if (string.IsNullOrWhiteSpace(original)) return "";
            if (table.TryGetValue(original, out var existing)) return existing;
            var token = $"{prefix}-{++sequence}";
            table[original] = token;
            return token;
        }

        // 同一原始名称在不同类别中仍得到同一个顺序令牌，避免通过编号猜测真实对象。
        var nameSequence = 0;
        string NameToken(string? original, string prefix)
        {
            if (string.IsNullOrWhiteSpace(original)) return "";
            if (map.Names.TryGetValue(original, out var existing)) return existing;
            var token = $"{prefix}-{++nameSequence}";
            map.Names[original] = token;
            return token;
        }

        var config = package.Configuration;
        foreach (var device in config.Devices.OrderBy(x => x.Id))
        {
            device.Name = NameToken(device.Name, "device");
            if (!string.IsNullOrWhiteSpace(device.Host))
                device.Host = Token(device.Host, "host", map.Hosts);
            if (!string.IsNullOrWhiteSpace(device.OpcEndpointUrl))
                device.OpcEndpointUrl = "opc.tcp://redacted";
            device.OpcUserName = "";
            device.OpcPasswordProtected = null;
            device.ProtocolOptions = "";
            device.SerialPort = "redacted";
            device.AcquisitionPaths = [];
        }
        foreach (var tag in config.Tags.OrderBy(x => x.Id))
        {
            tag.Name = NameToken(tag.Name, "tag");
            tag.Description = null;
        }
        foreach (var rule in config.AlarmRules.OrderBy(x => x.Id))
        {
            rule.Key = $"rule-{rule.Id}";
            rule.Message = null;
            rule.MessageEn = null;
            rule.Cause = null;
            rule.CauseEn = null;
            rule.Action = null;
            rule.ActionEn = null;
            rule.OutOfServiceReason = null;
        }
        if (package.Scenario is { } scenario)
        {
            scenario.Name = NameToken(scenario.Name, "scenario");
            scenario.Id = NameToken(scenario.Id, "scenario");
            foreach (var injection in scenario.Injections)
                if (!string.IsNullOrWhiteSpace(injection.Reason)) injection.Reason = "redacted";
        }
        foreach (var sample in package.Samples)
        {
            if (sample.Text is not null) { sample.Text = null; removedText++; }
            if (sample.Error is not null) { sample.Error = null; removedErrors++; }
            if (!string.IsNullOrWhiteSpace(sample.Source))
                sample.Source = Token(sample.Source, "source", map.Sources);
        }
        foreach (var item in package.DeviceEvents)
            if (!string.IsNullOrWhiteSpace(item.Detail)) item.Detail = "redacted";
        foreach (var gap in package.Gaps)
            gap.Detail = null;
        foreach (var calc in package.CalcSamples)
            if (calc.Error is not null) { calc.Error = null; removedErrors++; }

        package.Manifest.PackageId = "pkg-" + ReplayPackageCodec.Sha256Hex(System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(package.Configuration, ReplayPackageCodec.Json)))[..12];
        package.Manifest.Redacted = true;
        package.Manifest.TimeShiftMs = checked(source.Manifest.TimeShiftMs + options.TimeShiftMs);

        if (options.TimeShiftMs != 0)
        {
            var shift = options.TimeShiftMs;
            package.Manifest.CreatedAtUtcMs += shift; shifted++;
            if (package.Scenario is { } shiftedScenario) { shiftedScenario.StartUtcMs += shift; shifted++; }
            foreach (var sample in package.Samples)
            {
                sample.Ts += shift; sample.SourceTs += shift; sample.ArrivalTs += shift; shifted += 3;
            }
            foreach (var item in package.DeviceEvents) { item.Ts += shift; shifted++; }
            foreach (var gap in package.Gaps) { gap.FromTs += shift; gap.ToTs += shift; shifted += 2; }
            foreach (var alarm in package.AlarmEvents) { alarm.Ts += shift; shifted++; }
            foreach (var calc in package.CalcSamples) { calc.Ts += shift; shifted++; }
        }

        ReplayPackageCodec.Normalize(package);
        var serialized = JsonSerializer.Serialize(package, ReplayPackageCodec.Json);
        foreach (var term in options.SensitiveTerms.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase))
            if (serialized.Contains(term, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"脱敏校验失败：导出内容仍包含敏感词“{term}”");
        ReplayPackageCodec.Seal(package);
        return new(package, map, removedText, removedErrors, shifted);
    }
}
