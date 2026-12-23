using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;
using Scada.Engine.Alarms;
using Scada.Engine.Oee;

namespace Scada.Server.Services;

/// <summary>
/// 工程业务场景回归执行器：在隔离的临时 SQLite 库与内存缓存上运行真实的报警评估器
/// (<see cref="AlarmEvaluator"/>) 与 OEE 采集器 (<see cref="OeeCollectorService"/>)，
/// 不连接任何现场设备、不写主库、不调用控制接口。相同场景与相同配置得到相同结果。
/// </summary>
public sealed class BusinessScenarioRunner(IDbContextFactory<ConfigDbContext> configFactory)
{
    public const string EngineVersion = "sim-v1";

    public async Task<BusinessScenarioRun> RunAsync(string name, IReadOnlyList<BusinessScenarioStep> steps,
        IReadOnlyList<BusinessScenarioAssertion> assertions, string configHash, string scenarioHash,
        string runBy, CancellationToken ct)
    {
        var startedTs = ScadaTime.NowMs();
        var watch = Stopwatch.StartNew();

        // 1) 读取当前工程的配置快照（只读）。
        await using (var live = await configFactory.CreateDbContextAsync(ct))
        {
            var tags = await live.Tags.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
            var devices = await live.Devices.AsNoTracking().OrderBy(x => x.Id).Select(x => x.Id).ToListAsync(ct);
            var rules = await live.AlarmRules.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
            var lines = await live.ProductionLines.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
            var products = await live.ProductionProducts.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
            var areas = await live.Areas.AsNoTracking().ToListAsync(ct);

            var tempRoot = Path.Combine(Path.GetTempPath(), "scada-scenario-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            try
            {
                // 隔离库只服务仿真读取，关闭外键强制：只复制 OEE 采集器需要的产线/产品/区域行，
                // 不必连带复制测点、设备、通道等无关表，避免把整个配置库搬一遍。
                var configOptions = new DbContextOptionsBuilder<ConfigDbContext>()
                    .UseSqlite($"Data Source={Path.Combine(tempRoot, "config.db")};Foreign Keys=False").Options;
                var runtimeOptions = new DbContextOptionsBuilder<RuntimeDbContext>()
                    .UseSqlite($"Data Source={Path.Combine(tempRoot, "runtime.db")}").Options;
                await using (var isolated = new ConfigDbContext(configOptions))
                {
                    await isolated.Database.EnsureCreatedAsync(ct);
                    // EnsureCreated 会落库模型内置的种子区域，先排除已存在的 Id 再复制当前工程区域。
                    var existingAreaIds = (await isolated.Areas.AsNoTracking().Select(x => x.Id).ToListAsync(ct)).ToHashSet();
                    isolated.Areas.AddRange(areas.Where(x => !existingAreaIds.Contains(x.Id)));
                    await isolated.SaveChangesAsync(ct);
                    isolated.ProductionProducts.AddRange(products);
                    isolated.ProductionLines.AddRange(lines);
                    await isolated.SaveChangesAsync(ct);
                }
                await using (var runtime = new RuntimeDbContext(runtimeOptions))
                    await runtime.Database.EnsureCreatedAsync(ct);

                var cache = new FakeRealtimeCache();
                var services = new ServiceCollection().BuildServiceProvider();
                var oee = new OeeCollectorService(services, new SimpleFactory<ConfigDbContext>(configOptions),
                    new SimpleFactory<RuntimeDbContext>(runtimeOptions), cache, Options.Create(new ScadaSettings()),
                    NullLogger<OeeCollectorService>.Instance);

                var tagById = tags.ToDictionary(x => x.Id);
                var rulesByTag = rules.GroupBy(x => x.TagId).ToDictionary(g => g.Key, g => (IReadOnlyList<AlarmRule>)g.ToList());
                var evaluator = new AlarmEvaluator();
                var raisedRules = new HashSet<int>();
                var simNow = startedTs;
                var stepResults = new List<BusinessScenarioStepResult>();

                async Task TickAsync()
                {
                    // 仿真扫描：每个拍点把缓存值的时间刷到当前仿真时刻，避免被 OEE 的新鲜度判定当成断线。
                    foreach (var value in cache.Snapshot().Values)
                        if (value.Ts != simNow) cache.Set(value with { Ts = simNow });
                    foreach (var pair in rulesByTag)
                    {
                        if (!tagById.TryGetValue(pair.Key, out var tag)) continue;
                        var value = cache.Get(pair.Key);
                        if (value is null) continue;
                        foreach (var transition in evaluator.Evaluate(tag, value, pair.Value, simNow, id => cache.Get(id)))
                        {
                            if (transition.Rule.TagId != pair.Key) continue;
                            if (transition.Kind == AlarmTransitionKind.Raise) raisedRules.Add(transition.Rule.Id);
                        }
                    }
                    await oee.SampleOnceAsync(simNow, ct);
                }

                // 2) 执行动作序列。
                foreach (var step in steps)
                {
                    ct.ThrowIfCancellationRequested();
                    var action = (step.Action ?? "").Trim().ToLowerInvariant();
                    string detail;
                    switch (action)
                    {
                        case BusinessScenarioActions.Set:
                        {
                            if (step.TagId is not int tagId || !tagById.ContainsKey(tagId))
                                throw new ArgumentException($"场景动作引用了不存在的测点：{step.TagId}");
                            var previous = cache.Get(tagId);
                            var value = step.Value ?? previous?.Value ?? 0;
                            var quality = ParseQuality(step.Quality) ?? TagQuality.Good;
                            cache.Set(new TagValue(tagId, value, quality, simNow));
                            detail = $"测点 #{tagId} = {value.ToString("0.###", CultureInfo.InvariantCulture)}（{quality}）";
                            break;
                        }
                        case BusinessScenarioActions.Wait:
                            detail = $"等待 {Math.Max(0, step.WaitMs)} ms";
                            break;
                        case BusinessScenarioActions.DeviceOffline:
                        {
                            var deviceId = RequireDevice(step.DeviceId, devices);
                            var ids = tags.Where(x => x.DeviceId == deviceId).Select(x => x.Id).ToList();
                            foreach (var id in ids)
                            {
                                var previous = cache.Get(id);
                                cache.Set(new TagValue(id, previous?.Value ?? 0, TagQuality.Bad, simNow));
                            }
                            detail = $"设备 #{deviceId} 通信中断，{ids.Count} 个测点质量为 Bad";
                            break;
                        }
                        case BusinessScenarioActions.DeviceOnline:
                        {
                            var deviceId = RequireDevice(step.DeviceId, devices);
                            var ids = tags.Where(x => x.DeviceId == deviceId).Select(x => x.Id).ToList();
                            foreach (var id in ids)
                            {
                                var previous = cache.Get(id);
                                cache.Set(new TagValue(id, previous?.Value ?? 0, TagQuality.Good, simNow));
                            }
                            detail = $"设备 #{deviceId} 通信恢复，{ids.Count} 个测点质量为 Good";
                            break;
                        }
                        default:
                            throw new ArgumentException($"未知的场景动作：{step.Action}（可选：{string.Join(" / ", BusinessScenarioActions.All)}）");
                    }

                    if (step.WaitMs > 0) simNow += step.WaitMs;
                    await TickAsync();
                    stepResults.Add(new BusinessScenarioStepResult(stepResults.Count + 1, action, detail, simNow));
                }

                // 3) 评估预期结果。
                var ruleIds = rules.Select(x => x.Id).ToHashSet();
                var lineIds = lines.Select(x => x.Id).ToHashSet();
                var assertionResults = new List<BusinessScenarioAssertionResult>();
                await using var runtimeRead = new RuntimeDbContext(runtimeOptions);
                var downtimeEvents = await runtimeRead.DowntimeEvents.AsNoTracking().ToListAsync(ct);
                var rollups = await runtimeRead.OeeRollups.AsNoTracking().ToListAsync(ct);
                foreach (var assertion in assertions)
                {
                    var kind = (assertion.Kind ?? "").Trim().ToLowerInvariant();
                    bool passed;
                    string target = "";
                    string expected = "";
                    string actual = "";
                    switch (kind)
                    {
                        case BusinessScenarioAssertionKinds.AlarmRaised:
                        case BusinessScenarioAssertionKinds.AlarmNotRaised:
                        {
                            var ruleId = assertion.RuleId ?? 0;
                            var exists = ruleIds.Contains(ruleId);
                            var raised = exists && raisedRules.Contains(ruleId);
                            passed = kind == BusinessScenarioAssertionKinds.AlarmRaised ? raised : exists && !raised;
                            target = $"报警规则 #{ruleId}（{(exists ? rules.First(r => r.Id == ruleId).Message ?? "未命名" : "不存在")}）";
                            expected = kind == BusinessScenarioAssertionKinds.AlarmRaised ? "产生报警" : "不产生报警";
                            actual = !exists ? "规则不存在" : raised ? "已触发报警" : "未触发报警";
                            break;
                        }
                        case BusinessScenarioAssertionKinds.DowntimeOpen:
                        {
                            var lineId = assertion.LineId ?? 0;
                            var events = downtimeEvents.Where(x => x.LineId == lineId).ToList();
                            var open = events.Where(x => x.EndTs is null)
                                .Where(x => string.IsNullOrWhiteSpace(assertion.State)
                                    || string.Equals(x.State.ToString(), assertion.State.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
                            passed = lineIds.Contains(lineId) && open.Count > 0;
                            target = $"产线 #{lineId} 停机计时";
                            expected = string.IsNullOrWhiteSpace(assertion.State) ? "存在未结束的停机事件" : $"存在未结束的 {assertion.State} 停机事件";
                            actual = !lineIds.Contains(lineId) ? "产线不存在"
                                : open.Count > 0 ? $"已开始停机计时（{open[0].State}，起始 {open[0].StartTs}）"
                                : events.Count == 0 ? "没有停机事件" : "停机事件已结束";
                            break;
                        }
                        case BusinessScenarioAssertionKinds.CounterDelta:
                        {
                            var lineId = assertion.LineId ?? 0;
                            var counter = (assertion.Counter ?? "").Trim();
                            // 正常增量由采集器写入分钟预聚合（Good/Reject/Scrap），Total = 三者之和。
                            var rows = rollups.Where(x => x.LineId == lineId).ToList();
                            var sum = counter.ToLowerInvariant() switch
                            {
                                "good" => rows.Sum(x => x.GoodCount),
                                "reject" => rows.Sum(x => x.RejectCount),
                                "total" => rows.Sum(x => x.GoodCount + x.RejectCount + x.ScrapCount),
                                _ => 0
                            };
                            var expectedValue = assertion.Expected ?? 0;
                            passed = lineIds.Contains(lineId) && Math.Abs(sum - expectedValue) < 1e-3;
                            target = $"产线 #{lineId} 计数 {counter}";
                            expected = $"增量 +{expectedValue.ToString("0.###", CultureInfo.InvariantCulture)}";
                            actual = !lineIds.Contains(lineId) ? "产线不存在" : $"增量 {sum.ToString("0.###", CultureInfo.InvariantCulture)}";
                            break;
                        }
                        case BusinessScenarioAssertionKinds.TagQuality:
                        {
                            var tagId = assertion.TagId ?? 0;
                            var value = cache.Get(tagId);
                            var wanted = assertion.Quality ?? "Bad";
                            passed = value is not null && string.Equals(value.Quality.ToString(), wanted, StringComparison.OrdinalIgnoreCase);
                            target = $"测点 #{tagId} 质量";
                            expected = wanted;
                            actual = value is null ? "无采样" : value.Quality.ToString();
                            break;
                        }
                        case BusinessScenarioAssertionKinds.TagValue:
                        {
                            var tagId = assertion.TagId ?? 0;
                            var value = cache.Get(tagId);
                            var expectedValue = assertion.Expected ?? 0;
                            passed = value is not null && Math.Abs(value.Value - expectedValue) < 1e-6;
                            target = $"测点 #{tagId} 数值";
                            expected = expectedValue.ToString("0.###", CultureInfo.InvariantCulture);
                            actual = value is null ? "无采样" : value.Value.ToString("0.###", CultureInfo.InvariantCulture);
                            break;
                        }
                        default:
                            passed = false;
                            target = $"未知断言：{assertion.Kind}";
                            expected = $"可选：{string.Join(" / ", BusinessScenarioAssertionKinds.All)}";
                            actual = "未知断言类型";
                            break;
                    }
                    assertionResults.Add(new BusinessScenarioAssertionResult(assertionResults.Count + 1, kind, target, passed, expected, actual));
                }

                var passedCount = assertionResults.Count(x => x.Passed);
                var total = assertionResults.Count;
                var failedCount = total - passedCount;
                var passedRun = total > 0 && failedCount == 0;
                var summary = total == 0 ? "场景没有定义预期结果"
                    : passedRun ? $"全部 {total} 项预期结果通过"
                    : $"{failedCount}/{total} 项预期结果未通过：" + string.Join("；", assertionResults.Where(x => !x.Passed).Select(x => $"{x.Target} 期望 {x.Expected}，实际 {x.Actual}"));
                watch.Stop();
                var runId = $"SR-{DateTimeOffset.FromUnixTimeMilliseconds(startedTs):yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
                return new BusinessScenarioRun(runId, 0, name, configHash, scenarioHash, startedTs, watch.ElapsedMilliseconds,
                    runBy, passedRun, total, passedCount, failedCount, summary, stepResults, assertionResults, EngineVersion);
            }
            finally
            {
                try { Directory.Delete(tempRoot, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
    }

    private static int RequireDevice(int? deviceId, IReadOnlyList<int> devices)
    {
        if (deviceId is not int id || !devices.Contains(id)) throw new ArgumentException($"场景动作引用了不存在的设备：{deviceId}");
        return id;
    }

    private static TagQuality? ParseQuality(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return Enum.TryParse<TagQuality>(text.Trim(), true, out var quality)
            ? quality
            : throw new ArgumentException($"未知的测点质量：{text}（可选：{string.Join(" / ", Enum.GetNames<TagQuality>())}）");
    }

    public static string HashOf(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    private sealed class SimpleFactory<T>(DbContextOptions<T> options) : IDbContextFactory<T> where T : DbContext
    {
        public T CreateDbContext() => (T)(Activator.CreateInstance(typeof(T), options)
            ?? throw new InvalidOperationException($"无法创建 {typeof(T).Name}"));
    }

    /// <summary>隔离仿真的内存缓存：只服务场景执行，不接触实时总线与真实采集数据。</summary>
    private sealed class FakeRealtimeCache : IRealtimeCache
    {
        private readonly Dictionary<int, TagValue> _values = [];

        public void Set(TagValue value) => _values[value.TagId] = value;
        public void Remove(int tagId) => _values.Remove(tagId);
        public TagValue? Get(int tagId) => _values.GetValueOrDefault(tagId);
        public IReadOnlyList<TagValue> GetMany(IEnumerable<int> tagIds) =>
            tagIds.Select(Get).Where(x => x is not null).Select(x => x!).ToList();
        public IReadOnlyDictionary<int, TagValue> Snapshot() => new Dictionary<int, TagValue>(_values);
    }
}
