using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Protocols;
using Scada.Server.Projects;
using Scada.Server.Services;

namespace Scada.Server.Generation;

internal abstract class GenBase
{
    public string Action { get; set; } = "unchanged";
    public int? ExistingId { get; set; }
    public int? TempId { get; set; }
    public string? SourceFile { get; set; }
    public int? SourceRow { get; set; }
    public bool Touched { get; set; }
    public List<GenerationFieldChange> Changes { get; set; } = [];
    public string? Note { get; set; }
    public int RefId => ExistingId ?? TempId ?? 0;
}

internal sealed class GenDevice : GenBase
{
    public string OriginalName { get; set; } = "";
    public string Name { get; set; } = "";
    public Device? Original { get; set; }
    public required Device Spec { get; set; }
}

internal sealed class GenAsset : GenBase
{
    public string Code { get; set; } = "";
    public Asset? Original { get; set; }
    public required Asset Spec { get; set; }
}

internal sealed class GenTag : GenBase
{
    public string DeviceKey { get; set; } = "";
    public string Name { get; set; } = "";
    public string Key => DeviceKey + "|" + Name;
    public Tag? Original { get; set; }
    public required Tag Spec { get; set; }
}

internal sealed class GenRule : GenBase
{
    public string TagKey { get; set; } = "";
    public int TagId { get; set; }
    public string Key { get; set; } = "";
    public AlarmRule? Original { get; set; }
    public required AlarmRule Spec { get; set; }
}

internal sealed class GenScreen : GenBase
{
    public string Name { get; set; } = "";
    public int? AreaId { get; set; }
    public ScreenDocument? Document { get; set; }
    public string Json { get; set; } = "";
    public ProcessScreen? Original { get; set; }
}

internal sealed class GenPlanEntry : GenBase
{
    public string Key { get; set; } = "";
    public string Title { get; set; } = "";
    public int AssetRefId { get; set; }
    public MaintenancePlan? Original { get; set; }
    public required MaintenancePlan Spec { get; set; }
}

internal sealed class GenScenario : GenBase
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public bool BlockPublish { get; set; }
    public List<BusinessScenarioStep> Steps { get; set; } = [];
    public List<BusinessScenarioAssertion> Assertions { get; set; } = [];
    public string StepsJson { get; set; } = "[]";
    public string AssertionsJson { get; set; } = "[]";
    public ProjectBusinessScenario? Original { get; set; }
}

internal sealed class GenerationSnapshot
{
    public List<Area> Areas { get; set; } = [];
    public List<Device> Devices { get; set; } = [];
    public List<Tag> Tags { get; set; } = [];
    public List<AlarmRule> AlarmRules { get; set; } = [];
    public List<ProcessScreen> Screens { get; set; } = [];
    public List<Asset> Assets { get; set; } = [];
    public List<MaintenancePlan> MaintenancePlans { get; set; } = [];
    public List<ProjectBusinessScenario> Scenarios { get; set; } = [];
    public string Fingerprint { get; set; } = "";
}

internal sealed class GenerationPlan
{
    public List<GenDevice> Devices { get; } = [];
    public List<GenAsset> Assets { get; } = [];
    public List<GenTag> Tags { get; } = [];
    public List<GenRule> Rules { get; } = [];
    public List<GenScreen> Screens { get; } = [];
    public List<GenPlanEntry> Plans { get; } = [];
    public List<GenScenario> Scenarios { get; } = [];
    public List<GenerationConflict> Conflicts { get; set; } = [];
    public List<string> Warnings { get; set; } = [];
    public List<GenerationSourceSummary> Sources { get; set; } = [];
    public GenerationCounts Planned { get; set; } = new(0, 0, 0, 0, 0, 0, 0);
    public GenerationActionCounts Actions { get; set; } = new(0, 0, 0, 0, 0);
    public List<GenerationSectionDiff> Sections { get; set; } = [];
    public bool Truncated { get; set; }
    public string Fingerprint { get; set; } = "";
    public int WriteCount => Devices.Concat<GenBase>(Assets).Concat(Tags).Concat(Rules).Concat(Screens).Concat(Plans).Concat(Scenarios)
        .Count(x => x.Action is "add" or "update" or "rename");
}

internal sealed class GenerationPlanner
{
    private const int SectionEntryLimit = 300;

    private readonly GenerationSnapshot _snap;
    private readonly ParsedSources _src;
    private readonly string _strategy;
    private readonly GenerationPlan _plan = new();
    private readonly Dictionary<string, GenDevice> _deviceByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, GenDevice> _deviceByInputName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, GenTag> _tagByKey = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, GenTag> _generatedTagByInputKey = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, GenRule> _ruleByKey = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<GenRule>> _rulesByTagId = [];
    private readonly Dictionary<string, GenAsset> _assetByCode = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, GenPlanEntry> _planByKey = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, GenScreen> _screenByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, GenScenario> _scenarioByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, Area> _areaById = [];
    private readonly Dictionary<int, string> _deviceNameById = [];
    private readonly Dictionary<int, Tag> _tagById = [];
    private readonly HashSet<string> _explicitProtocol = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _bomDevices = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<int> _touchedDeviceIds = [];
    private readonly HashSet<string> _touchedDeviceNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<GenDevice> _touchedDevices = [];
    private readonly List<FlowStepInfo> _flowSteps = [];
    private readonly List<AlarmInputResult> _alarmResults = [];
    private readonly Dictionary<string, string> _bomRowFingerprint = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _inputRuleSignatures = new(StringComparer.OrdinalIgnoreCase);
    private int _nextTemp = -1;

    private GenerationPlanner(GenerationSnapshot snapshot, ParsedSources sources, string strategy)
    {
        _snap = snapshot;
        _src = sources;
        _strategy = strategy is "overwrite" or "rename" ? strategy : "skip";
    }

    private sealed record FlowStepInfo(int Order, string Name, string DeviceName, List<string> TagNames, string Description, bool Trend, string File, int Row);
    private sealed record AlarmInputResult(GenRule Rule, GenTag Tag, RawRow Row, bool ExpressionSkipped);

    public static GenerationPlan Build(GenerationSnapshot snapshot, ParsedSources sources, string strategy)
    {
        var planner = new GenerationPlanner(snapshot, sources, strategy);
        planner.Run();
        return planner._plan;
    }

    public static string StrategyOrSkip(string? value) => value?.Trim().ToLowerInvariant() is "overwrite" or "rename" ? value.Trim().ToLowerInvariant() : "skip";

    private int NextTemp() => _nextTemp--;

    private void Run()
    {
        _plan.Sources = _src.Summaries.ToList();
        _plan.Conflicts.AddRange(_src.Conflicts);
        _plan.Warnings.AddRange(_src.Warnings);
        _plan.Fingerprint = _snap.Fingerprint;
        InitExisting();
        ProcessBom();
        ProcessPoints();
        ProcessAlarms();
        ProcessFlow();
        ValidateAddressUniqueness();
        BuildScreens();
        BuildScenarios();
        BuildSummary();
    }

    private void InitExisting()
    {
        _areaById.Clear();
        foreach (var area in _snap.Areas) _areaById[area.Id] = area;
        _deviceNameById.Clear();
        foreach (var device in _snap.Devices)
        {
            _deviceNameById[device.Id] = device.Name;
            var entry = new GenDevice
            {
                ExistingId = device.Id, OriginalName = device.Name, Name = device.Name,
                Original = Clone(device), Spec = Clone(device)
            };
            _plan.Devices.Add(entry);
            _deviceByName[device.Name] = entry;
            _deviceByInputName[device.Name] = entry;
        }
        _tagById.Clear();
        foreach (var tag in _snap.Tags)
        {
            _tagById[tag.Id] = tag;
            if (tag.DeviceId is not int deviceId || !_deviceNameById.TryGetValue(deviceId, out var deviceName)) continue;
            var entry = new GenTag
            {
                ExistingId = tag.Id, DeviceKey = deviceName, Name = tag.Name,
                Original = Clone(tag), Spec = Clone(tag)
            };
            _plan.Tags.Add(entry);
            _tagByKey[deviceName + "|" + tag.Name] = entry;
        }
        foreach (var rule in _snap.AlarmRules)
        {
            var tag = _tagById.GetValueOrDefault(rule.TagId);
            var deviceName = tag?.DeviceId is int d && _deviceNameById.TryGetValue(d, out var dn) ? dn : "";
            var tagKey = tag is null ? "" : deviceName + "|" + tag.Name;
            var entry = new GenRule
            {
                ExistingId = rule.Id, TagId = rule.TagId, TagKey = tagKey, Key = rule.Key,
                Original = Clone(rule), Spec = Clone(rule)
            };
            _plan.Rules.Add(entry);
            _ruleByKey[TagKeyOf(entry.TagId, entry.Key)] = entry;
            if (!_rulesByTagId.TryGetValue(entry.TagId.ToString(CultureInfo.InvariantCulture), out var list))
                _rulesByTagId[entry.TagId.ToString(CultureInfo.InvariantCulture)] = list = [];
            list.Add(entry);
        }
        foreach (var screen in _snap.Screens)
        {
            var entry = new GenScreen
            {
                ExistingId = screen.Id, Name = screen.Name, AreaId = screen.AreaId,
                Json = screen.DraftJson, Original = Clone(screen)
            };
            _plan.Screens.Add(entry);
            _screenByName[screen.Name] = entry;
        }
        var assetCodeById = new Dictionary<int, string>();
        foreach (var asset in _snap.Assets)
        {
            assetCodeById[asset.Id] = asset.Code;
            var entry = new GenAsset
            {
                ExistingId = asset.Id, Code = asset.Code, Original = Clone(asset), Spec = Clone(asset)
            };
            _plan.Assets.Add(entry);
            _assetByCode[asset.Code] = entry;
        }
        foreach (var plan in _snap.MaintenancePlans)
        {
            var code = assetCodeById.GetValueOrDefault(plan.AssetId, $"#{plan.AssetId}");
            var entry = new GenPlanEntry
            {
                ExistingId = plan.Id, Key = code + "|" + plan.Title, Title = plan.Title, AssetRefId = plan.AssetId,
                Original = Clone(plan), Spec = Clone(plan)
            };
            _plan.Plans.Add(entry);
            _planByKey[entry.Key] = entry;
        }
        foreach (var scenario in _snap.Scenarios)
        {
            var entry = new GenScenario
            {
                ExistingId = scenario.Id, Name = scenario.Name, Description = scenario.Description,
                Enabled = scenario.Enabled, BlockPublish = scenario.BlockPublish,
                StepsJson = scenario.StepsJson, AssertionsJson = scenario.AssertionsJson,
                Original = Clone(scenario)
            };
            _plan.Scenarios.Add(entry);
            _scenarioByName[scenario.Name] = entry;
        }
    }

    private static string TagKeyOf(int tagId, string ruleKey) => tagId.ToString(CultureInfo.InvariantCulture) + "|" + ruleKey;

    private void ProcessBom()
    {
        foreach (var row in _src.Bom)
        {
            var deviceName = CleanName(row.Get("device"), 100);
            if (deviceName == "")
            {
                Error("invalid-bom", file: row.FileName, row: row.Row, target: row.Get("device"), message: "设备 BOM 缺少设备名称");
                continue;
            }
            var fingerprint = string.Join("|", row.Fields.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => x.Key + "=" + x.Value));
            if (_bomDevices.Contains(deviceName))
            {
                if (_bomRowFingerprint.GetValueOrDefault(deviceName) == fingerprint) continue;
                Error("duplicate-bom", file: row.FileName, row: row.Row, target: deviceName, message: $"设备 BOM 中“{deviceName}”出现多条不一致的记录");
                continue;
            }
            _bomDevices.Add(deviceName);
            _bomRowFingerprint[deviceName] = fingerprint;
            var device = UpsertDeviceFromBom(row, deviceName);
            if (device is null) continue;
            MarkTouched(device);
            UpsertAssetAndPlan(row, device, deviceName);
        }
    }

    private GenDevice? UpsertDeviceFromBom(RawRow row, string deviceName)
    {
        var existingEntry = _deviceByName.GetValueOrDefault(deviceName);
        var existing = existingEntry?.Original;
        var desired = existing is not null ? Clone(existing) : NewDefaultDevice(deviceName);
        desired.Name = deviceName;
        var protocolText = row.Get("protocol");
        if (protocolText != "")
        {
            var protocol = ParseProtocol(protocolText);
            if (protocol is null)
            {
                Error("invalid-protocol", file: row.FileName, row: row.Row, target: deviceName, message: $"无法识别协议“{protocolText}”");
                return null;
            }
            desired.Protocol = protocol.Value;
            _explicitProtocol.Add(deviceName);
            ApplyProtocolDefaults(desired);
        }
        if (row.Get("host") is { Length: > 0 } host)
        {
            if (desired.Protocol == ProtocolType.OpcUa) desired.OpcEndpointUrl = BuildOpcEndpoint(host, row.Get("port"), desired.OpcEndpointUrl);
            else desired.Host = host;
        }
        if (TryInt(row.Get("port"), out var port) && port is > 0 and <= 65535)
        {
            if (desired.Protocol == ProtocolType.OpcUa) desired.OpcEndpointUrl = BuildOpcEndpoint(ExtractOpcHost(desired.OpcEndpointUrl), port.Value.ToString(CultureInfo.InvariantCulture), desired.OpcEndpointUrl);
            else desired.Port = port.Value;
        }
        if (TryInt(row.Get("station"), out var station) && station is >= 0 and <= 255) desired.StationNumber = (byte)station.Value;
        if (row.Get("area") is { Length: > 0 } areaName)
        {
            var area = _snap.Areas.FirstOrDefault(x => string.Equals(x.Name, areaName, StringComparison.OrdinalIgnoreCase));
            if (area is null)
            {
                Warn("area-not-found", file: row.FileName, row: row.Row, target: deviceName, message: $"区域“{areaName}”不存在，已使用默认区域");
                desired.AreaId = Area.DefaultId;
            }
            else desired.AreaId = area.Id;
        }
        if (row.Has("enabled")) desired.Enabled = ParseBoolValue(row.Get("enabled"), true);
        if (existingEntry is null)
        {
            var added = new GenDevice
            {
                TempId = NextTemp(), Name = deviceName, OriginalName = deviceName, Spec = desired,
                Action = "add", Touched = true, SourceFile = row.FileName, SourceRow = row.Row
            };
            _plan.Devices.Add(added);
            _deviceByName[deviceName] = added;
            _deviceByInputName[deviceName] = added;
            return added;
        }
        existingEntry.Touched = true;
        var changes = DiffDevice(existingEntry.Spec, desired);
        if (changes.Count == 0) return existingEntry;
        if (_explicitProtocol.Contains(deviceName) || existingEntry.Spec.Protocol != desired.Protocol)
        {
            var existingTags = _snap.Tags.Count(x => x.DeviceId == existingEntry.ExistingId);
            if (existingTags > 0 && existingEntry.Spec.Protocol != desired.Protocol)
            {
                Error("device-protocol-conflict", file: row.FileName, row: row.Row, target: deviceName,
                    message: $"设备“{deviceName}”已有 {existingTags} 个测点，修改协议会使既有测点失效");
                return existingEntry;
            }
        }
        var resolved = ApplyDevicePolicy(existingEntry, desired, changes, row);
        return resolved;
    }

    private GenDevice ApplyDevicePolicy(GenDevice existingEntry, Device desired, List<GenerationFieldChange> changes, RawRow row)
    {
        switch (_strategy)
        {
            case "overwrite":
                existingEntry.Action = "update";
                existingEntry.Spec = desired;
                existingEntry.Changes = changes;
                existingEntry.Note = "覆盖现有设备配置";
                Warn("existing-conflict", file: row.FileName, row: row.Row, target: existingEntry.Name, message: $"设备“{existingEntry.Name}”已存在且配置不同，将按覆盖策略更新");
                return existingEntry;
            case "rename":
                var newName = UniqueName(existingEntry.Name, 100, _deviceByName.Keys);
                desired.Name = newName;
                var renamed = new GenDevice
                {
                    TempId = NextTemp(), Name = newName, OriginalName = existingEntry.Name, Spec = desired,
                    Action = "rename", Touched = true, SourceFile = row.FileName, SourceRow = row.Row,
                    Changes = changes, Note = $"设备同名冲突，改名为“{newName}”"
                };
                _plan.Devices.Add(renamed);
                _deviceByName[newName] = renamed;
                _deviceByInputName[existingEntry.Name] = renamed;
                Warn("existing-conflict", file: row.FileName, row: row.Row, target: existingEntry.Name, message: $"设备“{existingEntry.Name}”已存在且配置不同，将改名为“{newName}”");
                return renamed;
            default:
                existingEntry.Action = "skip";
                existingEntry.Changes = changes;
                existingEntry.Note = "同名设备已存在，按跳过策略保留现有配置";
                existingEntry.Touched = true;
                Warn("existing-conflict", file: row.FileName, row: row.Row, target: existingEntry.Name, message: $"设备“{existingEntry.Name}”已存在且配置不同，按跳过策略保留现有配置");
                return existingEntry;
        }
    }

    private GenDevice ResolveDeviceForPoint(RawRow row)
    {
        var deviceName = CleanName(row.Get("device"), 100);
        if (deviceName == "")
        {
            deviceName = "未命名设备";
            Warn("device-missing", file: row.FileName, row: row.Row, target: row.Get("name"), message: $"测点缺少设备，已归入“{deviceName}”");
        }
        if (_deviceByInputName.TryGetValue(deviceName, out var mapped)) return mapped;
        var existing = _deviceByName.GetValueOrDefault(deviceName);
        if (existing is not null)
        {
            _deviceByInputName[deviceName] = existing;
            existing.Touched = true;
            return existing;
        }
        var protocol = InferProtocolFromRow(row);
        var spec = NewDefaultDevice(deviceName);
        spec.Protocol = protocol;
        ApplyProtocolDefaults(spec);
        _explicitProtocol.Add(deviceName);
        var added = new GenDevice
        {
            TempId = NextTemp(), Name = deviceName, OriginalName = deviceName, Spec = spec,
            Action = "add", Touched = true, SourceFile = row.FileName, SourceRow = row.Row
        };
        _plan.Devices.Add(added);
        _deviceByName[deviceName] = added;
        _deviceByInputName[deviceName] = added;
        return added;
    }

    private void ApplyPointProtocolHint(GenDevice device, RawRow row)
    {
        if (_explicitProtocol.Contains(device.Name) || device.Action is not ("add" or "update")) return;
        if (row.Get("protocol") is { Length: > 0 } protocolText)
        {
            var protocol = ParseProtocol(protocolText);
            if (protocol is not null)
            {
                device.Spec.Protocol = protocol.Value;
                ApplyProtocolDefaults(device.Spec);
                _explicitProtocol.Add(device.Name);
            }
            return;
        }
        var inferred = InferProtocolFromRow(row);
        if (device.Spec.Protocol != inferred)
        {
            device.Spec.Protocol = inferred;
            ApplyProtocolDefaults(device.Spec);
        }
        _explicitProtocol.Add(device.Name);
    }

    private ProtocolType InferProtocolFromRow(RawRow row)
    {
        if (row.Get("protocol") is { Length: > 0 } text && ParseProtocol(text) is { } explicitProtocol) return explicitProtocol;
        var node = row.Get("nodeId");
        var address = row.Get("address");
        if (row.Kind == GenerationSourceKinds.OpcNodes || LooksLikeOpcNodeId(node) || LooksLikeOpcNodeId(address)) return ProtocolType.OpcUa;
        if (LooksLikeS7Address(address) || LooksLikeS7Address(node)) return ProtocolType.SiemensS7;
        return ProtocolType.ModbusTcp;
    }

    private void ProcessPoints()
    {
        foreach (var row in _src.Points)
        {
            var name = CleanName(row.Get("name"), 100);
            if (name == "")
            {
                Error("missing-name", file: row.FileName, row: row.Row, target: row.Get("device"), message: "缺少测点名称");
                continue;
            }
            var genDevice = ResolveDeviceForPoint(row);
            ApplyPointProtocolHint(genDevice, row);
            MarkTouched(genDevice);
            var tag = BuildTagSpec(row, genDevice, name, out var error);
            if (tag is null)
            {
                Error("invalid-tag", file: row.FileName, row: row.Row, target: $"{genDevice.Name}/{name}", message: error ?? "测点配置无效");
                continue;
            }
            var inputKey = genDevice.Name + "|" + name;
            if (_generatedTagByInputKey.TryGetValue(inputKey, out var previous))
            {
                var changes = DiffTag(previous.Spec, tag, ignoreName: true);
                if (previous.Action != "skip" && changes.Count == 0)
                {
                    _plan.Warnings.Add($"{row.FileName} 第 {row.Row} 行与前面重复，已合并：{genDevice.Name}/{name}");
                    continue;
                }
                Error("duplicate-tag", file: row.FileName, row: row.Row, target: $"{genDevice.Name}/{name}",
                    message: previous.Action == "skip" ? $"测点“{genDevice.Name}/{name}”与现有测点冲突且按跳过策略保留，输入中再次出现不同定义" : $"输入中包含多个不一致的测点定义：{genDevice.Name}/{name}");
                continue;
            }
            var existing = _tagByKey.GetValueOrDefault(inputKey);
            if (existing is null)
            {
                var added = new GenTag
                {
                    TempId = NextTemp(), DeviceKey = genDevice.Name, Name = name, Spec = tag,
                    Action = "add", Touched = true, SourceFile = row.FileName, SourceRow = row.Row
                };
                tag.DeviceId = genDevice.RefId;
                _plan.Tags.Add(added);
                _tagByKey[inputKey] = added;
                _generatedTagByInputKey[inputKey] = added;
                continue;
            }
            existing.Touched = true;
            var diff = DiffTag(existing.Spec, tag, ignoreName: true);
            if (diff.Count == 0)
            {
                ValidateTagRow(tag, genDevice, row);
                _generatedTagByInputKey[inputKey] = existing;
                continue;
            }
            switch (_strategy)
            {
                case "overwrite":
                    existing.Action = "update";
                    existing.Spec = tag;
                    tag.DeviceId = genDevice.RefId;
                    existing.Changes = diff;
                    existing.Note = "覆盖现有测点配置";
                    _generatedTagByInputKey[inputKey] = existing;
                    ValidateTagRow(tag, genDevice, row);
                    Warn("existing-conflict", file: row.FileName, row: row.Row, target: $"{genDevice.Name}/{name}", message: $"测点“{genDevice.Name}/{name}”已存在且配置不同，将按覆盖策略更新");
                    break;
                case "rename":
                    var newName = UniqueName(name, 100, _tagByKey.Keys.Where(k => k.StartsWith(genDevice.Name + "|", StringComparison.OrdinalIgnoreCase)).Select(k => k[(k.IndexOf('|') + 1)..]));
                    tag.Name = newName;
                    tag.DeviceId = genDevice.RefId;
                    var renamed = new GenTag
                    {
                        TempId = NextTemp(), DeviceKey = genDevice.Name, Name = newName, Spec = tag,
                        Action = "rename", Touched = true, SourceFile = row.FileName, SourceRow = row.Row,
                        Changes = diff, Note = $"测点同名冲突，改名为“{newName}”"
                    };
                    _plan.Tags.Add(renamed);
                    _tagByKey[genDevice.Name + "|" + newName] = renamed;
                    _generatedTagByInputKey[inputKey] = renamed;
                    ValidateTagRow(tag, genDevice, row);
                    Warn("existing-conflict", file: row.FileName, row: row.Row, target: $"{genDevice.Name}/{name}", message: $"测点“{genDevice.Name}/{name}”已存在且配置不同，将改名为“{newName}”");
                    break;
                default:
                    existing.Action = "skip";
                    existing.Changes = diff;
                    existing.Note = "同名测点已存在，按跳过策略保留现有配置";
                    _generatedTagByInputKey[inputKey] = existing;
                    Warn("existing-conflict", file: row.FileName, row: row.Row, target: $"{genDevice.Name}/{name}", message: $"测点“{genDevice.Name}/{name}”已存在且配置不同，按跳过策略保留现有配置");
                    break;
            }
        }
    }

    private void ValidateTagRow(Tag tag, GenDevice device, RawRow row)
    {
        // DeviceId 用临时正数占位满足结构校验，真正 ID 在应用阶段写入。
        var validationCopy = Clone(tag);
        validationCopy.DeviceId = Math.Abs(device.RefId);
        var error = ConfigurationValidator.Tag(validationCopy, device.Spec);
        if (error is not null)
            Error("invalid-tag", file: row.FileName, row: row.Row, target: $"{device.Name}/{tag.Name}", message: error);
    }

    private Tag? BuildTagSpec(RawRow row, GenDevice device, string name, out string? error)
    {
        error = null;
        var spec = new Tag
        {
            Kind = TagKind.Physical, Name = name, DeviceId = device.RefId,
            Description = NullIfEmpty(Truncate(row.Get("description"), 500)),
            ArchiveMode = ArchiveMode.OnChange, Scale = 1, Offset = 0,
            ArchivePeriodSec = 600, DbNumber = 1
        };
        var rawArea = row.Get("area");
        var rawAddress = row.Get("address");
        var rawNodeId = row.Get("nodeId");
        if (rawAddress == "" && rawNodeId != "" && !LooksLikeOpcNodeId(rawNodeId)) rawAddress = rawNodeId;
        var rawIoType = row.Get("ioType");
        if (rawIoType == "") rawIoType = NormalizeIoTypeFromDataType(row.Get("dataType"));
        var dataTypeText = row.Get("dataType");
        if (dataTypeText != "" && rawIoType != "" && IsIoTypeToken(dataTypeText) && !IsIoTypeToken(rawIoType)) rawIoType = dataTypeText;
        if (rawIoType != "" && IsIoTypeToken(dataTypeText)) dataTypeText = "";
        var deviceProtocol = device.Spec.Protocol;

        if (rawArea != "")
        {
            if (!TryParseArea(rawArea, out var area))
            {
                error = $"无法识别区域“{rawArea}”";
                return null;
            }
            spec.Area = area;
        }
        else if (LookLikeOpc(row, rawAddress, rawNodeId) || deviceProtocol == ProtocolType.OpcUa)
        {
            if (!LookLikeOpc(row, rawAddress, rawNodeId) && deviceProtocol == ProtocolType.OpcUa && (rawNodeId != "" || rawAddress != ""))
                spec.Area = TagArea.OpcNode;
            else
                spec.Area = TagArea.OpcNode;
        }
        else if (LooksLikeS7Address(rawAddress) || (deviceProtocol == ProtocolType.SiemensS7 && rawIoType == ""))
        {
            spec.Area = TagArea.DataBlock;
        }
        else if (rawIoType != "")
        {
            var io = rawIoType.Trim().ToUpperInvariant();
            var s7 = deviceProtocol == ProtocolType.SiemensS7;
            spec.Area = (io, s7) switch
            {
                ("DI", true) => TagArea.Input,
                ("DI", false) => TagArea.DiscreteInput,
                ("DO", true) => TagArea.Output,
                ("DO", false) => TagArea.Coil,
                ("AI", true) => TagArea.Input,
                ("AI", false) => TagArea.InputRegister,
                ("AO", true) => TagArea.Output,
                ("AO", false) => TagArea.HoldingRegister,
                _ => TagArea.HoldingRegister
            };
        }
        else if (deviceProtocol is ProtocolType.ModbusTcp or ProtocolType.ModbusRtu or ProtocolType.ModbusRtuOverTcp or ProtocolType.ModbusAscii)
        {
            spec.Area = TagArea.HoldingRegister;
        }
        else if (deviceProtocol == ProtocolType.SiemensS7)
        {
            spec.Area = TagArea.DataBlock;
        }
        else if (ProtocolCatalog.IsTextAddress(deviceProtocol) && rawAddress != "" && !LooksLikeNumeric(rawAddress))
        {
            spec.Area = TagArea.Address;
        }
        else if (rawAddress != "" && !LooksLikeNumeric(rawAddress) && !LooksLikeS7Address(rawAddress))
        {
            error = $"无法确定地址“{rawAddress}”的区域，请填写“区域”列或补充设备协议";
            return null;
        }

        if (spec.Area == TagArea.OpcNode)
        {
            if (rawNodeId == "" && !LooksLikeOpcNodeId(rawAddress)) { error = "OPC UA 测点缺少 NodeId"; return null; }
            spec.NodeId = rawNodeId != "" ? rawNodeId : rawAddress;
            spec.Address = 0;
            spec.BitOffset = 0;
        }
        else if (spec.Area == TagArea.Address)
        {
            spec.NodeId = rawAddress != "" ? rawAddress : rawNodeId;
            if (spec.NodeId == "") { error = "文本地址测点缺少地址"; return null; }
            spec.Address = 0;
            spec.BitOffset = 0;
        }
        else if (LooksLikeS7Address(rawAddress) && spec.Area is TagArea.DataBlock or TagArea.Memory or TagArea.Input or TagArea.Output)
        {
            if (!TryParseS7Address(rawAddress, spec, out error)) return null;
        }
        else
        {
            if (rawAddress == "")
            {
                error = "缺少地址";
                return null;
            }
            var normalizedAddress = rawAddress.Trim();
            if (spec.Area is TagArea.HoldingRegister or TagArea.InputRegister or TagArea.DiscreteInput or TagArea.Coil && normalizedAddress.Length == 5 && normalizedAddress.All(char.IsDigit))
            {
                var number = int.Parse(normalizedAddress, CultureInfo.InvariantCulture);
                if (number is >= 40001 and <= 49999) { spec.Area = TagArea.HoldingRegister; spec.Address = number - 40001; }
                else if (number is >= 30001 and <= 39999) { spec.Area = TagArea.InputRegister; spec.Address = number - 30001; }
                else if (number is >= 10001 and <= 19999) { spec.Area = TagArea.DiscreteInput; spec.Address = number - 10001; }
                else if (number is >= 1 and <= 9999) { spec.Area = TagArea.Coil; spec.Address = number - 1; }
                else if (!TryInt(normalizedAddress, out var plain)) { error = $"地址“{rawAddress}”无效"; return null; }
                else spec.Address = plain!.Value;
            }
            else if (!TryInt(normalizedAddress, out var parsedAddress))
            {
                error = $"地址“{rawAddress}”无效（寄存器地址应为整数，或使用 S7/OPC 地址格式）";
                return null;
            }
            else spec.Address = parsedAddress!.Value;
        }

        if (spec.Area == TagArea.DataBlock && row.Get("dbNumber") != "")
        {
            if (!TryInt(row.Get("dbNumber"), out var db)) { error = "DB 编号无效"; return null; }
            if (db is < 1 or > 65535) { error = "DB 编号须在 1～65535 之间"; return null; }
            spec.DbNumber = db!.Value;
        }
        else if (spec.Area == TagArea.DataBlock && spec.DbNumber < 1)
        {
            spec.DbNumber = 1;
        }
        if (row.Get("bitOffset") != "")
        {
            if (!TryInt(row.Get("bitOffset"), out var bit) || bit is < 0 or > 7) { error = "位偏移须在 0～7 之间"; return null; }
            spec.BitOffset = bit!.Value;
        }

        var s7Typed = LooksLikeS7Address(rawAddress) && spec.Area is TagArea.DataBlock or TagArea.Memory or TagArea.Input or TagArea.Output;
        if (dataTypeText != "")
        {
            if (!TryParseDataType(dataTypeText, out var dataType))
            {
                error = $"无法识别数据类型“{dataTypeText}”";
                return null;
            }
            spec.DataType = dataType;
        }
        else if (spec.Area is TagArea.Coil or TagArea.DiscreteInput) spec.DataType = TagDataType.Bool;
        else if (!s7Typed) spec.DataType = TagDataType.Float;
        if (spec.Area is TagArea.Coil or TagArea.DiscreteInput && spec.DataType != TagDataType.Bool)
        {
            error = "线圈/离散输入区域只能使用 Bool 类型";
            return null;
        }
        if (spec.DataType == TagDataType.String)
        {
            if (row.Get("textLength") != "")
            {
                if (!TryInt(row.Get("textLength"), out var len) || len is < 1 or > 254) { error = "文本长度须为 1～254 字节"; return null; }
                spec.TextLength = len!.Value;
            }
            else spec.TextLength = 32;
            if (spec.Scale != 1 || spec.Offset != 0) { spec.Scale = 1; spec.Offset = 0; }
        }

        if (row.Get("scale") != "" && TryDouble(row.Get("scale"), out var scale)) spec.Scale = scale;
        if (row.Get("offset") != "" && TryDouble(row.Get("offset"), out var offsetValue)) spec.Offset = offsetValue;
        if (row.Get("unit") != "") spec.Unit = Truncate(row.Get("unit"), 32);
        if (row.Get("writable") != "") spec.Writable = ParseBoolValue(row.Get("writable"), false);
        else if (rawIoType != "") spec.Writable = rawIoType.Trim().ToUpperInvariant() is "DO" or "AO";
        if (row.Get("archiveMode") != "")
        {
            if (!TryParseArchiveMode(row.Get("archiveMode"), out var archiveMode))
            {
                error = $"无法识别存储方式“{row.Get("archiveMode")}”";
                return null;
            }
            spec.ArchiveMode = archiveMode;
        }
        if (row.Get("deadband") != "" && TryDouble(row.Get("deadband"), out var deadband)) spec.Deadband = deadband;
        if (row.Get("archivePeriod") != "" && TryInt(row.Get("archivePeriod"), out var period)) spec.ArchivePeriodSec = period!.Value;
        if (row.Get("minValue") != "" && TryDouble(row.Get("minValue"), out var min)) spec.MinValue = min;
        if (row.Get("maxValue") != "" && TryDouble(row.Get("maxValue"), out var max)) spec.MaxValue = max;
        if (row.Get("scanRate") != "" && TryInt(row.Get("scanRate"), out var scanRate)) spec.ScanRateMs = scanRate!.Value;

        // 写入临时负数设备引用；引用 ID 在校验前克隆为绝对值占位。
        spec.DeviceId = device.RefId;
        if (spec.MinValue is double mn && spec.MaxValue is double mx && mn > mx)
        {
            error = "最小值不能大于最大值";
            return null;
        }
        return spec;
    }

    private bool LookLikeOpc(RawRow row, string address, string nodeId) =>
        row.Kind == GenerationSourceKinds.OpcNodes || LooksLikeOpcNodeId(nodeId) || LooksLikeOpcNodeId(address);

    private void ProcessAlarms()
    {
        foreach (var row in _src.Alarms)
        {
            var resolved = ResolveTagReference(row, out var tag, out var tagDevice);
            if (!resolved || tag is null || tagDevice is null)
            {
                var target = row.Get("device") + "/" + row.Get("name");
                Error("alarm-tag-missing", file: row.FileName, row: row.Row, target: target, message: $"报警引用的测点不存在：{target}");
                continue;
            }
            var rule = BuildRuleSpec(row, tag, out var error);
            if (rule is null)
            {
                Error("invalid-alarm", file: row.FileName, row: row.Row, target: $"{tagDevice.Name}/{tag.Name}", message: error ?? "报警规则无效");
                continue;
            }
            var signature = $"{tag.RefId}|{rule.Type}|{Fmt(rule.Threshold)}|{rule.Level}|{rule.Message}";
            if (!_inputRuleSignatures.Add(signature))
            {
                _plan.Warnings.Add($"{row.FileName} 第 {row.Row} 行与前面重复，已合并：{tagDevice.Name}/{tag.Name} {rule.Type}");
                continue;
            }
            var existing = FindExistingRule(tag, rule);
            if (existing is null)
            {
                rule.Key = EnsureRuleKey(tag, rule);
                var added = new GenRule
                {
                    TempId = NextTemp(), TagId = tag.RefId, TagKey = tag.Key, Key = rule.Key, Spec = rule,
                    Action = "add", Touched = true, SourceFile = row.FileName, SourceRow = row.Row
                };
                _plan.Rules.Add(added);
                _ruleByKey[TagKeyOf(tag.RefId, rule.Key)] = added;
                AddRuleToTagIndex(added);
                _alarmResults.Add(new AlarmInputResult(added, tag, row, rule.Type == AlarmRuleType.Expression));
                continue;
            }
            existing.Touched = true;
            var diff = DiffRule(existing.Spec, rule);
            if (diff.Count == 0)
            {
                _alarmResults.Add(new AlarmInputResult(existing, tag, row, rule.Type == AlarmRuleType.Expression));
                continue;
            }
            switch (_strategy)
            {
                case "overwrite":
                    existing.Action = "update";
                    existing.Spec = rule;
                    existing.Key = existing.Key;
                    rule.Key = existing.Key;
                    existing.Changes = diff;
                    existing.Note = "覆盖现有报警规则";
                    Warn("existing-conflict", file: row.FileName, row: row.Row, target: $"{tagDevice.Name}/{tag.Name}", message: $"报警规则“{tagDevice.Name}/{tag.Name} {rule.Type}”已存在且不同，将按覆盖策略更新");
                    _alarmResults.Add(new AlarmInputResult(existing, tag, row, rule.Type == AlarmRuleType.Expression));
                    break;
                case "rename":
                    rule.Key = EnsureRuleKey(tag, rule);
                    var added = new GenRule
                    {
                        TempId = NextTemp(), TagId = tag.RefId, TagKey = tag.Key, Key = rule.Key, Spec = rule,
                        Action = "rename", Touched = true, SourceFile = row.FileName, SourceRow = row.Row,
                        Changes = diff, Note = "同测点同类型报警规则已存在，按新增规则处理"
                    };
                    _plan.Rules.Add(added);
                    _ruleByKey[TagKeyOf(tag.RefId, rule.Key)] = added;
                    AddRuleToTagIndex(added);
                    Warn("existing-conflict", file: row.FileName, row: row.Row, target: $"{tagDevice.Name}/{tag.Name}", message: $"报警规则“{tagDevice.Name}/{tag.Name} {rule.Type}”已存在且不同，将作为新增规则创建");
                    _alarmResults.Add(new AlarmInputResult(added, tag, row, rule.Type == AlarmRuleType.Expression));
                    break;
                default:
                    existing.Action = "skip";
                    existing.Changes = diff;
                    existing.Note = "同测点同类型报警规则已存在，按跳过策略保留现有配置";
                    Warn("existing-conflict", file: row.FileName, row: row.Row, target: $"{tagDevice.Name}/{tag.Name}", message: $"报警规则“{tagDevice.Name}/{tag.Name} {rule.Type}”已存在且不同，按跳过策略保留现有配置");
                    _alarmResults.Add(new AlarmInputResult(existing, tag, row, rule.Type == AlarmRuleType.Expression));
                    break;
            }
        }
    }

    private void AddRuleToTagIndex(GenRule rule)
    {
        var key = rule.TagId.ToString(CultureInfo.InvariantCulture);
        if (!_rulesByTagId.TryGetValue(key, out var list)) _rulesByTagId[key] = list = [];
        list.Add(rule);
    }

    private GenRule? FindExistingRule(GenTag tag, AlarmRule desired)
    {
        if (tag.ExistingId is not int tagId) return null;
        if (!_rulesByTagId.TryGetValue(tagId.ToString(CultureInfo.InvariantCulture), out var rules)) return null;
        return rules.FirstOrDefault(x => x.Action is "unchanged" or "update" or "skip" && x.ExistingId is not null
            && x.Spec.Type == desired.Type && Math.Abs(x.Spec.Threshold - desired.Threshold) < 1e-6);
    }

    private string EnsureRuleKey(GenTag tag, AlarmRule rule)
    {
        var raw = $"{tag.DeviceKey}/{tag.Name}|{rule.Type}|{Fmt(rule.Threshold)}|{rule.Level}|{rule.Message}";
        var baseKey = "gen-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw))).ToLowerInvariant()[..12];
        var candidate = baseKey;
        var suffix = 1;
        while (_ruleByKey.ContainsKey(TagKeyOf(tag.RefId, candidate)))
            candidate = baseKey + "-" + (++suffix);
        return candidate;
    }

    private AlarmRule? BuildRuleSpec(RawRow row, GenTag tag, out string? error)
    {
        error = null;
        var tagRefId = tag.RefId;
        var rule = new AlarmRule
        {
            TagId = tagRefId < 0 ? -tagRefId : tagRefId, Enabled = true, Level = AlarmLevel.Warning, Category = AlarmCategory.Process,
            Consequence = AlarmConsequence.Major, ResponseTimeSec = 600
        };
        var typeText = row.Get("alarmType");
        if (typeText == "" && row.Get("threshold") != "") typeText = row.Get("threshold").StartsWith('-') ? "Low" : "High";
        if (!TryParseAlarmType(typeText, out var type))
        {
            error = $"无法识别报警类型“{typeText}”";
            return null;
        }
        rule.Type = type;
        if (row.Get("threshold") != "")
        {
            if (!TryDouble(row.Get("threshold"), out var threshold)) { error = $"报警阈值“{row.Get("threshold")}”无效"; return null; }
            rule.Threshold = threshold;
        }
        else if (type is not (AlarmRuleType.Discrete or AlarmRuleType.BadQuality or AlarmRuleType.StateChange))
        {
            error = $"报警类型 {type} 缺少阈值";
            return null;
        }
        if (row.Get("level") != "" && TryParseAlarmLevel(row.Get("level"), out var level)) rule.Level = level;
        if (row.Get("category") != "" && TryParseEnum<AlarmCategory>(row.Get("category"), out var category, ChineseCategoryMap)) rule.Category = category;
        if (row.Get("consequence") != "" && TryParseEnum<AlarmConsequence>(row.Get("consequence"), out var consequence, ChineseConsequenceMap)) rule.Consequence = consequence;
        if (row.Get("delaySec") != "" && TryInt(row.Get("delaySec"), out var delay)) rule.DelaySec = delay!.Value;
        if (row.Get("offDelaySec") != "" && TryInt(row.Get("offDelaySec"), out var offDelay)) rule.OffDelaySec = offDelay!.Value;
        if (row.Get("recoverDeadband") != "" && TryDouble(row.Get("recoverDeadband"), out var deadband)) rule.RecoverDeadband = deadband;
        if (row.Get("enabled") != "") rule.Enabled = ParseBoolValue(row.Get("enabled"), true);
        if (row.Get("bitIndex") != "" && TryInt(row.Get("bitIndex"), out var bit)) rule.BitIndex = bit;
        if (row.Get("activeWhen") != "" && TryParseEnum<AlarmActiveWhen>(row.Get("activeWhen"), out var activeWhen)) rule.ActiveWhen = activeWhen;
        rule.Message = NullIfEmpty(Truncate(row.Get("message"), 500)) ?? DefaultAlarmMessage(tag.Name, rule);
        rule.Cause = NullIfEmpty(Truncate(row.Get("cause"), 200));
        rule.Action = NullIfEmpty(Truncate(row.Get("action"), 200));
        rule.Expression = type == AlarmRuleType.Expression ? row.Get("expression") : null;
        var issues = ConfigurationValidator.AlarmIssues(rule);
        if (issues.Count > 0) { error = issues[0].Message; return null; }
        var tagSpec = tag.Spec;
        if (tagSpec.DataType == TagDataType.String)
        {
            error = "字符串测点不支持报警规则";
            return null;
        }
        if (rule.Type == AlarmRuleType.Discrete)
        {
            if (tagSpec.DataType == TagDataType.Bool)
            {
                if (rule.BitIndex is not null) { error = "Bool 测点的位报警不需要填写位号"; return null; }
            }
            else if (tagSpec.DataType is TagDataType.Int16 or TagDataType.UInt16 or TagDataType.Int32 or TagDataType.UInt32)
            {
                var maxBit = tagSpec.DataType is TagDataType.Int16 or TagDataType.UInt16 ? 15 : 31;
                if (rule.BitIndex is not int bitIndex) { error = "数值字位报警必须填写位号"; return null; }
                if (bitIndex > maxBit) { error = $"该测点位宽只支持 0～{maxBit} 位"; return null; }
            }
            else { error = "位报警只能用于 Bool 或整数字测点"; return null; }
        }
        if (rule.Type == AlarmRuleType.Expression && string.IsNullOrWhiteSpace(rule.Expression))
        {
            error = "复合条件报警必须填写表达式";
            return null;
        }
        if (rule.DelaySec > 3600 || rule.OffDelaySec > 3600) { error = "触发/恢复延时须在 0～3600 秒之间"; return null; }
        rule.TagId = tagRefId;
        return rule;
    }

    private string DefaultAlarmMessage(string tagName, AlarmRule rule) => rule.Type switch
    {
        AlarmRuleType.High => $"{tagName} 高限报警（阈值 {Fmt(rule.Threshold)}）",
        AlarmRuleType.HighHigh => $"{tagName} 高高限报警（阈值 {Fmt(rule.Threshold)}）",
        AlarmRuleType.Low => $"{tagName} 低限报警（阈值 {Fmt(rule.Threshold)}）",
        AlarmRuleType.LowLow => $"{tagName} 低低限报警（阈值 {Fmt(rule.Threshold)}）",
        AlarmRuleType.Discrete => $"{tagName} 状态报警",
        AlarmRuleType.BadQuality => $"{tagName} 通信质量异常",
        _ => $"{tagName} 复合条件报警"
    };

    private bool ResolveTagReference(RawRow row, out GenTag? tag, out GenDevice? device)
    {
        tag = null;
        device = null;
        var rawDevice = row.Get("device");
        var rawName = row.Get("name").Trim();
        if (rawDevice == "" && rawName.Contains('/'))
        {
            var index = rawName.LastIndexOf('/');
            rawDevice = rawName[..index].Trim();
            rawName = rawName[(index + 1)..].Trim();
        }
        if (rawDevice != "")
        {
            var dev = _deviceByInputName.GetValueOrDefault(rawDevice) ?? _deviceByName.GetValueOrDefault(rawDevice);
            if (dev is null) return false;
            device = dev;
            tag = _tagByKey.GetValueOrDefault(dev.Name + "|" + rawName);
            if (tag is null)
            {
                // 设备被改名后，输入中的测点可能仍按原始输入名查找：在生成结果中按测点名再找一次。
                tag = _plan.Tags.FirstOrDefault(x => x.Touched && string.Equals(x.Name, rawName, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(x.DeviceKey, dev.Name, StringComparison.OrdinalIgnoreCase));
            }
            return tag is not null;
        }
        var candidates = _plan.Tags.Where(x => string.Equals(x.Name, rawName, StringComparison.OrdinalIgnoreCase)).ToList();
        var touched = candidates.Where(x => x.Action is "add" or "update" or "rename").ToList();
        if (touched.Count == 1) candidates = touched;
        if (candidates.Count != 1) return false;
        tag = candidates[0];
        device = _deviceByName.GetValueOrDefault(tag.DeviceKey);
        return device is not null;
    }

    private void ProcessFlow()
    {
        foreach (var row in _src.Flow)
        {
            var order = TryInt(row.Get("order"), out var parsedOrder) ? parsedOrder!.Value : _flowSteps.Count + 1;
            var stepName = CleanName(row.Get("stepName"), 100);
            if (stepName == "") stepName = $"步骤 {order}";
            var deviceName = row.Get("device").Trim();
            var tagNames = SplitTagList(row.Get("tags"));
            var description = Truncate(row.Get("description"), 200);
            var trend = !row.Has("trend") || ParseBoolValue(row.Get("trend"), true);
            var resolvedDevice = deviceName;
            if (deviceName != "")
            {
                var dev = _deviceByInputName.GetValueOrDefault(deviceName) ?? _deviceByName.GetValueOrDefault(deviceName);
                if (dev is not null)
                {
                    resolvedDevice = dev.Name;
                    MarkTouched(dev);
                }
                else Warn("flow-device-missing", file: row.FileName, row: row.Row, target: deviceName, message: $"工艺流程引用的设备“{deviceName}”尚未在 BOM 或点位表中定义");
            }
            foreach (var tagName in tagNames)
            {
                var exists = _plan.Tags.Any(x => string.Equals(x.Name, tagName, StringComparison.OrdinalIgnoreCase) && (resolvedDevice == "" || string.Equals(x.DeviceKey, resolvedDevice, StringComparison.OrdinalIgnoreCase)))
                    || _plan.Tags.Any(x => string.Equals(x.Name, tagName, StringComparison.OrdinalIgnoreCase));
                if (!exists) Warn("flow-tag-missing", file: row.FileName, row: row.Row, target: tagName, message: $"工艺流程引用的测点“{tagName}”尚未定义，已忽略该引用");
            }
            _flowSteps.Add(new FlowStepInfo(order, stepName, resolvedDevice, tagNames, description, trend, row.FileName, row.Row));
        }
        _flowSteps.Sort((a, b) => a.Order.CompareTo(b.Order));
    }

    private void ValidateAddressUniqueness()
    {
        var groups = new Dictionary<string, List<GenTag>>(StringComparer.OrdinalIgnoreCase);
        foreach (var tag in _plan.Tags)
        {
            var addressKey = AddressKey(tag);
            if (addressKey == "") continue;
            if (!groups.TryGetValue(addressKey, out var list)) groups[addressKey] = list = [];
            list.Add(tag);
        }
        foreach (var (addressKey, list) in groups)
        {
            if (list.Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() <= 1) continue;
            if (!list.Any(x => x.Action is "add" or "update" or "rename")) continue;
            var generated = list.First(x => x.Action is "add" or "update" or "rename");
            var other = list.First(x => !ReferenceEquals(x, generated) && !string.Equals(x.Name, generated.Name, StringComparison.OrdinalIgnoreCase));
            Error("duplicate-address", file: generated.SourceFile ?? other.SourceFile, row: generated.SourceRow ?? other.SourceRow,
                target: $"{addressKey}", message: $"同一地址被多个测点占用：{generated.DeviceKey}/{generated.Name} 与 {other.DeviceKey}/{other.Name}");
        }
        foreach (var tag in _plan.Tags.Where(x => x.Action is "add" or "update" or "rename"))
        {
            var dev = _deviceByName.GetValueOrDefault(tag.DeviceKey);
            if (dev is null) continue;
            ValidateTagRow(tag.Spec, dev, new RawRow { FileName = tag.SourceFile ?? "", Row = tag.SourceRow ?? 0, Kind = "", Fields = [] });
        }
    }

    private string AddressKey(GenTag tag)
    {
        var spec = tag.Spec;
        var dev = _deviceByName.GetValueOrDefault(tag.DeviceKey);
        var deviceId = dev?.RefId ?? 0;
        return spec.Area is TagArea.OpcNode or TagArea.Address
            ? $"{deviceId}|{spec.Area}|{spec.NodeId}"
            : $"{deviceId}|{spec.Area}|{spec.DbNumber}|{spec.Address}|{spec.BitOffset}";
    }

    private void MarkTouched(GenDevice device)
    {
        device.Touched = true;
        if (_touchedDeviceIds.Add(device.RefId)) _touchedDevices.Add(device);
    }

    private List<GenTag> EffectiveTagsForDevice(string deviceName) =>
        _plan.Tags.Where(x => string.Equals(x.DeviceKey, deviceName, StringComparison.OrdinalIgnoreCase)
            && x.Action != "skip" || (string.Equals(x.DeviceKey, deviceName, StringComparison.OrdinalIgnoreCase) && x.Action == "skip" && x.ExistingId is not null)).ToList();

    private void BuildScreens()
    {
        foreach (var device in _touchedDevices.DistinctBy(x => x.RefId))
        {
            var tags = EffectiveTagsForDevice(device.Name)
                .Select(x => ToScreenTag(x, device.Name))
                .ToList();
            if (tags.Count == 0) continue;
            var document = GenerationScreenBuilder.BuildDeviceDiagnostic(device.Name, tags);
            RegisterScreen(ScreenName(device.Name + " · 诊断画面"), document, device.Spec.AreaId == Area.DefaultId && device.Spec.AreaId > 0 ? device.Spec.AreaId : null,
                null, null);
        }
        var touchedDeviceList = _touchedDevices.DistinctBy(x => x.RefId).ToList();
        var allTags = touchedDeviceList.SelectMany(d => EffectiveTagsForDevice(d.Name).Select(t => (d.Name, Tag: ToScreenTag(t, d.Name)))).ToList();
        if (allTags.Count == 0) return;
        var steps = _flowSteps.Select(x => new GenerationScreenBuilder.FlowStep(x.Order, x.Name, x.DeviceName, x.Description)).ToList();
        var overview = GenerationScreenBuilder.BuildOverview(steps, allTags.Select(x => x.Tag).ToList());
        RegisterScreen("基础 HMI · 工艺总览", overview, null, null, null);
        var analog = allTags.Where(x => !x.Tag.IsBool).ToList();
        if (analog.Count > 0)
        {
            var trend = GenerationScreenBuilder.BuildTrend(analog.Select(x => (x.Name, x.Tag)).ToList());
            RegisterScreen("趋势曲线总览", trend, null, null, null);
        }
    }

    private GenerationScreenBuilder.ScreenTag ToScreenTag(GenTag tag, string deviceName)
    {
        var spec = tag.Spec;
        var min = spec.MinValue is double mn && double.IsFinite(mn) ? mn : 0;
        var max = spec.MaxValue is double mx && double.IsFinite(mx) ? mx : 100;
        if (max <= min) max = min + 100;
        return new GenerationScreenBuilder.ScreenTag(tag.RefId, spec.Name, spec.Unit ?? "", min, max,
            spec.DataType == TagDataType.Bool, deviceName, spec.Description ?? "");
    }

    private string ScreenName(string baseName) => Truncate(baseName, 100);

    private void RegisterScreen(string name, ScreenDocument document, int? areaId, RawRow? row, string? note)
    {
        var json = JsonSerializer.Serialize(document, ProjectFormat.Json);
        var existing = _screenByName.GetValueOrDefault(name);
        if (existing is null)
        {
            var added = new GenScreen
            {
                TempId = NextTemp(), Name = name, AreaId = areaId, Document = document, Json = json,
                Action = "add", Touched = true, SourceFile = row?.FileName, SourceRow = row?.Row
            };
            _plan.Screens.Add(added);
            _screenByName[name] = added;
            return;
        }
        existing.Touched = true;
        var equal = JsonEqual(existing.Json, json);
        if (equal) return;
        var changes = new List<GenerationFieldChange> { new("画面文档", ScreenSummary(existing.Json), ScreenSummary(json)) };
        switch (_strategy)
        {
            case "overwrite":
                existing.Action = "update";
                existing.Document = document;
                existing.Json = json;
                existing.AreaId = areaId ?? existing.AreaId;
                existing.Changes = changes;
                existing.Note = "覆盖现有画面";
                Warn("existing-conflict", target: name, message: $"画面“{name}”已存在且内容不同，将按覆盖策略更新");
                break;
            case "rename":
                var newName = UniqueName(name, 100, _screenByName.Keys);
                var renamed = new GenScreen
                {
                    TempId = NextTemp(), Name = newName, AreaId = areaId, Document = document, Json = json,
                    Action = "rename", Touched = true, Changes = changes, Note = $"画面同名冲突，改名为“{newName}”"
                };
                _plan.Screens.Add(renamed);
                _screenByName[newName] = renamed;
                Warn("existing-conflict", target: name, message: $"画面“{name}”已存在且内容不同，将改名为“{newName}”");
                break;
            default:
                existing.Action = "skip";
                existing.Changes = changes;
                existing.Note = "同名画面已存在，按跳过策略保留现有画面";
                Warn("existing-conflict", target: name, message: $"画面“{name}”已存在且内容不同，按跳过策略保留现有画面");
                break;
        }
    }

    private void UpsertAssetAndPlan(RawRow row, GenDevice device, string deviceName)
    {
        var code = Truncate(row.Get("code"), 64);
        if (code == "") code = "BOM-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(deviceName))).ToLowerInvariant()[..8].ToUpperInvariant();
        var existingAsset = _assetByCode.GetValueOrDefault(code);
        var desired = existingAsset?.Original is not null ? Clone(existingAsset.Original) : new Asset
        {
            Code = code, AreaId = device.Spec.AreaId, Status = AssetStatus.InService, Enabled = true,
            CreatedTs = 0, UpdatedTs = 0, UpdatedBy = ""
        };
        desired.Code = code;
        desired.Name = deviceName;
        if (row.Has("category")) desired.Category = Truncate(row.Get("category"), 64);
        if (row.Has("model")) desired.Model = Truncate(row.Get("model"), 128);
        if (row.Has("manufacturer")) desired.Manufacturer = Truncate(row.Get("manufacturer"), 128);
        if (row.Has("serialNumber")) desired.SerialNumber = Truncate(row.Get("serialNumber"), 128);
        if (row.Has("location")) desired.Location = Truncate(row.Get("location"), 128);
        if (row.Has("description")) desired.Description = Truncate(row.Get("description"), 500);
        desired.AreaId = device.Spec.AreaId;
        desired.DeviceId = device.RefId;
        desired.UpdatedBy = "";
        if (existingAsset is null)
        {
            if (_plan.Assets.Any(x => x.Action == "add" && string.Equals(x.Code, code, StringComparison.OrdinalIgnoreCase)))
            {
                Error("duplicate-asset-code", file: row.FileName, row: row.Row, target: code, message: $"设备编码重复：{code}");
                return;
            }
            var added = new GenAsset { TempId = NextTemp(), Code = code, Spec = desired, Action = "add", Touched = true, SourceFile = row.FileName, SourceRow = row.Row };
            _plan.Assets.Add(added);
            _assetByCode[code] = added;
            UpsertPlan(row, device, added);
            return;
        }
        existingAsset.Touched = true;
        var changes = DiffAsset(existingAsset.Spec, desired);
        GenAsset effectiveAsset;
        if (changes.Count == 0) effectiveAsset = existingAsset;
        else if (_strategy == "overwrite")
        {
            existingAsset.Action = "update";
            existingAsset.Spec = desired;
            existingAsset.Changes = changes;
            existingAsset.Note = "覆盖现有资产信息";
            Warn("existing-conflict", file: row.FileName, row: row.Row, target: code, message: $"资产“{code}”已存在且不同，将按覆盖策略更新");
            effectiveAsset = existingAsset;
        }
        else if (_strategy == "rename")
        {
            var newCode = UniqueName(code, 64, _assetByCode.Keys);
            desired.Code = newCode;
            var added = new GenAsset
            {
                TempId = NextTemp(), Code = newCode, Spec = desired, Action = "rename", Touched = true,
                Changes = changes, Note = $"资产编码冲突，改为“{newCode}”", SourceFile = row.FileName, SourceRow = row.Row
            };
            _plan.Assets.Add(added);
            _assetByCode[newCode] = added;
            Warn("existing-conflict", file: row.FileName, row: row.Row, target: code, message: $"资产“{code}”已存在且不同，将改为“{newCode}”");
            effectiveAsset = added;
        }
        else
        {
            existingAsset.Action = "skip";
            existingAsset.Changes = changes;
            existingAsset.Note = "同编码资产已存在，按跳过策略保留现有信息";
            Warn("existing-conflict", file: row.FileName, row: row.Row, target: code, message: $"资产“{code}”已存在且不同，按跳过策略保留现有信息");
            effectiveAsset = existingAsset;
        }
        UpsertPlan(row, device, effectiveAsset);
    }

    private void UpsertPlan(RawRow row, GenDevice device, GenAsset asset)
    {
        var interval = TryInt(row.Get("intervalDays"), out var parsed) && parsed is > 0 and <= 3650 ? parsed.Value : 90;
        var owner = Truncate(row.Get("owner"), 100);
        var title = Truncate($"{device.Name} 定期保养", 200);
        var key = asset.Code + "|" + title;
        var existing = _planByKey.GetValueOrDefault(key);
        var desired = existing?.Original is not null ? Clone(existing.Original) : new MaintenancePlan
        {
            AssetId = asset.RefId, Title = title, IntervalDays = interval, Owner = owner, Enabled = true,
            NextDueTs = 0, CreatedTs = 0, UpdatedTs = 0, UpdatedBy = ""
        };
        desired.AssetId = asset.RefId;
        desired.Title = title;
        desired.IntervalDays = interval;
        desired.Owner = owner;
        desired.Enabled = true;
        if (existing is null)
        {
            var added = new GenPlanEntry
            {
                TempId = NextTemp(), Key = key, Title = title, AssetRefId = asset.RefId, Spec = desired,
                Action = "add", Touched = true, SourceFile = row.FileName, SourceRow = row.Row
            };
            _plan.Plans.Add(added);
            _planByKey[key] = added;
            return;
        }
        existing.Touched = true;
        var changes = DiffPlan(existing.Spec, desired);
        if (changes.Count == 0) return;
        switch (_strategy)
        {
            case "overwrite":
                existing.Action = "update";
                existing.Spec = desired;
                existing.Changes = changes;
                existing.Note = "覆盖现有维护计划";
                Warn("existing-conflict", file: row.FileName, row: row.Row, target: title, message: $"维护计划“{title}”已存在且不同，将按覆盖策略更新");
                break;
            case "rename":
                var newTitle = UniqueName(title, 200, _planByKey.Values.Where(x => string.Equals(x.Key.Split('|')[0], asset.Code, StringComparison.OrdinalIgnoreCase)).Select(x => x.Title));
                desired.Title = newTitle;
                var newKey = asset.Code + "|" + newTitle;
                var added = new GenPlanEntry
                {
                    TempId = NextTemp(), Key = newKey, Title = newTitle, AssetRefId = asset.RefId, Spec = desired,
                    Action = "rename", Touched = true, Changes = changes, Note = $"维护计划同名冲突，改名为“{newTitle}”",
                    SourceFile = row.FileName, SourceRow = row.Row
                };
                _plan.Plans.Add(added);
                _planByKey[newKey] = added;
                Warn("existing-conflict", file: row.FileName, row: row.Row, target: title, message: $"维护计划“{title}”已存在且不同，将改名为“{newTitle}”");
                break;
            default:
                existing.Action = "skip";
                existing.Changes = changes;
                existing.Note = "同名维护计划已存在，按跳过策略保留现有计划";
                Warn("existing-conflict", file: row.FileName, row: row.Row, target: title, message: $"维护计划“{title}”已存在且不同，按跳过策略保留现有计划");
                break;
        }
    }

    private void BuildScenarios()
    {
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var generatedNames = 0;
        foreach (var result in _alarmResults.Where(x => !x.ExpressionSkipped).DistinctBy(x => x.Rule.RefId))
        {
            var tag = result.Tag;
            var rule = result.Rule.Spec;
            var value = TriggerValue(rule, tag.Spec);
            if (value is null)
            {
                _plan.Warnings.Add($"{result.Row.FileName} 第 {result.Row.Row} 行：报警类型 {rule.Type} 暂不自动生成回归用例");
                continue;
            }
            var steps = new List<BusinessScenarioStep>
            {
                new("set", TagId: tag.RefId, Value: value.Value, Quality: "Good", WaitMs: 0),
                new("wait", WaitMs: Math.Max(500, rule.DelaySec * 1000 + 500))
            };
            var assertions = new List<BusinessScenarioAssertion> { new("alarm-raised", RuleId: result.Rule.RefId) };
            var baseName = $"生成用例 · 报警 · {tag.DeviceKey} · {tag.Name} · {rule.Type}";
            generatedNames++;
            RegisterScenario(baseName, $"工程配置批量生成：{rule.Message}", steps, assertions, result.Row, generatedNames, usedNames);
        }
        var deviceCounter = 0;
        foreach (var device in _touchedDevices.DistinctBy(x => x.RefId))
        {
            var tags = EffectiveTagsForDevice(device.Name);
            if (tags.Count == 0) continue;
            var first = tags[0];
            var steps = new List<BusinessScenarioStep>
            {
                new("device-offline", DeviceId: device.RefId, WaitMs: 100),
                new("wait", WaitMs: 100)
            };
            var assertions = new List<BusinessScenarioAssertion> { new("tag-quality", TagId: first.RefId, Quality: "Bad") };
            deviceCounter++;
            RegisterScenario($"生成用例 · 通信中断 · {device.Name}", $"工程配置批量生成：设备 {device.Name} 通信中断后测点质量为 Bad",
                steps, assertions, null, deviceCounter, usedNames);
        }
    }

    private static double? TriggerValue(AlarmRule rule, Tag tag)
    {
        var delta = Math.Max(0.5, Math.Abs(rule.Threshold) * 0.05);
        return rule.Type switch
        {
            AlarmRuleType.High or AlarmRuleType.HighHigh => rule.Threshold + delta,
            AlarmRuleType.Low or AlarmRuleType.LowLow => rule.Threshold - delta,
            AlarmRuleType.Discrete => tag.DataType == TagDataType.Bool ? 1 : rule.BitIndex is int bit and >= 0 and < 63 ? (double)(1L << bit) : null,
            AlarmRuleType.BadQuality => 0,
            _ => null
        };
    }

    private void RegisterScenario(string baseName, string description, List<BusinessScenarioStep> steps,
        List<BusinessScenarioAssertion> assertions, RawRow? row, int index, HashSet<string> usedNames)
    {
        var unique = baseName;
        var attempt = 1;
        while (usedNames.Contains(unique)) unique = Truncate(baseName + "-" + (++attempt), 100);
        usedNames.Add(unique);
        var name = unique;
        var stepsJson = JsonSerializer.Serialize(steps, BusinessScenarioJson.Options);
        var assertionsJson = JsonSerializer.Serialize(assertions, BusinessScenarioJson.Options);
        var existing = _scenarioByName.GetValueOrDefault(name);
        if (existing is null)
        {
            var added = new GenScenario
            {
                TempId = NextTemp(), Name = name, Description = description, Enabled = true, BlockPublish = false,
                Steps = steps, Assertions = assertions, StepsJson = stepsJson, AssertionsJson = assertionsJson,
                Action = "add", Touched = true, SourceFile = row?.FileName, SourceRow = row?.Row
            };
            _plan.Scenarios.Add(added);
            _scenarioByName[name] = added;
            return;
        }
        existing.Touched = true;
        var same = JsonEqual(existing.StepsJson, stepsJson) && JsonEqual(existing.AssertionsJson, assertionsJson);
        if (same) return;
        var changes = new List<GenerationFieldChange>
        {
            new("步骤", existing.StepsJson, stepsJson), new("预期结果", existing.AssertionsJson, assertionsJson)
        };
        switch (_strategy)
        {
            case "overwrite":
                existing.Action = "update";
                existing.Description = description;
                existing.Enabled = true;
                existing.BlockPublish = false;
                existing.Steps = steps;
                existing.Assertions = assertions;
                existing.StepsJson = stepsJson;
                existing.AssertionsJson = assertionsJson;
                existing.Changes = changes;
                existing.Note = "覆盖现有回归用例";
                Warn("existing-conflict", file: row?.FileName, row: row?.Row, target: name, message: $"回归用例“{name}”已存在且不同，将按覆盖策略更新");
                break;
            case "rename":
                var newName = UniqueName(name, 100, _scenarioByName.Keys);
                var renamed = new GenScenario
                {
                    TempId = NextTemp(), Name = newName, Description = description, Enabled = true, BlockPublish = false,
                    Steps = steps, Assertions = assertions, StepsJson = stepsJson, AssertionsJson = assertionsJson,
                    Action = "rename", Touched = true, Changes = changes, Note = $"回归用例同名冲突，改名为“{newName}”",
                    SourceFile = row?.FileName, SourceRow = row?.Row
                };
                _plan.Scenarios.Add(renamed);
                _scenarioByName[newName] = renamed;
                Warn("existing-conflict", file: row?.FileName, row: row?.Row, target: name, message: $"回归用例“{name}”已存在且不同，将改名为“{newName}”");
                break;
            default:
                existing.Action = "skip";
                existing.Changes = changes;
                existing.Note = "同名回归用例已存在，按跳过策略保留现有用例";
                Warn("existing-conflict", file: row?.FileName, row: row?.Row, target: name, message: $"回归用例“{name}”已存在且不同，按跳过策略保留现有用例");
                break;
        }
    }

    private void BuildSummary()
    {
        var deviceEntries = _plan.Devices.Where(x => x.Action != "unchanged" || x.Touched).ToList();
        var assetEntries = _plan.Assets.Where(x => x.Action != "unchanged" || x.Touched).ToList();
        var tagEntries = _plan.Tags.Where(x => x.Action != "unchanged" || x.Touched).ToList();
        var ruleEntries = _plan.Rules.Where(x => x.Action != "unchanged" || x.Touched).ToList();
        var screenEntries = _plan.Screens.Where(x => x.Action != "unchanged" || x.Touched).ToList();
        var planEntries = _plan.Plans.Where(x => x.Action != "unchanged" || x.Touched).ToList();
        var scenarioEntries = _plan.Scenarios.Where(x => x.Action != "unchanged" || x.Touched).ToList();

        _plan.Planned = new GenerationCounts(
            deviceEntries.Count(x => x.Action is "add" or "update" or "rename"),
            assetEntries.Count(x => x.Action is "add" or "update" or "rename"),
            tagEntries.Count(x => x.Action is "add" or "update" or "rename"),
            ruleEntries.Count(x => x.Action is "add" or "update" or "rename"),
            screenEntries.Count(x => x.Action is "add" or "update" or "rename"),
            planEntries.Count(x => x.Action is "add" or "update" or "rename"),
            scenarioEntries.Count(x => x.Action is "add" or "update" or "rename"));

        var all = deviceEntries.Concat<GenBase>(assetEntries).Concat(tagEntries).Concat(ruleEntries).Concat(screenEntries).Concat(planEntries).Concat(scenarioEntries).ToList();
        _plan.Actions = new GenerationActionCounts(
            all.Count(x => x.Action == "add"), all.Count(x => x.Action == "update"),
            all.Count(x => x.Action == "rename"), all.Count(x => x.Action == "skip"),
            all.Count(x => x.Action == "unchanged"));

        _plan.Sections =
        [
            BuildSection("devices", "设备配置", deviceEntries.Select(e => ((GenBase)e, e.Name, e.Action,
                e.Changes.Count > 0 ? e.Changes : e.Action == "add" ? DescribeDeviceAdd((GenDevice)e) : [], e.Note)).ToList()),
            BuildSection("assets", "设备资产", assetEntries.Select(e => ((GenBase)e, ((GenAsset)e).Code, e.Action,
                e.Changes.Count > 0 ? e.Changes : e.Action == "add" ? DescribeAssetAdd((GenAsset)e) : [], e.Note)).ToList()),
            BuildSection("tags", "测点配置", tagEntries.Select(e => ((GenBase)e, ((GenTag)e).Key, e.Action,
                e.Changes.Count > 0 ? e.Changes : e.Action == "add" ? DescribeTagAdd((GenTag)e) : [], e.Note)).ToList()),
            BuildSection("alarmRules", "报警规则", ruleEntries.Select(e => ((GenBase)e, ((GenRule)e).TagKey + "|" + ((GenRule)e).Spec.Type, e.Action,
                e.Changes.Count > 0 ? e.Changes : e.Action == "add" ? DescribeRuleAdd((GenRule)e) : [], e.Note)).ToList()),
            BuildSection("screens", "诊断画面与基础 HMI", screenEntries.Select(e => ((GenBase)e, ((GenScreen)e).Name, e.Action,
                e.Changes.Count > 0 ? e.Changes : e.Action == "add" ? DescribeScreenAdd((GenScreen)e) : [], e.Note)).ToList()),
            BuildSection("maintenancePlans", "维护计划", planEntries.Select(e => ((GenBase)e, ((GenPlanEntry)e).Key, e.Action,
                e.Changes.Count > 0 ? e.Changes : e.Action == "add" ? DescribePlanAdd((GenPlanEntry)e) : [], e.Note)).ToList()),
            BuildSection("testCases", "工程测试用例", scenarioEntries.Select(e => ((GenBase)e, ((GenScenario)e).Name, e.Action,
                e.Changes.Count > 0 ? e.Changes : e.Action == "add" ? DescribeScenarioAdd((GenScenario)e) : [], e.Note)).ToList())
        ];
    }

    private GenerationSectionDiff BuildSection(string section, string label,
        List<(GenBase Entry, string Key, string Action, List<GenerationFieldChange> Changes, string? Note)> items)
    {
        var total = items.Count;
        var shown = items.Where(x => x.Action != "unchanged").ToList();
        var truncated = shown.Count > SectionEntryLimit;
        var entries = shown.Take(SectionEntryLimit).Select(x => new GenerationDiffEntry(section, x.Key, x.Action, x.Changes, x.Note)).ToList();
        return new GenerationSectionDiff(section, label,
            items.Count(x => x.Action == "add"), items.Count(x => x.Action == "update"),
            items.Count(x => x.Action == "rename"), items.Count(x => x.Action == "skip"),
            items.Count(x => x.Action == "unchanged"), total, entries, truncated);
    }

    private static List<GenerationFieldChange> DescribeDeviceAdd(GenDevice entry)
    {
        var spec = entry.Spec;
        return [new("设备名称", null, spec.Name), new("协议", null, spec.Protocol.ToString()),
            new("地址", null, spec.Protocol == ProtocolType.OpcUa ? spec.OpcEndpointUrl : $"{spec.Host}:{spec.Port}")];
    }

    private static List<GenerationFieldChange> DescribeAssetAdd(GenAsset entry) =>
        [new("设备编码", null, entry.Spec.Code), new("设备名称", null, entry.Spec.Name),
            entry.Spec.Model is { Length: > 0 } model ? new("型号", null, model) : new("类别", null, entry.Spec.Category)];

    private static List<GenerationFieldChange> DescribeTagAdd(GenTag entry)
    {
        var spec = entry.Spec;
        return [new("测点名称", null, spec.Name), new("地址", null, FormatTagAddress(spec)),
            new("数据类型", null, spec.DataType.ToString()), new("单位", null, spec.Unit ?? "")];
    }

    private static List<GenerationFieldChange> DescribeRuleAdd(GenRule entry)
    {
        var spec = entry.Spec;
        return [new("报警类型", null, spec.Type.ToString()), new("阈值", null, Fmt(spec.Threshold)),
            new("等级", null, spec.Level.ToString()), new("报警信息", null, spec.Message ?? "")];
    }

    private static List<GenerationFieldChange> DescribeScreenAdd(GenScreen entry) =>
        [new("画面名称", null, entry.Name), new("图元数", null, (entry.Document?.Nodes.Count ?? 0).ToString(CultureInfo.InvariantCulture))];

    private static List<GenerationFieldChange> DescribePlanAdd(GenPlanEntry entry) =>
        [new("计划名称", null, entry.Spec.Title), new("周期(天)", null, entry.Spec.IntervalDays.ToString(CultureInfo.InvariantCulture)),
            new("责任人", null, entry.Spec.Owner)];

    private static List<GenerationFieldChange> DescribeScenarioAdd(GenScenario entry) =>
        [new("用例名称", null, entry.Name), new("步骤数", null, entry.StepsJson.Count(x => x == '{').ToString(CultureInfo.InvariantCulture)),
            new("预期数", null, entry.AssertionsJson.Count(x => x == '{').ToString(CultureInfo.InvariantCulture))];

    private static string FormatTagAddress(Tag tag) => tag.Area is TagArea.OpcNode or TagArea.Address ? tag.NodeId : $"{tag.Area}:{tag.Address}";

    private static List<GenerationFieldChange> DiffDevice(Device before, Device after)
    {
        var list = new List<GenerationFieldChange>();
        AddDiff(list, "协议", before.Protocol.ToString(), after.Protocol.ToString());
        AddDiff(list, "IP/端点", before.Protocol == ProtocolType.OpcUa ? before.OpcEndpointUrl : before.Host,
            after.Protocol == ProtocolType.OpcUa ? after.OpcEndpointUrl : after.Host);
        AddDiff(list, "端口", before.Port.ToString(CultureInfo.InvariantCulture), after.Port.ToString(CultureInfo.InvariantCulture));
        AddDiff(list, "站号", before.StationNumber.ToString(CultureInfo.InvariantCulture), after.StationNumber.ToString(CultureInfo.InvariantCulture));
        AddDiff(list, "区域", before.AreaId.ToString(CultureInfo.InvariantCulture), after.AreaId.ToString(CultureInfo.InvariantCulture));
        AddDiff(list, "启用", before.Enabled ? "是" : "否", after.Enabled ? "是" : "否");
        return list;
    }

    private static List<GenerationFieldChange> DiffTag(Tag before, Tag after, bool ignoreName)
    {
        var list = new List<GenerationFieldChange>();
        if (!ignoreName) AddDiff(list, "测点名称", before.Name, after.Name);
        AddDiff(list, "区域", before.Area.ToString(), after.Area.ToString());
        AddDiff(list, "地址", before.Address.ToString(CultureInfo.InvariantCulture), after.Address.ToString(CultureInfo.InvariantCulture));
        AddDiff(list, "DB编号", before.DbNumber.ToString(CultureInfo.InvariantCulture), after.DbNumber.ToString(CultureInfo.InvariantCulture));
        AddDiff(list, "位偏移", before.BitOffset.ToString(CultureInfo.InvariantCulture), after.BitOffset.ToString(CultureInfo.InvariantCulture));
        AddDiff(list, "NodeId/地址", before.NodeId, after.NodeId);
        AddDiff(list, "数据类型", before.DataType.ToString(), after.DataType.ToString());
        AddDiff(list, "文本长度", before.TextLength.ToString(CultureInfo.InvariantCulture), after.TextLength.ToString(CultureInfo.InvariantCulture));
        AddDiff(list, "系数", Fmt(before.Scale), Fmt(after.Scale));
        AddDiff(list, "偏移", Fmt(before.Offset), Fmt(after.Offset));
        AddDiff(list, "单位", before.Unit ?? "", after.Unit ?? "");
        AddDiff(list, "可写", before.Writable ? "是" : "否", after.Writable ? "是" : "否");
        AddDiff(list, "存储方式", before.ArchiveMode.ToString(), after.ArchiveMode.ToString());
        AddDiff(list, "死区", Fmt(before.Deadband), Fmt(after.Deadband));
        AddDiff(list, "存储周期(秒)", before.ArchivePeriodSec.ToString(CultureInfo.InvariantCulture), after.ArchivePeriodSec.ToString(CultureInfo.InvariantCulture));
        AddDiff(list, "最小值", before.MinValue is double bmn ? Fmt(bmn) : "", after.MinValue is double amn ? Fmt(amn) : "");
        AddDiff(list, "最大值", before.MaxValue is double bmx ? Fmt(bmx) : "", after.MaxValue is double amx ? Fmt(amx) : "");
        AddDiff(list, "采集周期(ms)", before.ScanRateMs?.ToString(CultureInfo.InvariantCulture) ?? "", after.ScanRateMs?.ToString(CultureInfo.InvariantCulture) ?? "");
        AddDiff(list, "描述", before.Description ?? "", after.Description ?? "");
        return list;
    }

    private static List<GenerationFieldChange> DiffRule(AlarmRule before, AlarmRule after)
    {
        var list = new List<GenerationFieldChange>();
        AddDiff(list, "报警类型", before.Type.ToString(), after.Type.ToString());
        AddDiff(list, "触发条件", before.ActiveWhen.ToString(), after.ActiveWhen.ToString());
        AddDiff(list, "阈值", Fmt(before.Threshold), Fmt(after.Threshold));
        AddDiff(list, "等级", before.Level.ToString(), after.Level.ToString());
        AddDiff(list, "类别", before.Category.ToString(), after.Category.ToString());
        AddDiff(list, "后果", before.Consequence.ToString(), after.Consequence.ToString());
        AddDiff(list, "触发延时(秒)", before.DelaySec.ToString(CultureInfo.InvariantCulture), after.DelaySec.ToString(CultureInfo.InvariantCulture));
        AddDiff(list, "恢复延时(秒)", before.OffDelaySec.ToString(CultureInfo.InvariantCulture), after.OffDelaySec.ToString(CultureInfo.InvariantCulture));
        AddDiff(list, "恢复死区", Fmt(before.RecoverDeadband), Fmt(after.RecoverDeadband));
        AddDiff(list, "位号", before.BitIndex?.ToString(CultureInfo.InvariantCulture) ?? "", after.BitIndex?.ToString(CultureInfo.InvariantCulture) ?? "");
        AddDiff(list, "报警信息", before.Message ?? "", after.Message ?? "");
        AddDiff(list, "原因", before.Cause ?? "", after.Cause ?? "");
        AddDiff(list, "处置", before.Action ?? "", after.Action ?? "");
        AddDiff(list, "启用", before.Enabled ? "是" : "否", after.Enabled ? "是" : "否");
        return list;
    }

    private static List<GenerationFieldChange> DiffAsset(Asset before, Asset after)
    {
        var list = new List<GenerationFieldChange>();
        AddDiff(list, "设备名称", before.Name, after.Name);
        AddDiff(list, "类别", before.Category, after.Category);
        AddDiff(list, "型号", before.Model, after.Model);
        AddDiff(list, "制造商", before.Manufacturer, after.Manufacturer);
        AddDiff(list, "序列号", before.SerialNumber, after.SerialNumber);
        AddDiff(list, "位置", before.Location, after.Location);
        AddDiff(list, "区域", before.AreaId.ToString(CultureInfo.InvariantCulture), after.AreaId.ToString(CultureInfo.InvariantCulture));
        AddDiff(list, "描述", before.Description, after.Description);
        return list;
    }

    private static List<GenerationFieldChange> DiffPlan(MaintenancePlan before, MaintenancePlan after)
    {
        var list = new List<GenerationFieldChange>();
        AddDiff(list, "维护周期(天)", before.IntervalDays.ToString(CultureInfo.InvariantCulture), after.IntervalDays.ToString(CultureInfo.InvariantCulture));
        AddDiff(list, "责任人", before.Owner ?? "", after.Owner ?? "");
        AddDiff(list, "启用", before.Enabled ? "是" : "否", after.Enabled ? "是" : "否");
        return list;
    }

    private static void AddDiff(List<GenerationFieldChange> list, string field, string? before, string? after)
    {
        if (string.Equals(before ?? "", after ?? "", StringComparison.Ordinal)) return;
        list.Add(new GenerationFieldChange(field, before ?? "", after ?? ""));
    }

    private static bool JsonEqual(string left, string right)
    {
        try
        {
            var a = JsonNode.Parse(left);
            var b = JsonNode.Parse(right);
            return JsonNode.DeepEquals(a, b);
        }
        catch (JsonException)
        {
            return string.Equals(left, right, StringComparison.Ordinal);
        }
    }

    private static string ScreenSummary(string json)
    {
        try
        {
            var document = JsonSerializer.Deserialize<ScreenDocument>(json, ProjectFormat.Json);
            if (document is null) return "无法解析";
            var types = document.Nodes.GroupBy(x => x.Type).OrderByDescending(x => x.Count()).Take(4).Select(x => $"{x.Key}×{x.Count()}");
            return $"{document.Nodes.Count} 个图元（{string.Join("、", types)}）";
        }
        catch (JsonException)
        {
            return "无法解析";
        }
    }

    private Device NewDefaultDevice(string name)
    {
        var area = _areaById.Values.FirstOrDefault(x => x.Id == Area.DefaultId);
        return new Device
        {
            Name = name, Protocol = ProtocolType.ModbusTcp, Host = "127.0.0.1", Port = 502, StationNumber = 1,
            PollIntervalMs = 1000, TimeoutMs = 3000, Enabled = true, ByteOrder = ByteOrder.ABCD,
            AreaId = area?.Id ?? Area.DefaultId, Cpu = S7Cpu.S71200, Slot = 1,
            OpcEndpointUrl = "opc.tcp://localhost:4840", OpcSecurityMode = OpcSecurityMode.SignAndEncrypt,
            OpcSecurityPolicy = OpcSecurityPolicy.Basic256Sha256, OpcUserName = "", ProtocolOptions = "",
            SimulationOptions = "", FailoverHoldMs = 10000, SwitchbackHoldMs = 30000
        };
    }

    private static void ApplyProtocolDefaults(Device device)
    {
        switch (device.Protocol)
        {
            case ProtocolType.SiemensS7:
                if (device.Port is 502 or 0) device.Port = 102;
                break;
            case ProtocolType.ModbusTcp:
            case ProtocolType.ModbusRtuOverTcp:
                if (device.Port is 102 or 0) device.Port = 502;
                break;
            case ProtocolType.OpcUa:
                if (string.IsNullOrWhiteSpace(device.OpcEndpointUrl)) device.OpcEndpointUrl = "opc.tcp://localhost:4840";
                break;
        }
    }

    private string BuildOpcEndpoint(string host, string portText, string current)
    {
        var port = TryInt(portText, out var p) && p is > 0 and <= 65535
            ? p!.Value
            : TryOpcPort(current) ?? 4840;
        return $"opc.tcp://{host}:{port}";
    }

    private static int? TryOpcPort(string endpoint)
    {
        try { var uri = new Uri(endpoint); return uri.Port > 0 ? uri.Port : 4840; }
        catch (UriFormatException) { return null; }
    }

    private static string ExtractOpcHost(string endpoint)
    {
        try { var uri = new Uri(endpoint); return string.IsNullOrEmpty(uri.Host) ? "localhost" : uri.Host; }
        catch (UriFormatException) { return "localhost"; }
    }

    private static bool LooksLikeOpcNodeId(string value) =>
        value.StartsWith("ns=", StringComparison.OrdinalIgnoreCase) || value.StartsWith("nsu=", StringComparison.OrdinalIgnoreCase)
        || Regex.IsMatch(value, @"^[isgb]=", RegexOptions.IgnoreCase);

    private static bool LooksLikeS7Address(string value) =>
        Regex.IsMatch(value.Trim(), @"^(DB\d+\.(DBX|DBB|DBW|DBD)\d+(\.\d+)?|[MIQ]([BWD])?\d+(\.\d+)?|[EA]([BWD])?\d+(\.\d+)?)$", RegexOptions.IgnoreCase);

    private static bool LooksLikeNumeric(string value) => TryInt(value, out _);

    private static bool TryParseS7Address(string raw, Tag spec, out string? error)
    {
        error = null;
        var text = raw.Trim();
        var db = Regex.Match(text, @"^DB(\d+)\.(DBX|DBB|DBW|DBD)(\d+)(?:\.(\d+))?$", RegexOptions.IgnoreCase);
        if (db.Success)
        {
            var dbNumber = int.Parse(db.Groups[1].Value, CultureInfo.InvariantCulture);
            var width = db.Groups[2].Value.ToUpperInvariant();
            var byteAddress = int.Parse(db.Groups[3].Value, CultureInfo.InvariantCulture);
            spec.Area = TagArea.DataBlock;
            spec.DbNumber = dbNumber;
            spec.Address = byteAddress;
            spec.NodeId = "";
            if (width == "DBX")
            {
                spec.DataType = TagDataType.Bool;
                if (db.Groups[4].Success) spec.BitOffset = int.Parse(db.Groups[4].Value, CultureInfo.InvariantCulture);
                else spec.BitOffset = 0;
            }
            else if (width == "DBW") spec.DataType = TagDataType.Int16;
            else if (width == "DBD") spec.DataType = TagDataType.Float;
            else if (width == "DBB") spec.DataType = TagDataType.UInt16;
            return true;
        }
        var bit = Regex.Match(text, @"^([MIQEA])([BWD])?(\d+)\.(\d+)$", RegexOptions.IgnoreCase);
        if (bit.Success)
        {
            var area = ParseS7Area(bit.Groups[1].Value);
            if (area is null) { error = $"无法识别 S7 地址“{raw}”"; return false; }
            spec.Area = area.Value;
            spec.Address = int.Parse(bit.Groups[3].Value, CultureInfo.InvariantCulture);
            var width = bit.Groups[2].Value.ToUpperInvariant();
            if (width == "") { spec.DataType = TagDataType.Bool; spec.BitOffset = int.Parse(bit.Groups[4].Value, CultureInfo.InvariantCulture); }
            else
            {
                spec.DataType = width switch { "B" => TagDataType.UInt16, "W" => TagDataType.Int16, "D" => TagDataType.Float, _ => TagDataType.Float };
                spec.BitOffset = 0;
            }
            spec.NodeId = "";
            return true;
        }
        var word = Regex.Match(text, @"^([MIQEA])([BWD])(\d+)$", RegexOptions.IgnoreCase);
        if (word.Success)
        {
            var area = ParseS7Area(word.Groups[1].Value);
            if (area is null) { error = $"无法识别 S7 地址“{raw}”"; return false; }
            spec.Area = area.Value;
            spec.Address = int.Parse(word.Groups[3].Value, CultureInfo.InvariantCulture);
            spec.DataType = word.Groups[2].Value.ToUpperInvariant() switch
            {
                "B" => TagDataType.UInt16, "W" => TagDataType.Int16, _ => TagDataType.Float
            };
            spec.NodeId = "";
            return true;
        }
        return false;
    }

    private static TagArea? ParseS7Area(string letter) => letter.ToUpperInvariant() switch
    {
        "M" => TagArea.Memory, "I" or "E" => TagArea.Input, "Q" or "A" => TagArea.Output, _ => null
    };

    private bool TryParseArea(string raw, out TagArea area)
    {
        var text = raw.Trim();
        if (Enum.TryParse<TagArea>(text, true, out area) && Enum.IsDefined(area)) return true;
        var map = new Dictionary<string, TagArea>(StringComparer.OrdinalIgnoreCase)
        {
            ["线圈"] = TagArea.Coil, ["coil"] = TagArea.Coil, ["0x"] = TagArea.Coil,
            ["离散输入"] = TagArea.DiscreteInput, ["di"] = TagArea.DiscreteInput,
            ["保持寄存器"] = TagArea.HoldingRegister, ["holding"] = TagArea.HoldingRegister, ["hr"] = TagArea.HoldingRegister, ["4x"] = TagArea.HoldingRegister,
            ["输入寄存器"] = TagArea.InputRegister, ["ir"] = TagArea.InputRegister, ["3x"] = TagArea.InputRegister,
            ["数据块"] = TagArea.DataBlock, ["db"] = TagArea.DataBlock,
            ["m区"] = TagArea.Memory, ["memory"] = TagArea.Memory, ["标志位"] = TagArea.Memory,
            ["输入"] = TagArea.Input, ["output"] = TagArea.Output, ["输出"] = TagArea.Output, ["q区"] = TagArea.Output,
            ["opc"] = TagArea.OpcNode, ["opcua"] = TagArea.OpcNode, ["opcnode"] = TagArea.OpcNode,
            ["文本地址"] = TagArea.Address, ["text"] = TagArea.Address
        };
        return map.TryGetValue(text, out area);
    }

    private static bool TryParseDataType(string raw, out TagDataType dataType)
    {
        var text = raw.Trim().ToLowerInvariant();
        var map = new Dictionary<string, TagDataType>(StringComparer.OrdinalIgnoreCase)
        {
            ["bool"] = TagDataType.Bool, ["boolean"] = TagDataType.Bool, ["bit"] = TagDataType.Bool, ["开关量"] = TagDataType.Bool, ["布尔"] = TagDataType.Bool,
            ["int16"] = TagDataType.Int16, ["int"] = TagDataType.Int16, ["short"] = TagDataType.Int16, ["int16_t"] = TagDataType.Int16, ["有符号16位"] = TagDataType.Int16,
            ["uint16"] = TagDataType.UInt16, ["ushort"] = TagDataType.UInt16, ["word"] = TagDataType.UInt16, ["u16"] = TagDataType.UInt16, ["无符号16位"] = TagDataType.UInt16,
            ["int32"] = TagDataType.Int32, ["dint"] = TagDataType.Int32, ["long"] = TagDataType.Int32, ["有符号32位"] = TagDataType.Int32,
            ["uint32"] = TagDataType.UInt32, ["udint"] = TagDataType.UInt32, ["dword"] = TagDataType.UInt32, ["uint"] = TagDataType.UInt32, ["u32"] = TagDataType.UInt32, ["无符号32位"] = TagDataType.UInt32,
            ["float"] = TagDataType.Float, ["real"] = TagDataType.Float, ["single"] = TagDataType.Float, ["浮点"] = TagDataType.Float,
            ["double"] = TagDataType.Double, ["lreal"] = TagDataType.Double, ["real64"] = TagDataType.Double, ["双精度"] = TagDataType.Double,
            ["string"] = TagDataType.String, ["wstring"] = TagDataType.String, ["str"] = TagDataType.String, ["字符串"] = TagDataType.String
        };
        return map.TryGetValue(text, out dataType);
    }

    private static bool TryParseArchiveMode(string raw, out ArchiveMode archiveMode)
    {
        var text = raw.Trim().ToLowerInvariant();
        var map = new Dictionary<string, ArchiveMode>(StringComparer.OrdinalIgnoreCase)
        {
            ["none"] = ArchiveMode.None, ["不存储"] = ArchiveMode.None, ["关闭"] = ArchiveMode.None, ["否"] = ArchiveMode.None,
            ["onchange"] = ArchiveMode.OnChange, ["变化存储"] = ArchiveMode.OnChange, ["变化"] = ArchiveMode.OnChange, ["是"] = ArchiveMode.OnChange,
            ["periodic"] = ArchiveMode.Periodic, ["周期存储"] = ArchiveMode.Periodic, ["周期"] = ArchiveMode.Periodic
        };
        return map.TryGetValue(text, out archiveMode);
    }

    private static bool TryParseAlarmType(string raw, out AlarmRuleType type)
    {
        var text = raw.Trim().ToLowerInvariant();
        if (Enum.TryParse<AlarmRuleType>(text, true, out type) && Enum.IsDefined(type)) return true;
        var map = new Dictionary<string, AlarmRuleType>(StringComparer.OrdinalIgnoreCase)
        {
            ["高"] = AlarmRuleType.High, ["高报"] = AlarmRuleType.High, ["上限"] = AlarmRuleType.High, ["high"] = AlarmRuleType.High,
            ["高高"] = AlarmRuleType.HighHigh, ["高高报"] = AlarmRuleType.HighHigh, ["highhigh"] = AlarmRuleType.HighHigh, ["hh"] = AlarmRuleType.HighHigh,
            ["低"] = AlarmRuleType.Low, ["低报"] = AlarmRuleType.Low, ["下限"] = AlarmRuleType.Low, ["low"] = AlarmRuleType.Low,
            ["低低"] = AlarmRuleType.LowLow, ["低低报"] = AlarmRuleType.LowLow, ["lowlow"] = AlarmRuleType.LowLow, ["ll"] = AlarmRuleType.LowLow,
            ["位报警"] = AlarmRuleType.Discrete, ["开关量"] = AlarmRuleType.Discrete, ["discrete"] = AlarmRuleType.Discrete,
            ["质量坏"] = AlarmRuleType.BadQuality, ["通信中断"] = AlarmRuleType.BadQuality, ["badquality"] = AlarmRuleType.BadQuality, ["bad"] = AlarmRuleType.BadQuality,
            ["复合条件"] = AlarmRuleType.Expression, ["expression"] = AlarmRuleType.Expression, ["statechange"] = AlarmRuleType.StateChange
        };
        return map.TryGetValue(text, out type);
    }

    private static readonly Dictionary<string, string> ChineseCategoryMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["过程"] = "Process", ["设备"] = "Equipment", ["安全"] = "Safety", ["诊断"] = "Diagnostic"
    };

    private static readonly Dictionary<string, string> ChineseConsequenceMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["轻微"] = "Minor", ["次要"] = "Minor", ["重要"] = "Major", ["严重"] = "Severe", ["安全"] = "Safety"
    };

    private static bool TryParseAlarmLevel(string raw, out AlarmLevel level)
    {
        if (Enum.TryParse<AlarmLevel>(raw.Trim(), true, out level) && Enum.IsDefined(level)) return true;
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["信息"] = "Info", ["提示"] = "Info", ["info"] = "Info",
            ["警告"] = "Warning", ["一般"] = "Warning", ["warning"] = "Warning", ["warn"] = "Warning",
            ["严重"] = "Critical", ["紧急"] = "Critical", ["critical"] = "Critical", ["crit"] = "Critical"
        };
        if (map.TryGetValue(raw.Trim(), out var name)) return Enum.TryParse<AlarmLevel>(name, true, out level);
        level = AlarmLevel.Warning;
        return false;
    }

    private static bool TryParseEnum<T>(string raw, out T value, Dictionary<string, string>? chinese = null) where T : struct, Enum
    {
        if (Enum.TryParse<T>(raw.Trim(), true, out value) && Enum.IsDefined(value)) return true;
        if (chinese is not null && chinese.TryGetValue(raw.Trim(), out var english) && Enum.TryParse<T>(english, true, out value)) return true;
        value = default;
        return false;
    }

    private static ProtocolType? ParseProtocol(string raw)
    {
        var text = raw.Trim();
        if (Enum.TryParse<ProtocolType>(text, true, out var protocol) && Enum.IsDefined(protocol)) return protocol;
        var normalized = text.ToLowerInvariant().Replace(" ", "");
        return normalized switch
        {
            "s7" or "siemens" or "siemenss7" or "西门子" or "西门子s7" => ProtocolType.SiemensS7,
            "modbus" or "modbus tcp" or "modbustcp" or "莫迪康" or "modbus-tcp" => ProtocolType.ModbusTcp,
            "modbusrtu" or "modbus rtu" => ProtocolType.ModbusRtu,
            "modbusrtuovertcp" or "modbus rtu over tcp" => ProtocolType.ModbusRtuOverTcp,
            "opcua" or "opc ua" or "opc-ua" or "opc" => ProtocolType.OpcUa,
            "mqtt" => ProtocolType.Mqtt,
            "iec104" or "iec-104" => ProtocolType.Iec104,
            "iec61850" or "iec-61850" => ProtocolType.Iec61850,
            "mitsubishimc" or "mc" => ProtocolType.MitsubishiMc,
            "omronfins" or "fins" => ProtocolType.OmronFins,
            "inovance" or "汇川" => ProtocolType.Inovance,
            "xinje" or "信捷" => ProtocolType.Xinje,
            "delta" or "台达" => ProtocolType.Delta,
            "keyence" or "基恩士" => ProtocolType.Keyence,
            "ethernetip" or "eip" => ProtocolType.EtherNetIp,
            "bacnetip" or "bacnet" => ProtocolType.BacnetIp,
            _ => null
        };
    }

    private static string NormalizeIoTypeFromDataType(string dataType) => IsIoTypeToken(dataType) ? dataType.Trim() : "";

    private static bool IsIoTypeToken(string value) => value.Trim().ToUpperInvariant() is "DI" or "DO" or "AI" or "AO";

    private static bool ParseBoolValue(string raw, bool fallback)
    {
        var text = raw.Trim().ToLowerInvariant();
        return text switch
        {
            "是" or "true" or "1" or "yes" or "y" or "on" or "启用" or "可写" or "读写" => true,
            "否" or "false" or "0" or "no" or "n" or "off" or "停用" or "只读" => false,
            _ => fallback
        };
    }

    private static bool TryInt(string raw, [NotNullWhen(true)] out int? value)
    {
        value = null;
        var text = raw.Trim();
        if (text == "") return false;
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            if (int.TryParse(text[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex)) { value = hex; return true; }
            return false;
        }
        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)) { value = number; return true; }
        return false;
    }

    private static bool TryDouble(string raw, out double value)
    {
        value = 0;
        var text = raw.Trim().Replace("%", "");
        if (text == "") return false;
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
    }

    private static string Fmt(double value) => value == 0 ? "0" : value.ToString("0.###############", CultureInfo.InvariantCulture);
    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    private static string CleanName(string value, int max) => Truncate(value.Trim(), max);

    private static List<string> SplitTagList(string raw) =>
        raw.Split([';', ',', '，', '；', '|', '、'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private static string UniqueName(string baseName, int maxLength, IEnumerable<string> existing)
    {
        var used = new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase);
        var stem = baseName.Length > maxLength - 4 ? baseName[..(maxLength - 4)] : baseName;
        var candidate = Truncate(baseName, maxLength);
        var n = 1;
        while (used.Contains(candidate))
        {
            var suffix = "_生成" + (n == 1 ? "" : n.ToString(CultureInfo.InvariantCulture));
            candidate = Truncate(stem, maxLength - suffix.Length) + suffix;
            n++;
        }
        return candidate;
    }

    private static T Clone<T>(T value) where T : class =>
        JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, ProjectFormat.Json), ProjectFormat.Json)!;

    private void Error(string code, string target, string message, string? file = null, int? row = null) =>
        _plan.Conflicts.Add(new GenerationConflict(code, "error", target, message, file, row));

    private void Warn(string code, string target, string message, string? file = null, int? row = null) =>
        _plan.Conflicts.Add(new GenerationConflict(code, "warning", target, message, file, row));
}

