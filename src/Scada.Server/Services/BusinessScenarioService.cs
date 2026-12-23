using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;

namespace Scada.Server.Services;

/// <summary>
/// 工程业务场景回归：场景 CRUD 与执行入口。场景定义保存在配置库（更新写审计），
/// 运行结果按"配置版本内容指纹 + 场景指纹"归档为 JSON 文件，供发布门禁、验收中心与页面追溯。
/// </summary>
public sealed class BusinessScenarioService(
    IDbContextFactory<ConfigDbContext> configFactory,
    BusinessScenarioRunner runner,
    IOptions<ScadaSettings> options,
    ILogger<BusinessScenarioService>? logger = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public string Root => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(options.Value.ConfigDbPath))!, "scenarios");
    private string RunsRoot => Path.Combine(Root, "runs");
    private string SuitesRoot => Path.Combine(Root, "suites");

    public async Task<IReadOnlyList<BusinessScenarioView>> ListAsync(CancellationToken ct = default)
    {
        await using var db = await configFactory.CreateDbContextAsync(ct);
        var rows = await db.ProjectBusinessScenarios.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
        return rows.Select(BusinessScenarioJson.ToView).ToList();
    }

    public async Task<BusinessScenarioView?> GetAsync(int id, CancellationToken ct = default)
    {
        await using var db = await configFactory.CreateDbContextAsync(ct);
        var row = await db.ProjectBusinessScenarios.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        return row is null ? null : BusinessScenarioJson.ToView(row);
    }

    public async Task<BusinessScenarioView> SaveAsync(int? id, BusinessScenarioRequest request, string userName, CancellationToken ct = default)
    {
        var normalized = await NormalizeAsync(request, ct);
        await using var db = await configFactory.CreateDbContextAsync(ct);
        ProjectBusinessScenario? entity = null;
        if (id is int existingId)
        {
            entity = await db.ProjectBusinessScenarios.FirstOrDefaultAsync(x => x.Id == existingId, ct)
                ?? throw new KeyNotFoundException($"未找到业务场景 #{existingId}");
        }
        if (await db.ProjectBusinessScenarios.AnyAsync(x => x.Name == normalized.Name && x.Id != (id ?? 0), ct))
            throw new ArgumentException($"已存在同名业务场景：{normalized.Name}");
        if (entity is null)
        {
            entity = new ProjectBusinessScenario();
            db.ProjectBusinessScenarios.Add(entity);
        }
        entity.Name = normalized.Name;
        entity.Description = normalized.Description;
        entity.Enabled = normalized.Enabled;
        entity.BlockPublish = normalized.BlockPublish;
        entity.StepsJson = JsonSerializer.Serialize(request.Steps ?? [], Json);
        entity.AssertionsJson = JsonSerializer.Serialize(request.Assertions ?? [], Json);
        entity.UpdatedTs = ScadaTime.NowMs();
        entity.UpdatedBy = userName;
        await db.SaveChangesAsync(ct);
        return BusinessScenarioJson.ToView(entity);
    }

    public async Task<bool> DeleteAsync(int id, CancellationToken ct = default)
    {
        await using var db = await configFactory.CreateDbContextAsync(ct);
        var entity = await db.ProjectBusinessScenarios.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (entity is null) return false;
        db.ProjectBusinessScenarios.Remove(entity);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<BusinessScenarioRun> RunAsync(int scenarioId, string runBy, CancellationToken ct = default)
    {
        await using var db = await configFactory.CreateDbContextAsync(ct);
        var entity = await db.ProjectBusinessScenarios.AsNoTracking().FirstOrDefaultAsync(x => x.Id == scenarioId, ct)
            ?? throw new KeyNotFoundException($"未找到业务场景 #{scenarioId}");
        var configHash = await LatestConfigHashAsync(db, ct);
        var run = await ExecuteAsync(entity, configHash, runBy, ct);
        WriteRun(run);
        return run;
    }

    /// <summary>执行全部已启用场景（blockPublishOnly=false 用于手动"全部运行"与验收，true 用于发布门禁）。</summary>
    public async Task<BusinessScenarioSuiteResult> RunEnabledAsync(string runBy, bool blockPublishOnly = false, CancellationToken ct = default)
    {
        await using var db = await configFactory.CreateDbContextAsync(ct);
        var rows = await db.ProjectBusinessScenarios.AsNoTracking().Where(x => x.Enabled).OrderBy(x => x.Id).ToListAsync(ct);
        if (blockPublishOnly) rows = rows.Where(x => x.BlockPublish).ToList();
        var configHash = await LatestConfigHashAsync(db, ct);
        var runs = new List<BusinessScenarioRun>();
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            var run = await ExecuteAsync(row, configHash, runBy, ct);
            WriteRun(run);
            runs.Add(run);
        }
        var suite = new BusinessScenarioSuiteResult(
            $"SS-{DateTimeOffset.FromUnixTimeMilliseconds(ScadaTime.NowMs()):yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}",
            configHash, ScadaTime.NowMs(), runBy, runs.Count, runs.Count(x => x.Passed), runs.Count(x => !x.Passed),
            runs.All(x => x.Passed), runs);
        WriteSuite(suite);
        return suite;
    }

    public IReadOnlyList<BusinessScenarioRun> ListRuns(int limit = 30, int? scenarioId = null)
    {
        var result = new List<BusinessScenarioRun>();
        if (!Directory.Exists(RunsRoot)) return result;
        foreach (var file in Directory.EnumerateFiles(RunsRoot, "*.json").OrderByDescending(x => x, StringComparer.Ordinal))
        {
            var run = ReadJson<BusinessScenarioRun>(file);
            if (run is null) continue;
            if (scenarioId is int id && run.ScenarioId != id) continue;
            result.Add(run);
            if (result.Count >= limit) break;
        }
        return result.OrderByDescending(x => x.StartedTs).ThenByDescending(x => x.Id, StringComparer.Ordinal).Take(Math.Clamp(limit, 1, 200)).ToList();
    }

    /// <summary>验收快照里的场景回归摘要：运行全部已启用场景并返回确定性摘要（含失败明细）。</summary>
    public async Task<BusinessScenarioAcceptanceSummary> EvaluateForAcceptanceAsync(CancellationToken ct = default)
    {
        var suite = await RunEnabledAsync("system:acceptance", false, ct);
        var summary = new BusinessScenarioAcceptanceSummary
        {
            Total = (await ListAsync(ct)).Count,
            Enabled = suite.TotalScenarios,
            Passed = suite.PassedScenarios,
            Failed = suite.FailedScenarios,
            AllPassed = suite.AllPassed,
            ConfigHash = suite.ConfigHash
        };
        foreach (var failed in suite.Runs.Where(x => !x.Passed))
        {
            summary.FailedNames.Add(failed.ScenarioName);
            summary.FailureDetails.Add($"{failed.ScenarioName}：{failed.Summary}");
        }
        return summary;
    }

    private async Task<BusinessScenarioRun> ExecuteAsync(ProjectBusinessScenario entity, string configHash, string runBy, CancellationToken ct)
    {
        var steps = BusinessScenarioJson.ReadSteps(entity.StepsJson);
        var assertions = BusinessScenarioJson.ReadAssertions(entity.AssertionsJson);
        var scenarioHash = BusinessScenarioRunner.HashOf(entity.StepsJson + "|" + entity.AssertionsJson);
        var run = await runner.RunAsync(entity.Name, steps, assertions, configHash, scenarioHash, runBy, ct);
        return run with { ScenarioId = entity.Id };
    }

    private async Task<ProjectBusinessScenario> NormalizeAsync(BusinessScenarioRequest request, CancellationToken ct)
    {
        var name = (request.Name ?? "").Trim();
        if (name.Length == 0) throw new ArgumentException("请填写场景名称");
        if (name.Length > 100) throw new ArgumentException("场景名称不能超过 100 个字符");
        var description = (request.Description ?? "").Trim();
        if (description.Length > 500) throw new ArgumentException("场景说明不能超过 500 个字符");
        var steps = request.Steps ?? [];
        var assertions = request.Assertions ?? [];
        if (steps.Count == 0) throw new ArgumentException("场景至少需要一个模拟输入动作");
        if (assertions.Count == 0) throw new ArgumentException("场景至少需要一条预期结果");
        if (steps.Count > 200) throw new ArgumentException("单个场景的模拟动作不能超过 200 步");
        if (assertions.Count > 100) throw new ArgumentException("单个场景的预期结果不能超过 100 条");

        await using var db = await configFactory.CreateDbContextAsync(ct);
        var tagIds = (await db.Tags.AsNoTracking().Select(x => x.Id).ToListAsync(ct)).ToHashSet();
        var deviceIds = (await db.Devices.AsNoTracking().Select(x => x.Id).ToListAsync(ct)).ToHashSet();
        var ruleIds = (await db.AlarmRules.AsNoTracking().Select(x => x.Id).ToListAsync(ct)).ToHashSet();
        var lineIds = (await db.ProductionLines.AsNoTracking().Select(x => x.Id).ToListAsync(ct)).ToHashSet();

        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            var action = (step.Action ?? "").Trim().ToLowerInvariant();
            if (!BusinessScenarioActions.All.Contains(action))
                throw new ArgumentException($"第 {i + 1} 步使用了未知动作：{step.Action}（可选：{string.Join(" / ", BusinessScenarioActions.All)}）");
            if (step.WaitMs is < 0 or > 86_400_000) throw new ArgumentException($"第 {i + 1} 步的等待时长须在 0 到 86,400,000 毫秒之间");
            if (action == BusinessScenarioActions.Set)
            {
                if (step.TagId is not int tagId || !tagIds.Contains(tagId))
                    throw new ArgumentException($"第 {i + 1} 步引用了不存在的测点：{step.TagId}");
                if (step.Value is double value && !double.IsFinite(value)) throw new ArgumentException($"第 {i + 1} 步的测点值必须是有限数字");
                if (!string.IsNullOrWhiteSpace(step.Quality) && !Enum.TryParse<TagQuality>(step.Quality.Trim(), true, out _))
                    throw new ArgumentException($"第 {i + 1} 步使用了未知的测点质量：{step.Quality}");
            }
            else if (action is BusinessScenarioActions.DeviceOffline or BusinessScenarioActions.DeviceOnline)
            {
                if (step.DeviceId is not int deviceId || !deviceIds.Contains(deviceId))
                    throw new ArgumentException($"第 {i + 1} 步引用了不存在的设备：{step.DeviceId}");
            }
            else if (step.WaitMs <= 0)
            {
                throw new ArgumentException($"第 {i + 1} 步为等待动作，waitMs 必须大于 0");
            }
        }

        for (var i = 0; i < assertions.Count; i++)
        {
            var assertion = assertions[i];
            var kind = (assertion.Kind ?? "").Trim().ToLowerInvariant();
            if (!BusinessScenarioAssertionKinds.All.Contains(kind))
                throw new ArgumentException($"第 {i + 1} 条预期结果类型未知：{assertion.Kind}（可选：{string.Join(" / ", BusinessScenarioAssertionKinds.All)}）");
            switch (kind)
            {
                case BusinessScenarioAssertionKinds.AlarmRaised:
                case BusinessScenarioAssertionKinds.AlarmNotRaised:
                    if (assertion.RuleId is not int ruleId || !ruleIds.Contains(ruleId))
                        throw new ArgumentException($"第 {i + 1} 条预期结果引用了不存在的报警规则：{assertion.RuleId}");
                    break;
                case BusinessScenarioAssertionKinds.DowntimeOpen:
                    if (assertion.LineId is not int lineId || !lineIds.Contains(lineId))
                        throw new ArgumentException($"第 {i + 1} 条预期结果引用了不存在的产线：{assertion.LineId}");
                    break;
                case BusinessScenarioAssertionKinds.CounterDelta:
                    if (assertion.LineId is not int counterLineId || !lineIds.Contains(counterLineId))
                        throw new ArgumentException($"第 {i + 1} 条预期结果引用了不存在的产线：{assertion.LineId}");
                    var counterName = (assertion.Counter ?? "").Trim().ToLowerInvariant();
                    if (counterName is not ("good" or "reject" or "total"))
                        throw new ArgumentException($"第 {i + 1} 条预期结果缺少有效的计数器名称（Good / Reject / Total）");
                    if (assertion.Expected is not double expected || !double.IsFinite(expected))
                        throw new ArgumentException($"第 {i + 1} 条预期结果缺少有效的期望增量");
                    break;
                case BusinessScenarioAssertionKinds.TagQuality:
                    if (assertion.TagId is not int qualityTagId || !tagIds.Contains(qualityTagId))
                        throw new ArgumentException($"第 {i + 1} 条预期结果引用了不存在的测点：{assertion.TagId}");
                    if (!Enum.TryParse<TagQuality>(assertion.Quality ?? "Bad", true, out _))
                        throw new ArgumentException($"第 {i + 1} 条预期结果使用了未知的测点质量：{assertion.Quality}");
                    break;
                case BusinessScenarioAssertionKinds.TagValue:
                    if (assertion.TagId is not int valueTagId || !tagIds.Contains(valueTagId))
                        throw new ArgumentException($"第 {i + 1} 条预期结果引用了不存在的测点：{assertion.TagId}");
                    if (assertion.Expected is not double expectedValue || !double.IsFinite(expectedValue))
                        throw new ArgumentException($"第 {i + 1} 条预期结果缺少有效的期望值");
                    break;
            }
        }

        return new ProjectBusinessScenario
        {
            Name = name, Description = description, Enabled = request.Enabled, BlockPublish = request.BlockPublish
        };
    }

    private static async Task<string> LatestConfigHashAsync(ConfigDbContext db, CancellationToken ct) =>
        await db.ConfigVersions.AsNoTracking().OrderByDescending(x => x.Id).Select(x => x.ContentSha256).FirstOrDefaultAsync(ct) ?? "";

    private void WriteRun(BusinessScenarioRun run) => WriteJson(Path.Combine(RunsRoot, run.Id + ".json"), run);
    private void WriteSuite(BusinessScenarioSuiteResult suite) => WriteJson(Path.Combine(SuitesRoot, suite.Id + ".json"), suite);

    private T? ReadJson<T>(string path) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json); }
        catch (Exception ex) { logger?.LogWarning(ex, "读取场景回归文件失败：{Path}", path); return null; }
    }

    private static void WriteJson<T>(string path, T value)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var temp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(value, Json));
        File.Move(temp, path, true);
    }
}
