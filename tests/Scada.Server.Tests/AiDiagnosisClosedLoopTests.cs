using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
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
        Assert.True(matched.GetProperty("recurrenceCount").GetInt32() >= 1);
        Assert.Contains("冷却水", Text(matched, "solution"));

        var metrics = await admin.GetFromJsonAsync<JsonElement>("/api/diagnosis-cases/evaluation?split=evaluation");
        Assert.True(metrics.GetProperty("evaluatedCases").GetInt32() >= 1);
        Assert.Equal(0, metrics.GetProperty("controlActionCount").GetInt32());
        Assert.Equal(65, metrics.GetProperty("top1Target").GetDouble());
        Assert.Equal(85, metrics.GetProperty("top3Target").GetDouble());
        Assert.Equal(100, metrics.GetProperty("sampleTarget").GetInt32());
        Assert.False(metrics.GetProperty("meetsSampleTarget").GetBoolean());
        Assert.True(metrics.GetProperty("traceabilityRate").GetDouble() >= 0);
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
            Assert.True(metrics.MeetsSampleTarget);
            Assert.True(metrics.MeetsTop1Target);
            Assert.True(metrics.MeetsTop3Target);
            Assert.Equal(100, metrics.ByKind["alarm"].Cases);
            var outcomes = service.ListOutcomes().Where(x => x.ActualRootCauseCode == "ROOT-A").ToList();
            Assert.Equal(70, outcomes.Max(item => item.RecurrenceCount));

            // 独立评测集不进入历史相似案例检索。
            Assert.Empty(service.FindSimilar(report));
        }
        finally
        {
            try { Directory.Delete(tempRoot, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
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
}
