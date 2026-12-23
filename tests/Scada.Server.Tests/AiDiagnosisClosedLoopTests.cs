using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;
using Scada.Server.Ai;

namespace Scada.Server.Tests;

public sealed class AiDiagnosisClosedLoopTests(DiagnosisSite site) : IClassFixture<DiagnosisSite>
{
    private readonly DiagnosisSite _site = site;

    private string AnchorRange => $"from={_site.AnchorDayStart}&to={_site.AnchorDayEnd}";

    private static string Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) ? value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.ToString() : "";

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private async Task<JsonElement> CreateCaseAsync(HttpClient client, string kind, string query)
    {
        var response = await client.PostAsJsonAsync("/api/diagnosis-cases", new { kind, from = _site.AnchorDayStart.ToString(CultureInfo.InvariantCulture), to = _site.AnchorDayEnd.ToString(CultureInfo.InvariantCulture) });
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"记录诊断案例失败：{response.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    [Fact]
    public async Task RecordCaseStoresImmutableSnapshotWithCitationCheckAndNoControlCalls()
    {
        var admin = await _site.ClientAsync("admin");
        var runtimeFactory = _site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
        int requestsBefore, commandsBefore;
        await using (var runtime = await runtimeFactory.CreateDbContextAsync())
        {
            requestsBefore = await runtime.ControlRequests.CountAsync();
            commandsBefore = await runtime.GatewayCommands.CountAsync();
        }

        var stored = await CreateCaseAsync(admin, "alarm", AnchorRange);
        var id = Text(stored, "id");
        Assert.StartsWith("DC-", id);
        Assert.Equal("alarm", Text(stored, "kind"));
        Assert.Equal(AiDiagnosisCaseTargets.EngineVersion, Text(stored, "engineVersion"));
        Assert.Equal(64, Text(stored, "reportSha256").Length);
        var check = stored.GetProperty("citationCheck");
        Assert.True(check.GetProperty("passed").GetBoolean(), check.ToString());
        Assert.Equal(0, check.GetProperty("violationCount").GetInt32());
        Assert.True(check.GetProperty("evidenceCount").GetInt32() > 0);
        Assert.Equal("alarm", stored.GetProperty("report").GetProperty("diagnosis").GetString());
        Assert.True(stored.GetProperty("report").GetProperty("evidence").GetArrayLength() > 0);

        var detail = await admin.GetAsync($"/api/diagnosis-cases/{id}");
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        var detailBody = await ReadJsonAsync(detail);
        Assert.Equal(id, Text(detailBody.GetProperty("case"), "id"));
        Assert.Equal(JsonValueKind.Null, detailBody.GetProperty("outcome").ValueKind);

        var list = await admin.GetFromJsonAsync<JsonElement>("/api/diagnosis-cases?kind=alarm");
        Assert.Contains(list.EnumerateArray(), item => Text(item.GetProperty("case"), "id") == id);

        // 诊断与落库过程不得产生任何控制请求或网关命令。
        await using (var runtime = await runtimeFactory.CreateDbContextAsync())
        {
            Assert.Equal(requestsBefore, await runtime.ControlRequests.CountAsync());
            Assert.Equal(commandsBefore, await runtime.GatewayCommands.CountAsync());
        }
    }

    [Fact]
    public async Task OutcomeComputesRankAutomaticallyAndIsWriteOnce()
    {
        var admin = await _site.ClientAsync("admin");
        var stored = await CreateCaseAsync(admin, "alarm", AnchorRange);
        var id = Text(stored, "id");
        var causes = stored.GetProperty("report").GetProperty("possibleCauses").EnumerateArray().ToList();
        Assert.NotEmpty(causes);
        var topCause = Text(causes[0], "cause");
        Assert.False(string.IsNullOrWhiteSpace(topCause));

        var unconfirmed = await admin.PostAsJsonAsync($"/api/diagnosis-cases/{id}/outcome", new
        {
            actualRootCauseCode = "E-OVERHEAT", actualRootCause = topCause, solution = "清理冷却水路", repairMinutes = 25, resolved = true, confirmed = false
        });
        Assert.Equal(HttpStatusCode.BadRequest, unconfirmed.StatusCode);

        var recorded = await admin.PostAsJsonAsync($"/api/diagnosis-cases/{id}/outcome", new
        {
            actualRootCauseCode = "E-OVERHEAT", actualRootCause = topCause, solution = "清理冷却水路", repairMinutes = 25,
            resolved = true, confirmed = true, workOrderNumber = "WO-001", notes = "现场确认"
        });
        var recordedText = await recorded.Content.ReadAsStringAsync();
        Assert.True(recorded.StatusCode == HttpStatusCode.OK, $"回填失败：{recorded.StatusCode} {recordedText}");
        var outcome = JsonDocument.Parse(recordedText).RootElement;
        Assert.Equal(1, outcome.GetProperty("matchedRank").GetInt32());
        Assert.True(outcome.GetProperty("top1Hit").GetBoolean());
        Assert.True(outcome.GetProperty("top3Hit").GetBoolean());
        Assert.Equal(1, outcome.GetProperty("recurrenceCount").GetInt32());
        Assert.Equal("training", Text(outcome, "split"));
        Assert.Equal("admin", Text(outcome, "recordedBy"));

        // 预测快照与回填结果均不可改写：第二次回填被拒绝。
        var duplicate = await admin.PostAsJsonAsync($"/api/diagnosis-cases/{id}/outcome", new
        {
            actualRootCauseCode = "E-OTHER", actualRootCause = "别的", solution = "别的方案", repairMinutes = 5, resolved = true, confirmed = true
        });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        // 未命中的回填：matchedRank 为空，Top1/Top3 为 false；同根因码再次发生会累计复发次数。
        var stored2 = await CreateCaseAsync(admin, "alarm", AnchorRange);
        var id2 = Text(stored2, "id");
        var miss = await admin.PostAsJsonAsync($"/api/diagnosis-cases/{id2}/outcome", new
        {
            actualRootCauseCode = "E-OVERHEAT", actualRootCause = "ZZZ-完全不相关的外部原因", solution = "更换外部断路器", repairMinutes = 40, resolved = true, confirmed = true
        });
        var missBody = await ReadJsonAsync(miss);
        Assert.Equal(JsonValueKind.Null, missBody.GetProperty("matchedRank").ValueKind);
        Assert.False(missBody.GetProperty("top1Hit").GetBoolean());
        Assert.False(missBody.GetProperty("top3Hit").GetBoolean());
        Assert.Equal(2, missBody.GetProperty("recurrenceCount").GetInt32());
    }

    [Fact]
    public async Task HistoricalCasesAttachToDiagnosisButExcludeEvaluationSplit()
    {
        var admin = await _site.ClientAsync("admin");
        var training = await CreateCaseAsync(admin, "alarm", AnchorRange);
        var trainingId = Text(training, "id");
        var trainingOutcome = await admin.PostAsJsonAsync($"/api/diagnosis-cases/{trainingId}/outcome", new
        {
            actualRootCauseCode = "HEAT-COOLING", actualRootCause = "A高温报警 冷却水不足", solution = "检查冷却水流量并清理过滤器",
            repairMinutes = 20, resolved = true, confirmed = true, split = "training"
        });
        Assert.Equal(HttpStatusCode.OK, trainingOutcome.StatusCode);

        var evaluation = await CreateCaseAsync(admin, "alarm", AnchorRange);
        var evaluationId = Text(evaluation, "id");
        var evaluationOutcome = await admin.PostAsJsonAsync($"/api/diagnosis-cases/{evaluationId}/outcome", new
        {
            actualRootCauseCode = "HEAT-COOLING", actualRootCause = "A高温报警 冷却水不足", solution = "独立评测集答案不应泄露",
            repairMinutes = 20, resolved = true, confirmed = true, split = "evaluation"
        });
        Assert.Equal(HttpStatusCode.OK, evaluationOutcome.StatusCode);

        var diagnosis = await admin.GetAsync($"/api/ai/diagnose/alarm?{AnchorRange}");
        Assert.Equal(HttpStatusCode.OK, diagnosis.StatusCode);
        var report = await ReadJsonAsync(diagnosis);
        Assert.True(report.TryGetProperty("historicalCases", out var historical) && historical.ValueKind == JsonValueKind.Array);
        var caseIds = historical.EnumerateArray().Select(item => Text(item, "caseId")).ToList();
        Assert.Contains(trainingId, caseIds);
        Assert.DoesNotContain(evaluationId, caseIds);
        var matched = historical.EnumerateArray().First(item => Text(item, "caseId") == trainingId);
        Assert.Equal(1, matched.GetProperty("recurrenceCount").GetInt32());
        Assert.Contains("冷却水", Text(matched, "solution"));
        Assert.True(matched.GetProperty("similarityScore").GetInt32() > 0);
        Assert.True(matched.TryGetProperty("matchedFeatures", out var matchedFeatures) && matchedFeatures.ValueKind == JsonValueKind.Array);

        // 独立评测集的回填不计入复发次数：其自身复发次数只反映 training 经验集，且不能把 training 的复发次数从 1 推到 2。
        var evaluationBody = await ReadJsonAsync(evaluationOutcome);
        Assert.Equal(1, evaluationBody.GetProperty("recurrenceCount").GetInt32());
        var caseService = _site.Services.GetRequiredService<AiDiagnosisCaseService>();
        var outcomes = caseService.ListOutcomes();
        var trainingOutcomeRow = outcomes.Single(x => x.CaseId == trainingId);
        var evaluationOutcomeRow = outcomes.Single(x => x.CaseId == evaluationId);
        Assert.Equal(1, trainingOutcomeRow.RecurrenceCount);
        Assert.Equal(1, evaluationOutcomeRow.RecurrenceCount);

        // 默认评估接口使用独立评测集，并给出设备类型/算法版本分维度统计与评测泄漏计数。
        var metrics = await admin.GetFromJsonAsync<JsonElement>("/api/diagnosis-cases/evaluation");
        var explicitMetrics = await admin.GetFromJsonAsync<JsonElement>("/api/diagnosis-cases/evaluation?split=evaluation");
        Assert.Equal("evaluation", Text(metrics, "split"));
        Assert.Equal(explicitMetrics.GetProperty("evaluatedCases").GetInt32(), metrics.GetProperty("evaluatedCases").GetInt32());
        Assert.True(metrics.GetProperty("evaluatedCases").GetInt32() >= 1);
        Assert.Equal(0, metrics.GetProperty("controlActionCount").GetInt32());
        Assert.Equal(0, metrics.GetProperty("evaluationLeakCount").GetInt32());
        Assert.Equal(65, metrics.GetProperty("top1Target").GetDouble());
        Assert.Equal(85, metrics.GetProperty("top3Target").GetDouble());
        Assert.Equal(100, metrics.GetProperty("sampleTarget").GetInt32());
        Assert.False(metrics.GetProperty("meetsSampleTarget").GetBoolean());
        Assert.True(metrics.GetProperty("traceabilityRate").GetDouble() >= 0);
        Assert.True(metrics.TryGetProperty("byDeviceType", out var byDeviceType) && byDeviceType.ValueKind == JsonValueKind.Object);
        var deviceTypeCases = byDeviceType.EnumerateObject().Sum(x => x.Value.GetProperty("cases").GetInt32());
        Assert.Equal(metrics.GetProperty("evaluatedCases").GetInt32(), deviceTypeCases);
        Assert.True(metrics.TryGetProperty("byEngineVersion", out var byEngineVersion) && byEngineVersion.ValueKind == JsonValueKind.Object);
        Assert.Equal(metrics.GetProperty("evaluatedCases").GetInt32(),
            byEngineVersion.GetProperty(AiDiagnosisCaseTargets.EngineVersion).GetProperty("cases").GetInt32());

        // 全文检索接口：FTS5 索引按回填方案/检查步骤检索，缺关键词返回 400。
        var search = await admin.GetFromJsonAsync<JsonElement>("/api/diagnosis-cases/search?q=" + Uri.EscapeDataString("冷却水"));
        Assert.Contains(search.EnumerateArray(), item => Text(item.GetProperty("case"), "id") == trainingId);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/diagnosis-cases/search?q=")).StatusCode);
        var badSplit = await admin.GetAsync("/api/diagnosis-cases/evaluation?split=bogus");
        Assert.Equal(HttpStatusCode.BadRequest, badSplit.StatusCode);
    }

    [Fact]
    public async Task EvaluationMeetsTargetsOnHundredEvaluationCases()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "scada-ai-eval-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var configFactory = _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
            var service = new AiDiagnosisCaseService(configFactory,
                Options.Create(new ScadaSettings { ConfigDbPath = Path.Combine(tempRoot, "scada.db") }));
            var report = SyntheticReport();
            var request = new AiFaultDiagnosisRequest("alarm", "合成评测");
            for (var i = 0; i < 100; i++)
            {
                var stored = await service.RecordAsync(report, request, "tester", CancellationToken.None);
                Assert.True(stored.CitationCheck.Passed, stored.CitationCheck.Violations.Count.ToString());
                // 70 例命中 Top1，30 例命中 Top2（Top3 内、非 Top1）。
                var outcome = await service.RecordOutcomeAsync(stored.Id, new AiDiagnosisOutcomeRequest(
                    i < 70 ? "ROOT-A" : "ROOT-B", i < 70 ? "冷却水不足" : "振动超标", "处理方案", 15, true, true,
                    AiDiagnosisCaseSplits.Evaluation), "tester", CancellationToken.None);
                Assert.Equal(i < 70 ? 1 : 2, outcome.MatchedRank);
            }

            var metrics = service.Evaluate(AiDiagnosisCaseSplits.Evaluation);
            Assert.Equal(100, metrics.EvaluatedCases);
            Assert.Equal(70, metrics.Top1Hits);
            Assert.Equal(100, metrics.Top3Hits);
            Assert.Equal(70, metrics.Top1Rate);
            Assert.Equal(100, metrics.Top3Rate);
            Assert.Equal(100, metrics.TraceabilityRate);
            Assert.Equal(0, metrics.CitationViolationCases);
            Assert.Equal("evaluation", metrics.Split);
            Assert.Equal(0, metrics.EvaluationLeakCount);
            Assert.True(metrics.MeetsSampleTarget);
            Assert.True(metrics.MeetsTop1Target);
            Assert.True(metrics.MeetsTop3Target);
            Assert.Equal(100, metrics.ByKind["alarm"].Cases);
            Assert.Equal(100, metrics.ByDeviceType!["unknown"].Cases);
            Assert.Equal(100, metrics.ByEngineVersion![AiDiagnosisCaseTargets.EngineVersion].Cases);
            // 缺省 split 就是独立评测集；training 不混入评测记录，只有显式 all 才汇总。
            var defaultMetrics = service.Evaluate();
            Assert.Equal("evaluation", defaultMetrics.Split);
            Assert.Equal(100, defaultMetrics.EvaluatedCases);
            Assert.Equal(0, service.Evaluate("training").EvaluatedCases);
            Assert.Equal(100, service.Evaluate("all").EvaluatedCases);
            Assert.Throws<ArgumentException>(() => service.Evaluate("bogus"));
            // 独立评测集的回填不进入复发次数统计：全部为 0（没有任何 training 回填）。
            var outcomes = service.ListOutcomes();
            Assert.Equal(100, outcomes.Count);
            Assert.All(outcomes, item => Assert.Equal(0, item.RecurrenceCount));

            // 独立评测集不进入历史相似案例检索。
            Assert.Empty(service.FindSimilar(report));
            Assert.True(File.Exists(Path.Combine(tempRoot, "ai-diagnosis", "index.db")));
        }
        finally
        {
            try { Directory.Delete(tempRoot, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public async Task StructuredFeaturesDriveSimilarRankingFullTextSearchAndIndexRebuild()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "scada-ai-features-" + Guid.NewGuid().ToString("N"));
        var rebuiltRoot = Path.Combine(Path.GetTempPath(), "scada-ai-rebuilt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        Directory.CreateDirectory(rebuiltRoot);
        try
        {
            var factory = _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
            await using (var cfg = await factory.CreateDbContextAsync())
            {
                if (!await cfg.Assets.AnyAsync(x => x.DeviceId == _site.DevA1 && x.Model == "PUMP-M100"))
                {
                    var now = ScadaTime.NowMs();
                    cfg.Assets.Add(new Asset
                    {
                        Code = "AST-DIAG-M100", Name = "A区通信差设备", Category = "离心泵", Model = "PUMP-M100",
                        AreaId = _site.AreaA, DeviceId = _site.DevA1, Enabled = true, CreatedTs = now, UpdatedTs = now, UpdatedBy = "test"
                    });
                    await cfg.SaveChangesAsync();
                }
            }

            var service = TempService(factory, tempRoot);
            var stored = await service.RecordAsync(
                FeatureReport("冷却水温度高导致跳机", "冷却水不足", "E-OVERHEAT", _site.DevA1, "清理冷却水过滤器"),
                new AiFaultDiagnosisRequest("alarm", "冷却水泵过热"), "tester", CancellationToken.None);
            Assert.NotNull(stored.Features);
            Assert.Contains("PUMP-M100", stored.Features!.DeviceModels);
            Assert.Contains("离心泵", stored.Features.DeviceTypes);
            Assert.Contains("E-OVERHEAT", stored.Features.FaultCodes);
            Assert.Contains("清理冷却水过滤器", stored.Features.ActionFeatures);
            var outcome = await service.RecordOutcomeAsync(stored.Id,
                new AiDiagnosisOutcomeRequest("E-OVERHEAT", "冷却水不足", "清理过滤器", 20, true, true), "tester", CancellationToken.None);
            Assert.Equal(1, outcome.RecurrenceCount);
            Assert.True(File.Exists(Path.Combine(tempRoot, "ai-diagnosis", "index.db")));

            // 故障码 + 设备型号匹配：查询文本与存储文本几乎无关，仍应命中并给出可解释的命中特征。
            var byCodeAndModel = FeatureReport("zzz 完全无关描述", "另一个不相干的说法", "E-OVERHEAT", _site.DevA1, "更换轴承");
            var hit = service.FindSimilar(byCodeAndModel).Single(x => x.CaseId == stored.Id);
            Assert.Contains("fault-code:E-OVERHEAT", hit.MatchedFeatures!);
            Assert.Contains("device-model:PUMP-M100", hit.MatchedFeatures!);
            Assert.Equal("PUMP-M100", hit.DeviceModel);
            Assert.True(hit.SimilarityScore >= 65);

            // 动作特征匹配：无文本/故障码/型号重合，仅检查动作相同也应命中（同时验证 FTS 零命中时的回退召回）。
            var byAction = FeatureReport("qqq 毫不相干", "风马牛不相及", "E-NONE", null, "清理冷却水过滤器");
            var actionHit = service.FindSimilar(byAction).Single(x => x.CaseId == stored.Id);
            Assert.Contains("action:清理冷却水过滤器", actionHit.MatchedFeatures!);
            Assert.True(actionHit.SimilarityScore >= 15);

            // SQLite FTS5 全文检索：按解决方案/检查动作检索命中，无关词为空。
            Assert.Contains(service.Search("清理过滤器"), x => x.Case.Id == stored.Id);
            Assert.Contains(service.Search("冷却水"), x => x.Case.Id == stored.Id);
            Assert.Empty(service.Search("完全不存在词汇zzz"));

            // 索引可从 JSON 文件重建：只复制 JSON 存档到新目录（不带 index.db），新实例重建索引后检索/评测一致。
            var sourceDiag = Path.Combine(tempRoot, "ai-diagnosis");
            var targetDiag = Path.Combine(rebuiltRoot, "ai-diagnosis");
            foreach (var sub in new[] { "cases", "outcomes", "verifications" })
            {
                if (Directory.Exists(Path.Combine(sourceDiag, sub))) CopyDirectory(Path.Combine(sourceDiag, sub), Path.Combine(targetDiag, sub));
            }
            var rebuilt = TempService(factory, rebuiltRoot);
            var rebuiltHit = rebuilt.FindSimilar(byAction).Single(x => x.CaseId == stored.Id);
            Assert.Contains("action:清理冷却水过滤器", rebuiltHit.MatchedFeatures!);
            Assert.Contains(rebuilt.Search("清理过滤器"), x => x.Case.Id == stored.Id);
            Assert.Equal(1, rebuilt.Evaluate("all").EvaluatedCases);
            var rebuiltView = rebuilt.Get(stored.Id);
            Assert.NotNull(rebuiltView);
            Assert.Equal("E-OVERHEAT", rebuiltView!.Outcome!.ActualRootCauseCode);
            Assert.NotNull(rebuiltView.Verification);
        }
        finally
        {
            try { Directory.Delete(tempRoot, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            try { Directory.Delete(rebuiltRoot, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public async Task EvaluationRecordsNeverEnterRecurrenceOrSimilarRetrieval()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "scada-ai-isolation-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var factory = _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
            var service = TempService(factory, tempRoot);
            var report = FeatureReport("隔离测试冷却水异常", "冷却水不足", "E-ISO", null, "检查冷却水阀门");
            var request = new AiFaultDiagnosisRequest("alarm", "隔离测试");
            async Task<AiDiagnosisOutcome> AddAsync(string split)
            {
                var stored = await service.RecordAsync(report, request, "tester", CancellationToken.None);
                return await service.RecordOutcomeAsync(stored.Id,
                    new AiDiagnosisOutcomeRequest("E-ISO", "冷却水不足", "检查冷却水阀门", 10, true, true, split), "tester", CancellationToken.None);
            }

            var t1 = await AddAsync(AiDiagnosisCaseSplits.Training);
            var t2 = await AddAsync(AiDiagnosisCaseSplits.Training);
            var e1 = await AddAsync(AiDiagnosisCaseSplits.Evaluation);
            var e2 = await AddAsync(AiDiagnosisCaseSplits.Evaluation);
            Assert.Equal(1, t1.RecurrenceCount);
            Assert.Equal(2, t2.RecurrenceCount);
            // 评测回填不增加复发次数：只反映 training 经验集当前计数（2），不含自身。
            Assert.Equal(2, e1.RecurrenceCount);
            Assert.Equal(2, e2.RecurrenceCount);

            var similar = service.FindSimilar(report);
            Assert.Equal(new[] { t1.CaseId, t2.CaseId }.OrderBy(x => x), similar.Select(x => x.CaseId).OrderBy(x => x));
            Assert.All(similar, x => Assert.Equal(2, x.RecurrenceCount));

            var outcomes = service.ListOutcomes();
            Assert.Equal(1, outcomes.Single(x => x.CaseId == t1.CaseId).RecurrenceCount);
            Assert.Equal(2, outcomes.Single(x => x.CaseId == t2.CaseId).RecurrenceCount);
            Assert.Equal(2, outcomes.Single(x => x.CaseId == e1.CaseId).RecurrenceCount);
            Assert.Equal(2, outcomes.Single(x => x.CaseId == e2.CaseId).RecurrenceCount);

            var metrics = service.Evaluate();
            Assert.Equal(AiDiagnosisCaseSplits.Evaluation, metrics.Split);
            Assert.Equal(2, metrics.EvaluatedCases);
            Assert.Equal(0, metrics.EvaluationLeakCount);
            Assert.Equal(2, service.Evaluate(AiDiagnosisCaseSplits.Training).EvaluatedCases);
            Assert.Equal(4, service.Evaluate(AiDiagnosisEvaluationSplits.All).EvaluatedCases);
            Assert.Throws<ArgumentException>(() => service.Evaluate("bogus"));
        }
        finally
        {
            try { Directory.Delete(tempRoot, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public async Task RepairOutcomeSchedulesAndAutomaticallyVerifiesEffectWithoutControlCalls()
    {
        var admin = await _site.ClientAsync("admin");
        var runtimeFactory = _site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
        int requestsBefore, commandsBefore;
        await using (var runtime = await runtimeFactory.CreateDbContextAsync())
        {
            requestsBefore = await runtime.ControlRequests.CountAsync();
            commandsBefore = await runtime.GatewayCommands.CountAsync();
        }

        var created = await admin.PostAsJsonAsync("/api/diagnosis-cases", new { kind = "device", deviceId = _site.DevA1 });
        var createdText = await created.Content.ReadAsStringAsync();
        Assert.True(created.StatusCode == HttpStatusCode.Created, $"记录设备诊断案例失败：{created.StatusCode} {createdText}");
        var stored = JsonDocument.Parse(createdText).RootElement.Clone();
        var id = Text(stored, "id");
        Assert.Contains(stored.GetProperty("report").GetProperty("findings").EnumerateArray(), f => Text(f, "code") == "worst_comm_device");

        // 未回填前没有验证记录，也不能立即验证。
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/diagnosis-cases/{id}/verification")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync($"/api/diagnosis-cases/{id}/verification/run", null)).StatusCode);

        var outcomeResponse = await admin.PostAsJsonAsync($"/api/diagnosis-cases/{id}/outcome", new
        {
            actualRootCauseCode = "COMM-MODULE", actualRootCause = "现场确认通信模块故障", solution = "更换通信模块",
            repairMinutes = 30, resolved = true, confirmed = true
        });
        var outcomeText = await outcomeResponse.Content.ReadAsStringAsync();
        Assert.True(outcomeResponse.StatusCode == HttpStatusCode.OK, $"回填失败：{outcomeResponse.StatusCode} {outcomeText}");
        var outcome = JsonDocument.Parse(outcomeText).RootElement.Clone();
        var recordedTs = outcome.GetProperty("recordedTs").GetInt64();

        // 回填即登记观察窗口（默认 30 分钟），到期后进入后台自动验证队列。
        var scheduled = await ReadJsonAsync(await admin.GetAsync($"/api/diagnosis-cases/{id}/verification"));
        Assert.Equal("scheduled", Text(scheduled, "status"));
        Assert.Equal(JsonValueKind.Null, scheduled.GetProperty("effective").ValueKind);
        Assert.Equal(recordedTs, scheduled.GetProperty("windowFrom").GetInt64());
        Assert.Equal(recordedTs + 30 * 60_000L, scheduled.GetProperty("windowTo").GetInt64());
        var caseService = _site.Services.GetRequiredService<AiDiagnosisCaseService>();
        Assert.Contains(id, caseService.ListDueRepairVerifications(recordedTs + 30 * 60_000L + 1));

        // 设备仍离线：验证重跑只读诊断判定“维修无效”，并列出仍存在的故障征兆。
        var firstRun = await admin.PostAsync($"/api/diagnosis-cases/{id}/verification/run", null);
        var firstText = await firstRun.Content.ReadAsStringAsync();
        Assert.True(firstRun.StatusCode == HttpStatusCode.OK, $"验证失败：{firstRun.StatusCode} {firstText}");
        var first = JsonDocument.Parse(firstText).RootElement.Clone();
        Assert.Equal("not-effective", Text(first, "status"));
        Assert.False(first.GetProperty("effective").GetBoolean());
        Assert.Contains("worst_comm_device", first.GetProperty("persistedSymptomCodes").EnumerateArray().Select(x => x.GetString()));

        // 模拟维修后设备恢复在线：重新验证应判定有效。
        var collector = _site.Collector;
        var statusIndex = collector.Statuses.FindIndex(x => x.DeviceId == _site.DevA1);
        Assert.True(statusIndex >= 0);
        var originalStatus = collector.Statuses[statusIndex];
        try
        {
            collector.Statuses[statusIndex] = originalStatus with
            {
                Online = true, Error = null, LastCycleMs = 1000, ReconnectAttempts = 0, CommFailures = 0,
                ErrorCause = DeviceErrorCause.None, ActualCycleMs = 1000, TimeoutCount = 0, ThrottleFactor = 1
            };
            var secondRun = await admin.PostAsync($"/api/diagnosis-cases/{id}/verification/run", null);
            var secondText = await secondRun.Content.ReadAsStringAsync();
            Assert.True(secondRun.StatusCode == HttpStatusCode.OK, $"验证失败：{secondRun.StatusCode} {secondText}");
            var second = JsonDocument.Parse(secondText).RootElement.Clone();
            Assert.Equal("effective", Text(second, "status"));
            Assert.True(second.GetProperty("effective").GetBoolean());
            Assert.Empty(second.GetProperty("persistedSymptomCodes").EnumerateArray());
        }
        finally { collector.Statuses[statusIndex] = originalStatus; }

        var detail = await ReadJsonAsync(await admin.GetAsync($"/api/diagnosis-cases/{id}"));
        Assert.Equal("effective", Text(detail.GetProperty("verification"), "status"));

        // 维修效果验证全程只读，不产生任何控制请求、网关命令或采集器写入。
        Assert.Equal(0, collector.WriteCalls);
        await using (var runtime = await runtimeFactory.CreateDbContextAsync())
        {
            Assert.Equal(requestsBefore, await runtime.ControlRequests.CountAsync());
            Assert.Equal(commandsBefore, await runtime.GatewayCommands.CountAsync());
        }
    }

    [Fact]
    public void CitationValidatorFlagsMissingReferencesUntraceableEvidenceAndUnknownTags()
    {
        static AiFaultDiagnosisReport Build(
            IReadOnlyList<AiFaultDiagnosisEvidence> evidence,
            IReadOnlyList<AiFaultDiagnosisFinding>? findings = null,
            IReadOnlyList<AiFaultDiagnosisCause>? causes = null) => new(
            "alarm", "报警分析", "q", "answered", true, "s", 0, new AiDiagnosisTimeRange(0, 1), [],
            findings ?? [], evidence, causes ?? [], [], [], [], [], [], [], [], []);

        var validEvidence = new AiFaultDiagnosisEvidence("E1", "库存 3 条", "count", 3, "条", "AlarmEvent", "1", 10, "/alarms?focus=1", "/api/alarms");
        var valid = Build([validEvidence],
            [new AiFaultDiagnosisFinding("f", "warning", "t", "d", ["E1"])],
            [new AiFaultDiagnosisCause(1, "冷却水不足", "basis", "high", ["E1"])]);
        Assert.True(AiDiagnosisCitationValidator.Validate(valid, new HashSet<int> { 1 }).Passed);

        var missing = Build([validEvidence], [new AiFaultDiagnosisFinding("f", "warning", "t", "d", ["E9"])]);
        var missingCheck = AiDiagnosisCitationValidator.Validate(missing);
        Assert.False(missingCheck.Passed);
        Assert.Contains(missingCheck.Violations, v => v.Code == AiDiagnosisCitationValidator.MissingEvidence && v.EvidenceId == "E9");

        var causeWithoutEvidence = Build([validEvidence], causes: [new AiFaultDiagnosisCause(1, "凭空原因", "basis", "low", [])]);
        Assert.Contains(AiDiagnosisCitationValidator.Validate(causeWithoutEvidence).Violations, v => v.Code == AiDiagnosisCitationValidator.CauseWithoutEvidence);

        var untraceable = Build([new AiFaultDiagnosisEvidence("E1", "无来源数字", "count", 3, "条", null, null, 10)]);
        Assert.Contains(AiDiagnosisCitationValidator.Validate(untraceable).Violations, v => v.Code == AiDiagnosisCitationValidator.UntraceableEvidence);

        var incompleteRef = Build([new AiFaultDiagnosisEvidence("E1", "有记录ID缺类型", "count", 3, "条", null, "7", 10, "/alarms")]);
        Assert.Contains(AiDiagnosisCitationValidator.Validate(incompleteRef).Violations, v => v.Code == AiDiagnosisCitationValidator.IncompleteRecordRef);

        var tagEvidence = Build([new AiFaultDiagnosisEvidence("E1", "测点值", "v", 1, null, "tag", "999", 10, "/tags")]);
        var check = AiDiagnosisCitationValidator.Validate(tagEvidence, new HashSet<int> { 1 });
        Assert.Contains(check.Violations, v => v.Code == AiDiagnosisCitationValidator.UnknownTag);
    }

    private static AiFaultDiagnosisReport SyntheticReport()
    {
        var evidence = new AiFaultDiagnosisEvidence("E1", "窗口内报警 3 条", "alarm_count", 3, "条", "AlarmEvent", "1", 10, "/alarms?focus=1", "/api/alarms");
        return new AiFaultDiagnosisReport(
            "alarm", "报警分析", "合成评测", "answered", true, "冷却水不足与振动超标", 10, new AiDiagnosisTimeRange(0, 10), [],
            [new AiFaultDiagnosisFinding("f", "warning", "报警", "d", ["E1"])],
            [evidence],
            [
                new AiFaultDiagnosisCause(1, "冷却水不足", "basis", "high", ["E1"]),
                new AiFaultDiagnosisCause(2, "振动超标", "basis", "medium", ["E1"])
            ],
            [], [], [], [], [], [], [], []);
    }

    private static AiDiagnosisCaseService TempService(IDbContextFactory<ConfigDbContext> factory, string root) =>
        new(factory, Options.Create(new ScadaSettings { ConfigDbPath = Path.Combine(root, "scada.db") }),
            aiOptions: Options.Create(new AiOptions()));

    private static AiFaultDiagnosisReport FeatureReport(string summary, string cause, string? code, int? deviceId, string checkAction)
    {
        var evidence = new AiFaultDiagnosisEvidence("E1", "窗口内报警 3 条", "alarm_count", 3, "条", "AlarmEvent", "1", 10, "/alarms?focus=1", "/api/alarms");
        return new AiFaultDiagnosisReport(
            Diagnosis: "alarm", Title: "报警分析", Question: "结构化检索", Verdict: "answered", CanDetermine: true,
            Summary: summary, DataAsOf: 10, TimeRange: new AiDiagnosisTimeRange(0, 10), SectionOrder: [],
            Findings: [new AiFaultDiagnosisFinding("f", "warning", "报警", "d", ["E1"])],
            Evidence: [evidence],
            PossibleCauses: [new AiFaultDiagnosisCause(1, cause, "basis", "high", ["E1"], Code: code)],
            Confirmations: [],
            CheckSteps: [new AiFaultDiagnosisCheckStep(1, checkAction, "purpose", ["E1"], null)],
            DataSources: [], Gaps: [],
            Devices: deviceId is int id ? [new AiDiagnosisDevice(id, "A区通信差设备", null, null, "alarm-source")] : [],
            VerifiedSequence: [], RawRecords: [], Links: []);
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.GetFiles(source)) File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true);
        foreach (var dir in Directory.GetDirectories(source)) CopyDirectory(dir, Path.Combine(target, Path.GetFileName(dir)));
    }
}
