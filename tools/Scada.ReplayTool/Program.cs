using System.Text.Json;
using Scada.Collector.Simulation;
using Scada.Core.Replay;
using Scada.Engine.Replay;

namespace Scada.ReplayTool;

internal static class Program
{
    private static readonly JsonSerializerOptions PrettyJson = new(ReplayPackageCodec.Json) { WriteIndented = true };

    public static int Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintHelp();
            return 0;
        }
        try
        {
            return args[0].ToLowerInvariant() switch
            {
                "demo" => Demo(args),
                "simulate" => Simulate(args),
                "sanitize" => Sanitize(args),
                "replay" => Replay(args),
                "inspect" => Inspect(args),
                _ => Unknown(args[0])
            };
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or ArgumentException or InvalidOperationException or JsonException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine("错误：" + exception.Message);
            return 2;
        }
    }

    private static int Demo(string[] args)
    {
        var seed = long.Parse(Value(args, "--seed") ?? "42", System.Globalization.CultureInfo.InvariantCulture);
        var output = Value(args, "--output") ?? "repro-demo.scadareplay";
        var (configuration, scenario) = DemoScenario(seed);
        var package = Run(configuration, scenario);
        File.WriteAllText(output, ReplayPackageCodec.Serialize(package));
        PrintPackage(package, output);
        return 0;
    }

    private static int Simulate(string[] args)
    {
        var configPath = Required(args, "--config");
        var scenarioPath = Required(args, "--scenario");
        var output = Required(args, "--output");
        var configuration = JsonSerializer.Deserialize<ReplayConfiguration>(File.ReadAllText(configPath), ReplayPackageCodec.Json)
            ?? throw new InvalidDataException("配置文件为空");
        var scenario = JsonSerializer.Deserialize<ReplayScenario>(File.ReadAllText(scenarioPath), ReplayPackageCodec.Json)
            ?? throw new InvalidDataException("场景文件为空");
        var package = Run(configuration, scenario);
        File.WriteAllText(output, ReplayPackageCodec.Serialize(package));
        PrintPackage(package, output);
        return 0;
    }

    private static int Sanitize(string[] args)
    {
        var input = Required(args, "--input");
        var output = Required(args, "--output");
        var options = new ReplaySanitizeOptions
        {
            TimeShiftMs = long.Parse(Value(args, "--time-shift-ms") ?? "0", System.Globalization.CultureInfo.InvariantCulture)
        };
        var terms = Value(args, "--sensitive");
        if (!string.IsNullOrWhiteSpace(terms))
            options.SensitiveTerms.AddRange(terms.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        var package = ReplayPackageCodec.Deserialize(File.ReadAllText(input));
        var result = new ReplaySanitizer().Sanitize(package, options);
        File.WriteAllText(output, ReplayPackageCodec.Serialize(result.Package));
        var mapPath = Value(args, "--map");
        if (!string.IsNullOrWhiteSpace(mapPath))
            File.WriteAllText(mapPath, JsonSerializer.Serialize(result.LocalMap, PrettyJson));
        Console.WriteLine($"已脱敏导出：{output}");
        Console.WriteLine($"格式版本 {result.Package.Manifest.FormatVersion}；清除文本 {result.RemovedTextValues} 项、错误明细 {result.RemovedErrorDetails} 项、平移时间戳 {result.ShiftedTimestamps} 项");
        Console.WriteLine($"内容 SHA-256：{result.Package.Manifest.ContentSha256}");
        if (!string.IsNullOrWhiteSpace(mapPath)) Console.WriteLine($"还原映射仅保存在现场本机：{mapPath}（请勿随回放包发送）");
        return 0;
    }

    private static int Replay(string[] args)
    {
        var packagePath = Required(args, "--package");
        var package = ReplayPackageCodec.Deserialize(File.ReadAllText(packagePath));
        var configPath = Value(args, "--config");
        var configuration = string.IsNullOrWhiteSpace(configPath)
            ? package.Configuration
            : JsonSerializer.Deserialize<ReplayConfiguration>(File.ReadAllText(configPath), ReplayPackageCodec.Json)
                ?? throw new InvalidDataException("候选配置文件为空");
        var candidate = new ReplayPackage
        {
            Manifest = new ReplayManifest { PackageId = "candidate", Kind = package.Manifest.Kind, Seed = package.Manifest.Seed, TimeShiftMs = package.Manifest.TimeShiftMs },
            Scenario = package.Scenario,
            Configuration = configuration,
            Samples = package.Samples,
            Gaps = package.Gaps
        };
        var evaluated = new ReplayEvaluator().Evaluate(candidate);
        var compareOptions = new ReplayCompareOptions
        {
            AlarmTimeToleranceMs = long.Parse(Value(args, "--alarm-tolerance-ms") ?? "0", System.Globalization.CultureInfo.InvariantCulture)
        };
        var report = new ReplayComparisonService().Compare(
            package.AlarmEvents, evaluated.AlarmEvents, package.CalcSamples, evaluated.CalcSamples,
            compareOptions, package.Manifest.PackageId, string.IsNullOrWhiteSpace(configPath) ? "re-evaluated" : Path.GetFileName(configPath), package.Gaps.Count);
        report.Warnings.AddRange(evaluated.Warnings);
        var output = Value(args, "--output");
        var content = output is not null && output.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
            ? JsonSerializer.Serialize(report, PrettyJson)
            : report.ToMarkdown();
        if (string.IsNullOrWhiteSpace(output)) Console.Write(content);
        else File.WriteAllText(output, content);
        Console.WriteLine(report.Summary);
        Console.WriteLine(report.Equivalent ? "RESULT=PASS" : "RESULT=DIFF");
        return report.Equivalent ? 0 : 1;
    }

    private static int Inspect(string[] args)
    {
        var package = ReplayPackageCodec.Deserialize(File.ReadAllText(Required(args, "--package")));
        PrintPackage(package, Value(args, "--package")!);
        return 0;
    }

    private static ReplayPackage Run(ReplayConfiguration configuration, ReplayScenario scenario)
    {
        var package = new DeterministicScenarioRunner().Run(configuration, scenario);
        var evaluated = new ReplayEvaluator().Evaluate(package);
        package.AlarmEvents = evaluated.AlarmEvents.ToList();
        package.CalcSamples = evaluated.CalcSamples.ToList();
        ReplayPackageCodec.Seal(package);
        return package;
    }

    private static void PrintPackage(ReplayPackage package, string path)
    {
        Console.WriteLine($"回放包：{path}");
        Console.WriteLine($"编号 {package.Manifest.PackageId}；类型 {package.Manifest.Kind}；种子 {package.Manifest.Seed?.ToString() ?? "—"}；格式 v{package.Manifest.FormatVersion}");
        Console.WriteLine($"样本 {package.Manifest.SampleCount}；报警事件 {package.Manifest.AlarmEventCount}；计算输出 {package.Manifest.CalcSampleCount}；缺口 {package.Manifest.GapCount}");
        Console.WriteLine($"内容 SHA-256：{package.Manifest.ContentSha256}");
    }

    private static (ReplayConfiguration Configuration, ReplayScenario Scenario) DemoScenario(long seed)
    {
        var configuration = new ReplayConfiguration
        {
            ProductVersion = "replay-demo-1",
            ConfigVersion = "demo-v1",
            ConfigContentHash = "demo-config",
            AlarmRuleVersion = "alarm-v1",
            CalculationVersion = "calc-v1",
            TimeZoneId = "UTC",
            Devices =
            [
                new()
                {
                    Id = 1, Name = "演示仿真设备", Protocol = Scada.Core.Enums.ProtocolType.ModbusTcp,
                    Enabled = true, SimulationEnabled = true, PollIntervalMs = 1000, TimeoutMs = 3000,
                    SimulationOptions = "{\"waveform\":0,\"periodSec\":10,\"min\":0,\"max\":100,\"noisePercent\":2,\"seed\":0}"
                }
            ],
            Tags =
            [
                new()
                {
                    Id = 101, DeviceId = 1, Name = "温度", Kind = Scada.Core.Enums.TagKind.Physical,
                    DataType = Scada.Core.Enums.TagDataType.Float, MinValue = 0, MaxValue = 100, Unit = "℃"
                },
                new()
                {
                    Id = 102, Name = "温度折算", Kind = Scada.Core.Enums.TagKind.Calculated,
                    DataType = Scada.Core.Enums.TagDataType.Double, Expression = "#101 * 2 + 1", CalculationEnabled = true,
                    CalculationIntervalMs = 1000, InputMaxAgeMs = 5000, ArchiveMode = Scada.Core.Enums.ArchiveMode.OnChange
                }
            ],
            AlarmRules =
            [
                new()
                {
                    Id = 201, Key = "high-temperature", TagId = 101, Type = Scada.Core.Enums.AlarmRuleType.High,
                    Threshold = 80, DelaySec = 2, RecoverDeadband = 2, OffDelaySec = 1,
                    Level = Scada.Core.Enums.AlarmLevel.Critical, Enabled = true
                },
                new()
                {
                    Id = 202, Key = "temperature-bad-quality", TagId = 101, Type = Scada.Core.Enums.AlarmRuleType.BadQuality,
                    DelaySec = 1, Level = Scada.Core.Enums.AlarmLevel.Warning, Enabled = true
                }
            ]
        };
        var scenario = new ReplayScenario
        {
            Id = "demo-field-faults",
            Name = "演示：断线、坏质量、延迟、网关重启与主备切换",
            Seed = seed,
            StartUtcMs = 1_767_225_600_000,
            TickMs = 1000,
            DurationMs = 30_000,
            Injections =
            [
                new() { AtMs = 6_000, DurationMs = 3_000, Kind = ReplayInjectionKind.Disconnect, DeviceId = 1, Reason = "演示设备断线" },
                new() { AtMs = 12_000, DurationMs = 3_000, Kind = ReplayInjectionKind.BadQuality, DeviceId = 1, TagId = 101, Reason = "演示质量码异常" },
                new() { AtMs = 18_000, DurationMs = 2_000, Kind = ReplayInjectionKind.Latency, DeviceId = 1, Value = 500, Reason = "演示链路延迟" },
                new() { AtMs = 22_000, DurationMs = 2_000, Kind = ReplayInjectionKind.GatewayRestart, DeviceId = 1, Reason = "演示网关重启缓存续传" },
                new() { AtMs = 26_000, DurationMs = 1_000, Kind = ReplayInjectionKind.HaSwitch, DeviceId = 1, Target = "standby", Reason = "演示主备接管" }
            ]
        };
        return (configuration, scenario);
    }

    private static string Required(string[] args, string name) =>
        Value(args, name) ?? throw new ArgumentException($"缺少参数 {name}");

    private static string? Value(string[] args, string name)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                return i + 1 < args.Length ? args[i + 1] : null;
            if (args[i].StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
                return args[i][(name.Length + 1)..];
        }
        return null;
    }

    private static int Unknown(string command)
    {
        Console.Error.WriteLine("未知命令：" + command);
        PrintHelp();
        return 2;
    }

    private static void PrintHelp()
    {
        Console.WriteLine("scada-replay —— 确定性仿真、脱敏与离线回放对比工具");
        Console.WriteLine("  demo     --seed 42 --output repro.scadareplay");
        Console.WriteLine("  simulate --config replay-config.json --scenario scenario.json --output raw.scadareplay");
        Console.WriteLine("  sanitize --input raw.scadareplay --output safe.scadareplay [--time-shift-ms 3600000] [--sensitive 客户名;站点名] [--map local-map.json]");
        Console.WriteLine("  replay   --package safe.scadareplay [--config candidate.json] [--alarm-tolerance-ms 0] [--output report.md|report.json]");
        Console.WriteLine("  inspect  --package safe.scadareplay");
        Console.WriteLine("退出码：replay 一致=0，有差异=1，参数/文件/版本错误=2。");
    }
}
