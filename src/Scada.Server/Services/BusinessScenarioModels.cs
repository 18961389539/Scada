using System.Text.Json;
using Scada.Core.Entities;

namespace Scada.Server.Services;

/// <summary>业务场景动作：只改隔离仿真里的缓存与时间，不连接现场设备、不调用控制接口。</summary>
public static class BusinessScenarioActions
{
    public const string Set = "set";
    public const string Wait = "wait";
    public const string DeviceOffline = "device-offline";
    public const string DeviceOnline = "device-online";

    public static readonly string[] All = [Set, Wait, DeviceOffline, DeviceOnline];
}

/// <summary>业务场景预期结果类型。</summary>
public static class BusinessScenarioAssertionKinds
{
    public const string AlarmRaised = "alarm-raised";
    public const string AlarmNotRaised = "alarm-not-raised";
    public const string DowntimeOpen = "downtime-open";
    public const string CounterDelta = "counter-delta";
    public const string TagQuality = "tag-quality";
    public const string TagValue = "tag-value";

    public static readonly string[] All = [AlarmRaised, AlarmNotRaised, DowntimeOpen, CounterDelta, TagQuality, TagValue];
}

public sealed record BusinessScenarioStep(
    string Action,
    int? TagId = null,
    int? DeviceId = null,
    double? Value = null,
    int WaitMs = 0,
    string? Quality = null);

public sealed record BusinessScenarioAssertion(
    string Kind,
    int? RuleId = null,
    int? TagId = null,
    int? LineId = null,
    string? Counter = null,
    double? Expected = null,
    string? State = null,
    string? Quality = null);

public sealed record BusinessScenarioRequest(
    string Name,
    string? Description = null,
    bool Enabled = true,
    bool BlockPublish = true,
    List<BusinessScenarioStep>? Steps = null,
    List<BusinessScenarioAssertion>? Assertions = null);

public sealed record BusinessScenarioView(
    int Id,
    string Name,
    string Description,
    bool Enabled,
    bool BlockPublish,
    IReadOnlyList<BusinessScenarioStep> Steps,
    IReadOnlyList<BusinessScenarioAssertion> Assertions,
    string StepsHash,
    long UpdatedTs,
    string UpdatedBy);

public sealed record BusinessScenarioStepResult(int Order, string Action, string Detail, long SimTs);

public sealed record BusinessScenarioAssertionResult(int Order, string Kind, string Target, bool Passed, string Expected, string Actual);

public sealed record BusinessScenarioRun(
    string Id,
    int ScenarioId,
    string ScenarioName,
    string ConfigHash,
    string ScenarioHash,
    long StartedTs,
    long DurationMs,
    string RunBy,
    bool Passed,
    int TotalAssertions,
    int PassedAssertions,
    int FailedAssertions,
    string Summary,
    IReadOnlyList<BusinessScenarioStepResult> Steps,
    IReadOnlyList<BusinessScenarioAssertionResult> Assertions,
    string Engine = "sim-v1");

public sealed record BusinessScenarioSuiteResult(
    string Id,
    string ConfigHash,
    long RunTs,
    string RunBy,
    int TotalScenarios,
    int PassedScenarios,
    int FailedScenarios,
    bool AllPassed,
    IReadOnlyList<BusinessScenarioRun> Runs);

/// <summary>写入验收快照的场景回归摘要（只含确定性内容，不含时间戳与运行耗时）。</summary>
public sealed class BusinessScenarioAcceptanceSummary
{
    public int Total { get; set; }
    public int Enabled { get; set; }
    public int Passed { get; set; }
    public int Failed { get; set; }
    public bool AllPassed { get; set; } = true;
    public string ConfigHash { get; set; } = "";
    public List<string> FailedNames { get; set; } = [];
    public List<string> FailureDetails { get; set; } = [];
}

public static class BusinessScenarioJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static IReadOnlyList<BusinessScenarioStep> ReadSteps(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<List<BusinessScenarioStep>>(json, Options) ?? []; }
        catch (JsonException) { return []; }
    }

    public static IReadOnlyList<BusinessScenarioAssertion> ReadAssertions(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<List<BusinessScenarioAssertion>>(json, Options) ?? []; }
        catch (JsonException) { return []; }
    }

    public static BusinessScenarioView ToView(ProjectBusinessScenario entity) => new(
        entity.Id, entity.Name, entity.Description, entity.Enabled, entity.BlockPublish,
        ReadSteps(entity.StepsJson), ReadAssertions(entity.AssertionsJson),
        BusinessScenarioRunner.HashOf(entity.StepsJson + "|" + entity.AssertionsJson),
        entity.UpdatedTs, entity.UpdatedBy);
}
