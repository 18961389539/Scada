using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Data;
using Scada.Server.Commissioning;

namespace Scada.Server.Tests;

public sealed class CommissioningSite : AuthorizationTests.Site { }

/// <summary>
/// 设备自动调试助手：导入清单 → 生成检查任务 → 只读采样计数 → 八类分析 → 人工确认 → 问题整改复验 → 报告导出与 FAT/SAT 关联。
/// </summary>
public sealed class CommissioningTests(CommissioningSite site) : IClassFixture<CommissioningSite>
{
    private readonly CommissioningSite _site = site;

    private CommissioningService Service => _site.Services.GetRequiredService<CommissioningService>();

    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private static string Unique(string prefix) => prefix + "_" + Guid.NewGuid().ToString("N")[..6];

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"Expected {(int)expected} but got {(int)response.StatusCode}: {body}");
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.Clone();
    }

    private static async Task<JsonElement> WaitForAsync(Func<Task<JsonElement>> fetch, Func<JsonElement, bool> predicate, int timeoutMs = 8000)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            var value = await fetch();
            if (predicate(value) || sw.ElapsedMilliseconds > timeoutMs) return value;
            await Task.Delay(100);
        }
    }

    private async Task<int> NewTagAsync(HttpClient admin, string prefix)
    {
        var response = await admin.PostAsJsonAsync("/api/tags", _site.TagBody(_site.DeviceA, Unique(prefix)));
        return (await ReadJsonAsync(response, HttpStatusCode.Created)).GetProperty("id").GetInt32();
    }

    private async Task<string> NewSessionAsync(HttpClient client, string name)
    {
        var session = await ReadJsonAsync(await client.PostAsJsonAsync("/api/commissioning/sessions", new { name }));
        var id = session.GetProperty("id").GetString()!;
        Assert.StartsWith("CM-", id);
        Assert.Equal("draft", session.GetProperty("status").GetString());
        Assert.True(session.GetProperty("readOnlyCollection").GetBoolean());
        return id;
    }

    private static string Csv(params string[] lines) => string.Join("\n", lines) + "\n";

    // ---------------------------------------------------------------------
    // 验收目标：1000 个 IO 点位 → 检查清单；有效变化计数；未验证点位标记；问题清单
    // ---------------------------------------------------------------------

    [Fact]
    public async Task ImportThousandIoPointsGeneratesChecklistAndCountsOnlyValidChanges()
    {
        var admin = await _site.ClientAsync("admin");
        var tagName = Unique("调试启动按钮");
        var tagResponse = await admin.PostAsJsonAsync("/api/tags", _site.TagBody(_site.DeviceA, tagName));
        var tagId = (await ReadJsonAsync(tagResponse, HttpStatusCode.Created)).GetProperty("id").GetInt32();
        var sessionId = await NewSessionAsync(admin, "整线调试-1000IO");

        var csv = new StringBuilder(Csv("点位编号,名称,方向,地址,设备,工站,测点名称,单位,预期"));
        for (var i = 1; i <= 1000; i++)
        {
            var code = $"IO{i:0000}";
            // 只有第 1 个点位绑定到真实测点，其余 999 个点位未绑定 → 必须被标记为未绑定/未验证并生成问题。
            csv.Append(CultureInfo.InvariantCulture, $"{code},点位{i},{(i % 2 == 1 ? "DI" : "DO")},I0.{i},设备A,工站1,{(i == 1 ? tagName : "")},,-").Append('\n');
        }

        var imported = await ReadJsonAsync(await admin.PostAsJsonAsync($"/api/commissioning/sessions/{sessionId}/imports",
            new { kind = "io", fileName = "io-1000.csv", text = csv.ToString() }));
        var batch = imported.GetProperty("batch");
        Assert.Equal(1000, batch.GetProperty("rowCount").GetInt32());
        Assert.Equal(1000, batch.GetProperty("acceptedCount").GetInt32());
        Assert.Equal(0, batch.GetProperty("rejectedCount").GetInt32());
        Assert.Equal(64, batch.GetProperty("sha256").GetString()!.Length);
        Assert.Equal(1000, imported.GetProperty("pointsTotal").GetInt32());
        Assert.Equal(1, imported.GetProperty("pointsMapped").GetInt32());
        Assert.Equal(999, imported.GetProperty("pointsUnmapped").GetInt32());
        Assert.Equal(0, imported.GetProperty("stationsTotal").GetInt32()); // 未导入节拍要求前不生成工站节拍条目
        Assert.True(imported.GetProperty("tasksGenerated").GetInt32() >= 1000);
        Assert.True(imported.GetProperty("issuesTotal").GetInt32() >= 999);

        var detail = await ReadJsonAsync(await admin.GetAsync($"/api/commissioning/sessions/{sessionId}"));
        var tasks = detail.GetProperty("tasks").EnumerateArray().ToList();
        Assert.Equal(1000, tasks.Count(t => t.GetProperty("category").GetString() == "io"));
        var points = detail.GetProperty("points").EnumerateArray().ToList();
        Assert.Equal(1000, points.Count);
        Assert.All(tasks, t => Assert.True(t.GetProperty("readOnly").GetBoolean()));
        Assert.Equal(999, points.Count(p => p.GetProperty("verification").GetString() == "unmapped"));
        Assert.Equal(1, points.Count(p => p.GetProperty("verification").GetString() == "unverified"));
        var issues = detail.GetProperty("issues").EnumerateArray().ToList();
        Assert.Equal(999, issues.Count(i => i.GetProperty("code").GetString() == "io.unmapped" && i.GetProperty("status").GetString() == "open"));
        Assert.All(issues, i => Assert.StartsWith("CI-", i.GetProperty("id").GetString()));
        Assert.Contains(detail.GetProperty("tasks").EnumerateArray(),
            t => t.GetProperty("key").GetString() == "io:IO0001" && t.GetProperty("status").GetString() == "pending");
        Assert.Contains(detail.GetProperty("tasks").EnumerateArray(),
            t => t.GetProperty("key").GetString() == "io:IO0002" && t.GetProperty("status").GetString() == "blocked");

        // 开始只读监测：通过真实实时总线推送样本，验证有效变化计数规则。
        var started = await ReadJsonAsync(await admin.PostAsync($"/api/commissioning/sessions/{sessionId}/monitor/start", null));
        Assert.Equal("monitoring", started.GetProperty("status").GetString());
        Assert.True(started.GetProperty("readOnlyCollection").GetBoolean());

        var bus = _site.Services.GetRequiredService<IRealtimeBus>();
        var baseTs = Now;
        bus.Publish(new TagValue(tagId, 0, TagQuality.Good, baseTs + 1));                  // 基线
        bus.Publish(new TagValue(tagId, 1, TagQuality.Good, baseTs + 2));                  // 上升沿 1
        bus.Publish(new TagValue(tagId, 1, TagQuality.Good, baseTs + 3));                  // 重复值，不计
        bus.Publish(new TagValue(tagId, 0, TagQuality.Good, baseTs + 4));                  // 下降沿 2
        bus.Publish(new TagValue(tagId, 1, TagQuality.Good, baseTs + 5));                  // 上升沿 3
        bus.Publish(new TagValue(tagId, 0, TagQuality.Good, baseTs + 6, Simulated: true)); // 仿真值不计
        bus.Publish(new TagValue(tagId, 0, TagQuality.Bad, baseTs + 7));                   // 坏质量不计
        bus.Publish(new TagValue(tagId, 0, TagQuality.Good, baseTs - 5000));               // 乱序旧样本不计

        async Task<JsonElement> FetchDetail() => await ReadJsonAsync(await admin.GetAsync($"/api/commissioning/sessions/{sessionId}"));
        var after = await WaitForAsync(FetchDetail, d =>
        {
            var p = d.GetProperty("points").EnumerateArray().FirstOrDefault(x => x.GetProperty("key").GetString() == "IO0001");
            if (p.ValueKind != JsonValueKind.Object) return false;
            return p.GetProperty("validChangeCount").GetInt32() == 3
                && p.GetProperty("outOfOrderSamples").GetInt32() == 1
                && p.GetProperty("badQualitySamples").GetInt32() == 1
                && p.GetProperty("simulatedSamples").GetInt32() == 1
                && p.GetProperty("totalSamples").GetInt32() == 8;
        });
        var point = after.GetProperty("points").EnumerateArray().First(x => x.GetProperty("key").GetString() == "IO0001");
        Assert.Equal(3, point.GetProperty("validChangeCount").GetInt32());
        Assert.Equal(2, point.GetProperty("risingCount").GetInt32());
        Assert.Equal(1, point.GetProperty("fallingCount").GetInt32());
        Assert.Equal(8, point.GetProperty("totalSamples").GetInt32());
        Assert.Equal(1, point.GetProperty("simulatedSamples").GetInt32());
        Assert.Equal(1, point.GetProperty("badQualitySamples").GetInt32());
        Assert.Equal(0, point.GetProperty("abnormalSamples").GetInt32());
        Assert.Equal(1, point.GetProperty("outOfOrderSamples").GetInt32());

        var evaluated = await ReadJsonAsync(await admin.PostAsync($"/api/commissioning/sessions/{sessionId}/evaluate", null));
        Assert.Equal(1, evaluated.GetProperty("pointsVerified").GetInt32());
        Assert.Equal(0, evaluated.GetProperty("pointsUnverified").GetInt32());
        Assert.Equal(999, evaluated.GetProperty("pointsUnmapped").GetInt32());
        Assert.Equal(1000, evaluated.GetProperty("pointsTotal").GetInt32());
        Assert.True(evaluated.GetProperty("tasksPassed").GetInt32() >= 1);
        var finalDetail = await FetchDetail();
        var ioTask = finalDetail.GetProperty("tasks").EnumerateArray().First(t => t.GetProperty("key").GetString() == "io:IO0001");
        Assert.Equal("passed", ioTask.GetProperty("status").GetString());
        Assert.True(ioTask.GetProperty("metrics").GetProperty("validChangeCount").GetDouble() == 3);

        // 再注入异常值（NaN）样本：该点位任务转为失败并生成问题，但已记录的有效变化仍使其保持“已验证”。
        bus.Publish(new TagValue(tagId, double.NaN, TagQuality.Good, baseTs + 8));
        await WaitForAsync(FetchDetail, d => d.GetProperty("points").EnumerateArray().First(x => x.GetProperty("key").GetString() == "IO0001").GetProperty("abnormalSamples").GetInt32() == 1);
        var evaluated2 = await ReadJsonAsync(await admin.PostAsync($"/api/commissioning/sessions/{sessionId}/evaluate", null));
        Assert.Equal(1, evaluated2.GetProperty("pointsVerified").GetInt32());
        Assert.True(evaluated2.GetProperty("tasksFailed").GetInt32() >= 1);
        var afterAbnormal = await FetchDetail();
        var failedTask = afterAbnormal.GetProperty("tasks").EnumerateArray().First(t => t.GetProperty("key").GetString() == "io:IO0001");
        Assert.Equal("failed", failedTask.GetProperty("status").GetString());
        Assert.Contains(failedTask.GetProperty("findings").EnumerateArray(), f => f.GetProperty("code").GetString() == "io.signal-abnormal" && f.GetProperty("severity").GetString() == "error");
        Assert.Contains(afterAbnormal.GetProperty("issues").EnumerateArray(), i => i.GetProperty("code").GetString() == "io.signal-abnormal" && i.GetProperty("taskKey").GetString() == "io:IO0001" && i.GetProperty("status").GetString() == "open");

        var stopped = await ReadJsonAsync(await admin.PostAsync($"/api/commissioning/sessions/{sessionId}/monitor/stop", null));
        Assert.Equal("stopped", stopped.GetProperty("status").GetString());
    }

    // ---------------------------------------------------------------------
    // 验收目标：问题整改 → 重新验证（重置观察窗口 → 等待新证据 → 复验通过 → 关闭）
    // ---------------------------------------------------------------------

    [Fact]
    public async Task RectifiedIssueCanBeReverifiedAndClosed()
    {
        var admin = await _site.ClientAsync("admin");
        var startTag = await NewTagAsync(admin, "启动");
        var stopTag = await NewTagAsync(admin, "停止");
        var service = Service;

        var session = await service.CreateSessionAsync(new CommissioningSessionCreateRequest { Name = "复验流程" }, "admin", CancellationToken.None);
        var io = Csv(
            "点位编号,名称,方向,地址,工站,测点名称",
            $"IO-1,启动按钮,DI,I0.0,工站1,{await TagNameAsync(admin, startTag)}",
            "IO-2,停止按钮,DI,I0.1,工站1,");
        var imported = await service.ImportAsync(session.Id, new CommissioningImportRequest { Kind = "io", FileName = "io.csv", Text = io }, "admin", CancellationToken.None);
        Assert.Equal(1, imported.PointsMapped);
        Assert.Equal(1, imported.PointsUnmapped);

        var detail = await service.GetDetailAsync(session.Id, CancellationToken.None);
        var issue = Assert.Single(detail.Issues, i => i.Code == "io.unmapped");
        Assert.Equal("io:IO-2", issue.TaskKey);
        Assert.Equal(CommissioningIssueStatus.Open, issue.Status);
        var originalIssueId = issue.Id;

        // 1) 未整改直接复验 → 复验不通过并自动重开。
        var rectified = await service.RectifyIssueAsync(session.Id, issue.Id, "准备重新绑定测点", "admin", CancellationToken.None);
        Assert.Equal(CommissioningIssueStatus.Rectified, rectified.Status);
        Assert.Equal("admin", rectified.RectifiedBy);
        var failed = await service.VerifyIssueAsync(session.Id, issue.Id, new CommissioningIssueVerifyRequest { Note = "未修复直接复验", ResetObservation = true }, "admin", CancellationToken.None);
        Assert.Equal(CommissioningIssueStatus.Reopened, failed.Status);
        Assert.Equal(1, failed.RecheckAttempts);
        Assert.Equal("failed", failed.Verifications[^1].Result);
        Assert.Equal(originalIssueId, failed.Id);

        // 2) 重新整改并绑定测点 → 开启只读监测 → 复验（重置观察窗口，等待新证据）。
        await service.RectifyIssueAsync(session.Id, issue.Id, "已绑定停止按钮测点", "admin", CancellationToken.None);
        await service.RemapPointAsync(session.Id, "IO-2", stopTag, "admin", CancellationToken.None);
        var started = await service.StartMonitoringAsync(session.Id, "admin", CancellationToken.None);
        Assert.Equal("monitoring", started.Status);
        try
        {
            var pending = await service.VerifyIssueAsync(session.Id, issue.Id, new CommissioningIssueVerifyRequest { Note = "重置窗口等待新证据", ResetObservation = true }, "admin", CancellationToken.None);
            Assert.Equal(CommissioningIssueStatus.Rectified, pending.Status);
            Assert.Equal(2, pending.RecheckAttempts);
            Assert.Equal("pending", pending.Verifications[^1].Result);
            Assert.Equal(0, pending.Verifications[^1].RemainingFindings);

            // 3) 新证据：绑定测点出现有效变化 → 再次复验通过。
            var bus = _site.Services.GetRequiredService<IRealtimeBus>();
            var ts = Now;
            bus.Publish(new TagValue(stopTag, 0, TagQuality.Good, ts + 5));
            bus.Publish(new TagValue(stopTag, 1, TagQuality.Good, ts + 15));
            var sw = Stopwatch.StartNew();
            while ((await service.GetDetailAsync(session.Id, CancellationToken.None)).Points.First(p => p.Key == "IO-2").ValidChangeCount < 1 && sw.ElapsedMilliseconds < 8000)
                await Task.Delay(100);
            Assert.True((await service.GetDetailAsync(session.Id, CancellationToken.None)).Points.First(p => p.Key == "IO-2").ValidChangeCount >= 1, "实时总线样本未在超时内计入有效变化");
            await service.EvaluateNowAsync(session.Id, CancellationToken.None);
            var verified = await service.VerifyIssueAsync(session.Id, issue.Id, new CommissioningIssueVerifyRequest { Note = "观察窗口内已出现有效变化", ResetObservation = false }, "admin", CancellationToken.None);
            Assert.Equal(CommissioningIssueStatus.Verified, verified.Status);
            Assert.Equal(3, verified.RecheckAttempts);
            Assert.Equal("passed", verified.Verifications[^1].Result);
            Assert.Equal("admin", verified.VerifiedBy);
            Assert.True(verified.VerifiedTs is > 0);
            Assert.Equal(3, verified.Verifications.Count);

            var closed = await service.CloseIssueAsync(session.Id, issue.Id, "现场确认合格", "admin", CancellationToken.None);
            Assert.Equal(CommissioningIssueStatus.Closed, closed.Status);
            Assert.True(closed.ClosedTs is > 0);
            Assert.True(closed.ReopenedTs is > 0);
        }
        finally
        {
            await service.StopMonitoringAsync(session.Id, "admin", CancellationToken.None);
        }

        // 人工确认：对未验证点位任务人工 pass → 点位标记为人工已确认；clear 可撤销。
        var summary = await service.ConfirmTaskAsync(session.Id, "io:IO-1", new CommissioningTaskConfirmRequest { Result = "pass", Note = "现场手动按压已确认" }, "admin", CancellationToken.None);
        Assert.Equal(1, summary.PointsManuallyConfirmed);
        var afterManual = await service.GetDetailAsync(session.Id, CancellationToken.None);
        var p1 = afterManual.Tasks.First(t => t.Key == "io:IO-1");
        Assert.Equal("passed", p1.Status);
        Assert.Equal("admin", p1.Manual!.By);
        Assert.Equal(CommissioningPointVerification.ManuallyConfirmed, afterManual.Points.First(p => p.Key == "IO-1").Verification);
        var cleared = await service.ConfirmTaskAsync(session.Id, "io:IO-1", new CommissioningTaskConfirmRequest { Result = "clear" }, "admin", CancellationToken.None);
        Assert.Equal(0, cleared.PointsManuallyConfirmed);
    }

    private static async Task<string> TagNameAsync(HttpClient admin, int tagId)
    {
        var tag = await ReadJsonAsync(await admin.GetAsync($"/api/tags/{tagId}"));
        return tag.GetProperty("name").GetString()!;
    }

    // ---------------------------------------------------------------------
    // 八类检查纯分析器：IO / 气缸 / 伺服 / 机器人 / 真空 / 工序 / 节拍 / 报警 + 问题同步
    // ---------------------------------------------------------------------

    [Fact]
    public void EvaluatorCoversEightCategoriesFindingsAndIssueSync()
    {
        const long t0 = 1_700_000_000_000;
        var doc = new CommissioningSessionDocument
        {
            Id = "CM-pure", Name = "八类检查", Status = "monitoring", MonitoringStartedTs = t0, ReadOnlyCollection = true
        };
        CommissioningPointRecord Point(string key, int? tagId, string direction = "DI", string signalType = "bool") => new()
        {
            Key = key, Code = key, Name = "点位" + key, Source = "io", Direction = direction, SignalType = signalType,
            TagId = tagId, MappingStatus = tagId is null ? "unmapped" : "mapped", Station = "工站1"
        };
        var p1 = Point("P1", 1001);
        var p2 = Point("P2", 1002);
        var p3 = Point("P3", 1003);
        var p4 = Point("P4", 1002); // 与 P2 重复绑定同一测点
        var p5 = Point("P5", 1005);
        var p6 = Point("P6", 1006, "AI", "analog");
        var p7 = Point("P7", null);
        doc.Points = [p1, p2, p3, p4, p5, p6, p7];

        CommissioningActionRecord Action(string key, string kind, string station, int order) => new()
        {
            Key = key, Code = key, Name = key + "动作", Kind = kind, Station = station, Order = order,
            TimeoutMs = 1000
        };
        var c1 = Action("C1", CommissioningActionKinds.Cylinder, "ST1", 1); c1.StartTagId = 2001; c1.DoneTagId = 2002; c1.TaktMs = 300;
        var c2 = Action("C2", CommissioningActionKinds.Cylinder, "ST1", 2); c2.StartTagId = 2011; c2.DoneTagId = 2012;
        var c3 = Action("C3", CommissioningActionKinds.Cylinder, "ST1", 3); c3.StartTagId = 2021; c3.DoneTagId = 2022;
        var c4 = Action("C4", CommissioningActionKinds.Cylinder, "ST4", 1); c4.StartTagId = 2031; c4.DoneTagId = 2032;
        var s1 = Action("S1", CommissioningActionKinds.Servo, "ST2", 1); s1.StartTagId = 3001; s1.TargetTagId = 3002; s1.ActualTagId = 3003; s1.Tolerance = 1.0; s1.TargetValue = 100; s1.TimeoutMs = 500;
        var r1 = Action("R1", CommissioningActionKinds.Robot, "ST2", 2); r1.StartTagId = 4001; r1.BusyTagId = 4002; r1.DoneTagId = 4003; r1.FaultTagId = 4004; r1.TimeoutMs = 10_000;
        var r2 = Action("R2", CommissioningActionKinds.Robot, "ST5", 1); r2.StartTagId = 4101; r2.BusyTagId = 4102; r2.DoneTagId = 4103; r2.TimeoutMs = 10_000;
        var v1 = Action("V1", CommissioningActionKinds.Vacuum, "ST3", 1); v1.StartTagId = 5001; v1.PressureTagId = 5002; v1.PressureMax = 30; v1.PressureMin = 5; v1.StabilityBand = 3; v1.EstablishMs = 3000; v1.TimeoutMs = 3000;
        var v2 = Action("V2", CommissioningActionKinds.Vacuum, "ST3", 0); v2.StartTagId = 5101; v2.PressureTagId = 5102; v2.PressureMax = 30; v2.StabilityBand = 2; v2.EstablishMs = 3000; v2.TimeoutMs = 3000;
        doc.Actions = [c1, c2, c3, c4, s1, r1, r2, v1, v2];
        doc.Stations =
        [
            new CommissioningStationRecord { Name = "ST1", TaktTargetMs = 2000, MaxWaitMs = 500 },
            new CommissioningStationRecord { Name = "ST2", TaktTargetMs = 1500 },
            new CommissioningStationRecord { Name = "ST3", TaktTargetMs = 1200 }
        ];
        doc.Tasks = CommissioningTaskBuilder.Build(doc);

        // 生成的检查任务覆盖除报警外的 7 大类；报警任务在评估时按绑定测点的报警规则补齐。
        var keys = doc.Tasks.Select(t => t.Key).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("io:P1", keys);
        Assert.Contains("cylinder:inposition:C1", keys);
        Assert.Contains("cylinder:duration:C1", keys);
        Assert.Contains("cylinder:order:ST1", keys);
        Assert.Contains("servo:position:S1", keys);
        Assert.Contains("robot:handshake:R1", keys);
        Assert.Contains("vacuum:establish:V1", keys);
        Assert.Contains("vacuum:stability:V1", keys);
        Assert.Contains("sequence:ST1", keys);
        Assert.Contains("sequence:ST2", keys);
        Assert.Contains("takt:station:ST1", keys);
        Assert.Contains("takt:bottleneck", keys);
        Assert.DoesNotContain("cylinder:order:ST4", keys);
        Assert.DoesNotContain("sequence:ST5", keys);
        Assert.Equal(7, doc.Tasks.Select(t => t.Category).Distinct().Count());

        void Signal(CommissioningActionRecord a, ActionSignalRole role, int tagId, double value, long ts) =>
            CommissioningObservation.ObserveActionSignal(doc, a, role, new TagValue(tagId, value, TagQuality.Good, ts));
        void Analog(CommissioningPointRecord p, double value, long ts) =>
            CommissioningObservation.ObservePoint(p, new TagValue(p.TagId!.Value, value, TagQuality.Good, ts));

        // ---- 时间线（全部为只读采样样本）----
        // 点位：P1 有效变化 2 次；P5 坏质量；P6 异常值；P2/P3/P4 无采样。
        Analog(p1, 0, t0 + 1000); Analog(p1, 1, t0 + 1100); Analog(p1, 0, t0 + 1200);
        for (var i = 0; i < 3; i++) CommissioningObservation.ObservePoint(p5, new TagValue(1005, 0, TagQuality.Bad, t0 + 1000 + i));
        Analog(p6, 1.0, t0 + 1000);
        CommissioningObservation.ObservePoint(p6, new TagValue(1006, double.NaN, TagQuality.Good, t0 + 1050));

        // 动作信号按时间先后依次送入（与实时总线按样本时间到达一致）。
        // t0+100：全部动作信号建立基线（首个样本只作基线，不算变化）。
        Signal(c1, ActionSignalRole.Start, 2001, 0, t0 + 100); Signal(c1, ActionSignalRole.Done, 2002, 0, t0 + 100);
        Signal(c2, ActionSignalRole.Start, 2011, 0, t0 + 100); Signal(c2, ActionSignalRole.Done, 2012, 0, t0 + 100);
        Signal(c3, ActionSignalRole.Start, 2021, 0, t0 + 100); Signal(c3, ActionSignalRole.Done, 2022, 0, t0 + 100);
        Signal(c4, ActionSignalRole.Start, 2031, 0, t0 + 100); Signal(c4, ActionSignalRole.Done, 2032, 0, t0 + 100);
        Signal(s1, ActionSignalRole.Start, 3001, 0, t0 + 100); Signal(s1, ActionSignalRole.Target, 3002, 0, t0 + 100); Signal(s1, ActionSignalRole.Actual, 3003, 0, t0 + 100);
        Signal(r1, ActionSignalRole.Start, 4001, 0, t0 + 100); Signal(r1, ActionSignalRole.Busy, 4002, 0, t0 + 100);
        Signal(r1, ActionSignalRole.Done, 4003, 0, t0 + 100); Signal(r1, ActionSignalRole.Fault, 4004, 0, t0 + 100);
        Signal(r2, ActionSignalRole.Start, 4101, 0, t0 + 100); Signal(r2, ActionSignalRole.Busy, 4102, 0, t0 + 100); Signal(r2, ActionSignalRole.Done, 4103, 0, t0 + 100);
        Signal(v1, ActionSignalRole.Start, 5001, 0, t0 + 100); Signal(v1, ActionSignalRole.Pressure, 5002, 101, t0 + 100);
        Signal(v2, ActionSignalRole.Start, 5101, 0, t0 + 100); Signal(v2, ActionSignalRole.Pressure, 5102, 101, t0 + 100);

        // t0+450~800：伺服 S1 目标 100 → 启动 → 300ms 后进入容差（到位偏差 200ms）→ 空闲漂移 50。
        Signal(s1, ActionSignalRole.Target, 3002, 100, t0 + 450);
        Signal(s1, ActionSignalRole.Start, 3001, 1, t0 + 500);
        Signal(s1, ActionSignalRole.Actual, 3003, 100.4, t0 + 700);
        Signal(s1, ActionSignalRole.Actual, 3003, 50, t0 + 800);

        // t0+1000：气缸 C1 与 C4 启动，真空 V1 启动。
        Signal(c1, ActionSignalRole.Start, 2001, 1, t0 + 1000);
        Signal(c4, ActionSignalRole.Start, 2031, 1, t0 + 1000);
        Signal(v1, ActionSignalRole.Start, 5001, 1, t0 + 1000);

        // t0+1200：机器人 R2 启动；t0+1400：气缸 C1 到位（耗时 400ms）。
        Signal(r2, ActionSignalRole.Start, 4101, 1, t0 + 1200);
        Signal(c1, ActionSignalRole.Done, 2002, 1, t0 + 1400);

        // t0+1500：C1 缩回启动；机器人 R1 启动；V1 压力抽到 60（尚未达到 -30 阈值）。
        Signal(c1, ActionSignalRole.Start, 2001, 0, t0 + 1500);
        Signal(r1, ActionSignalRole.Start, 4001, 1, t0 + 1500);
        Signal(v1, ActionSignalRole.Pressure, 5002, 60, t0 + 1500);

        // t0+1550：C1 缩回到位；t0+1600：R2 未忙碌直接完成 → 缺忙碌握手。
        Signal(c1, ActionSignalRole.Done, 2002, 0, t0 + 1550);
        Signal(r2, ActionSignalRole.Done, 4103, 1, t0 + 1600);
        Signal(r1, ActionSignalRole.Busy, 4002, 1, t0 + 1700);

        // t0+2000：气缸 C2 启动；V1 压力 25 达到阈值 → 建立（1000ms）。
        Signal(c2, ActionSignalRole.Start, 2011, 1, t0 + 2000);
        Signal(v1, ActionSignalRole.Pressure, 5002, 25, t0 + 2000);

        // t0+2100：R1 完成（握手 600ms），工站 ST2 周期 500→2100 = 1600ms 超过 1500ms 节拍；V1 稳定期压力 29。
        Signal(r1, ActionSignalRole.Done, 4003, 1, t0 + 2100);
        Signal(v1, ActionSignalRole.Pressure, 5002, 29, t0 + 2100);

        // t0+2200：气缸 C3 在顺序 2（C2）未到位时先启动；R1 释放；V1 压力 28。
        Signal(c3, ActionSignalRole.Start, 2021, 1, t0 + 2200);
        Signal(r1, ActionSignalRole.Busy, 4002, 0, t0 + 2200);
        Signal(v1, ActionSignalRole.Pressure, 5002, 28, t0 + 2200);

        // t0+2300：R1 完成信号复位；V1 压力 27（稳定期范围 27~29，未超带宽 3）。
        Signal(r1, ActionSignalRole.Done, 4003, 0, t0 + 2300);
        Signal(v1, ActionSignalRole.Pressure, 5002, 27, t0 + 2300);
        Signal(r1, ActionSignalRole.Start, 4001, 0, t0 + 2400);

        // t0+2500：气缸 C3 先于顺序 2 完成（耗时 300ms）→ 工序跳步；顺序 3 在顺序 2 之前完成 → 气缸顺序违例。
        Signal(c3, ActionSignalRole.Done, 2022, 1, t0 + 2500);

        // t0+2700：C2 到位（耗时 700ms，顺序 2 晚于顺序 3）；t0+2750：C2 缩回启动后一直不到位 → 缩回到位超时。
        Signal(c2, ActionSignalRole.Done, 2012, 1, t0 + 2700);
        Signal(c2, ActionSignalRole.Start, 2011, 0, t0 + 2750);

        // t0+3000~3700：真空 V2 启动，500ms 建立（压力 20），随后 25 → 29（波动 4 > 上限 2）→ 压力不稳定。
        Signal(v2, ActionSignalRole.Start, 5101, 1, t0 + 3000);
        Signal(v2, ActionSignalRole.Pressure, 5102, 20, t0 + 3500);
        Signal(v2, ActionSignalRole.Pressure, 5102, 25, t0 + 3600);
        Signal(v2, ActionSignalRole.Pressure, 5102, 29, t0 + 3700);

        var alarms = new CommissioningAlarmSnapshot
        {
            Rules = [new CommissioningAlarmRuleInfo(77, 1001, "Warning", "P1 报警", true, "点位P1")],
            KnownTagIds = [1001, 1002, 1003, 1005, 1006],
            TagNames = new() { [1001] = "点位P1" }
        };

        // 第一次评估：t0 + 4000ms
        CommissioningEvaluator.Evaluate(doc, alarms, t0 + 4000);
        Assert.Equal(8, doc.Tasks.Select(t => t.Category).Distinct().Count());
        var categories = doc.Tasks.Select(t => t.Category).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(CommissioningCategories.All.OrderBy(x => x).ToArray(), categories.OrderBy(x => x).ToArray());

        CommissioningTaskRecord Task(string key) => doc.Tasks.Single(t => t.Key == key);
        string[] Codes(string key) => Task(key).Findings.Select(f => f.Code).OrderBy(c => c).ToArray();

        // IO
        Assert.Equal(CommissioningTaskStatus.Passed, Task("io:P1").Status);
        Assert.Equal(CommissioningPointVerification.Verified, p1.Verification);
        Assert.Equal(CommissioningTaskStatus.Unverified, Task("io:P3").Status);
        Assert.Equal(CommissioningPointVerification.Unverified, p3.Verification);
        Assert.Equal(CommissioningPointVerification.Unmapped, p7.Verification);
        Assert.Equal(CommissioningTaskStatus.Blocked, Task("io:P7").Status);
        Assert.Contains("io.unmapped", Codes("io:P7"));
        Assert.Equal(CommissioningTaskStatus.Failed, Task("io:P5").Status);
        Assert.Contains("io.bad-quality", Codes("io:P5"));
        Assert.Contains("io.signal-abnormal", Codes("io:P6"));
        Assert.Contains("io.duplicate-binding", Codes("io:P2"));
        Assert.Contains("io.duplicate-binding", Codes("io:P4"));
        Assert.Equal(2, Task("io:P1").Metrics["validChangeCount"]);

        // 气缸
        Assert.Equal(CommissioningTaskStatus.Passed, Task("cylinder:inposition:C1").Status);
        Assert.Equal(CommissioningTaskStatus.Passed, Task("cylinder:duration:C1").Status);
        Assert.Equal(400, Task("cylinder:duration:C1").Metrics["maxDurationMs"]);
        Assert.Equal(CommissioningTaskStatus.Failed, Task("cylinder:inposition:C2").Status);
        Assert.Contains("cylinder.retract-timeout", Codes("cylinder:inposition:C2"));
        Assert.Equal(CommissioningTaskStatus.Passed, Task("cylinder:duration:C2").Status);
        Assert.Equal(CommissioningTaskStatus.Failed, Task("cylinder:inposition:C4").Status);
        Assert.Contains("cylinder.done-timeout", Codes("cylinder:inposition:C4"));
        Assert.Equal(CommissioningTaskStatus.Failed, Task("cylinder:order:ST1").Status);
        Assert.Contains("cylinder.order-violation", Codes("cylinder:order:ST1"));
        Assert.Equal(1, Task("cylinder:order:ST1").Metrics["orderViolationCount"]);

        // 伺服
        Assert.Equal(CommissioningTaskStatus.Failed, Task("servo:position:S1").Status);
        Assert.Contains("servo.position-deviation", Codes("servo:position:S1"));
        Assert.Equal(1, Task("servo:position:S1").Metrics["settleCount"]);
        Assert.Equal(200, Task("servo:position:S1").Metrics["lastSettleMs"]);
        Assert.Equal(50, Task("servo:position:S1").Metrics["maxDeviation"]);

        // 机器人
        Assert.Equal(CommissioningTaskStatus.Passed, Task("robot:handshake:R1").Status);
        Assert.Equal(600, Task("robot:handshake:R1").Metrics["maxHandshakeMs"]);
        Assert.Equal(CommissioningTaskStatus.Warning, Task("robot:handshake:R2").Status);
        Assert.Contains("robot.missing-busy", Codes("robot:handshake:R2"));

        // 真空
        Assert.Equal(CommissioningTaskStatus.Passed, Task("vacuum:establish:V1").Status);
        Assert.Equal(1000, Task("vacuum:establish:V1").Metrics["lastEstablishMs"]);
        Assert.Equal(CommissioningTaskStatus.Passed, Task("vacuum:stability:V1").Status);
        Assert.Equal(3, Task("vacuum:stability:V1").Metrics["pressureSamples"]);
        Assert.Equal(CommissioningTaskStatus.Passed, Task("vacuum:establish:V2").Status);
        Assert.Equal(CommissioningTaskStatus.Warning, Task("vacuum:stability:V2").Status);
        Assert.Contains("vacuum.pressure-unstable", Codes("vacuum:stability:V2"));

        // 工序
        Assert.Equal(CommissioningTaskStatus.Failed, Task("sequence:ST1").Status);
        Assert.Contains("sequence.skipped", Codes("sequence:ST1"));
        Assert.Equal(1, Task("sequence:ST1").Metrics["completedCycles"]);
        Assert.True(Task("sequence:ST1").Metrics["skippedCount"] >= 1);
        Assert.Equal(1500, doc.Runtime.Stations["ST1"].MaxCycleMs);
        Assert.Equal(1, doc.Runtime.Stations["ST1"].CylinderOrderViolationCount);
        Assert.Equal(CommissioningTaskStatus.Passed, Task("sequence:ST2").Status);
        Assert.Equal(1, Task("sequence:ST2").Metrics["completedCycles"]);

        // 节拍
        Assert.Equal(CommissioningTaskStatus.Failed, Task("takt:station:ST1").Status);
        Assert.Contains("takt.action-timeout", Codes("takt:station:ST1"));
        Assert.Contains("takt.wait-exceeded", Codes("takt:station:ST1"));
        Assert.Equal(CommissioningTaskStatus.Failed, Task("takt:station:ST2").Status);
        Assert.Contains("takt.cycle-exceeded", Codes("takt:station:ST2"));
        Assert.Equal(CommissioningTaskStatus.Unverified, Task("takt:station:ST3").Status);
        Assert.Equal(CommissioningTaskStatus.Failed, Task("takt:bottleneck").Status);
        Assert.Equal("ST2", Task("takt:bottleneck").Details["bottleneckStation"]);
        Assert.Contains("takt.bottleneck", Codes("takt:bottleneck"));
        Assert.DoesNotContain(doc.Issues, i => i.Code == "takt.bottleneck"); // info 级发现不建立问题

        // 报警：规则已绑定测点但尚未触发（未超时）→ 未验证
        Assert.Equal(CommissioningTaskStatus.Unverified, Task("alarm:rule:77").Status);
        Assert.DoesNotContain("alarm:rule:77", keys); // 报警任务由评估器根据绑定测点的报警规则补齐

        // 问题清单：每条 异常/警告 发现都有唯一问题，编号连续。
        var expectedIssues = doc.Tasks.SelectMany(t => t.Findings.Where(f => f.Severity != CommissioningSeverity.Info).Select(f => (t.Key, f.Code))).ToList();
        Assert.Equal(expectedIssues.Count, doc.Issues.Count);
        Assert.All(expectedIssues, e => Assert.Contains(doc.Issues, i => i.TaskKey == e.Key && i.Code == e.Code && i.Status == CommissioningIssueStatus.Open));
        Assert.Equal(doc.Issues.Count, doc.Issues.Select(i => i.Id).Distinct().Count());
        Assert.Equal($"CI-{doc.IssueSeq:0000}", doc.Issues[^1].Id);

        // 第二次评估（+61s）：长时间无采样 → io.no-data；报警长时间未触发 → alarm.not-triggered。
        CommissioningEvaluator.Evaluate(doc, alarms, t0 + 61_000);
        Assert.Equal(CommissioningTaskStatus.Failed, Task("io:P3").Status);
        Assert.Contains("io.no-data", Codes("io:P3"));
        Assert.DoesNotContain("io.stuck", Codes("io:P3"));
        Assert.Equal(CommissioningTaskStatus.Warning, Task("alarm:rule:77").Status);
        Assert.Contains("alarm.not-triggered", Codes("alarm:rule:77"));

        // 第三次评估（+70s）：报警已触发但长时间未恢复、未确认 → 自动发现问题。
        var activeAlarm = new CommissioningAlarmSnapshot
        {
            Rules = alarms.Rules,
            KnownTagIds = alarms.KnownTagIds,
            TagNames = alarms.TagNames,
            Events = [new CommissioningAlarmEventInfo(1, 77, 1001, t0 + 1500, null, null, null, "P1 报警", false)]
        };
        CommissioningEvaluator.Evaluate(doc, activeAlarm, t0 + 70_000);
        Assert.Equal(CommissioningTaskStatus.Failed, Task("alarm:rule:77").Status);
        Assert.Contains("alarm.not-recovered", Codes("alarm:rule:77"));
        Assert.Contains("alarm.unacknowledged", Codes("alarm:rule:77"));
        Assert.DoesNotContain("alarm.not-triggered", Codes("alarm:rule:77"));

        // 第四次评估（+71s）：报警已恢复且已确认 → 报警检查通过。
        var recoveredAlarm = new CommissioningAlarmSnapshot
        {
            Rules = alarms.Rules,
            KnownTagIds = alarms.KnownTagIds,
            TagNames = alarms.TagNames,
            Events = [new CommissioningAlarmEventInfo(1, 77, 1001, t0 + 1500, t0 + 2500, t0 + 2000, "admin", "P1 报警", false)]
        };
        CommissioningEvaluator.Evaluate(doc, recoveredAlarm, t0 + 71_000);
        Assert.Equal(CommissioningTaskStatus.Passed, Task("alarm:rule:77").Status);
        Assert.Equal(1, Task("alarm:rule:77").Metrics["triggers"]);
        Assert.Equal(1, Task("alarm:rule:77").Metrics["recovered"]);
        Assert.Equal(1000, Task("alarm:rule:77").Metrics["maxRecoveryMs"]);
        Assert.Equal(500, Task("alarm:rule:77").Metrics["maxAckMs"]);

        // 第五次评估（+310s）：P2/P3/P4 无采样 → io.no-data；有采样但持续无有效变化 → io.stuck。
        // P8 已绑定测点且一直为 0（有采样、无变化），超过 5 分钟仍无有效变化 → io.stuck。
        var p8 = Point("P8", 1008);
        doc.Points.Add(p8);
        doc.Tasks.AddRange(CommissioningTaskBuilder.Build(doc).Where(t => t.Key == "io:P8"));
        Analog(p8, 0, t0 + 1000);
        Analog(p8, 0, t0 + 5000);
        CommissioningEvaluator.Evaluate(doc, recoveredAlarm, t0 + 310_000);
        Assert.Equal(CommissioningTaskStatus.Warning, Task("io:P8").Status);
        Assert.Contains("io.stuck", Codes("io:P8"));
        Assert.Equal(0, Task("io:P8").Metrics["validChangeCount"]);
        Assert.DoesNotContain("io.no-data", Codes("io:P8"));
        Assert.Contains("io.no-data", Codes("io:P2"));
        Assert.Contains("io.stuck", Codes("io:P2"));

        // 整改后同一发现再次出现 → 自动重开。io.stuck 提示包含持续时长，重新计算时首次发现时间晚于整改时间。
        var stuck = doc.Issues.Single(i => i.TaskKey == "io:P8" && i.Code == "io.stuck");
        stuck.Status = CommissioningIssueStatus.Rectified;
        stuck.RectifiedTs = t0 + 311_000;
        stuck.RectifiedBy = "admin";
        CommissioningEvaluator.Evaluate(doc, recoveredAlarm, t0 + 320_000);
        Assert.Equal(CommissioningIssueStatus.Reopened, stuck.Status);
        Assert.True(stuck.ReopenedTs is > 0);
        Assert.Equal(CommissioningTaskStatus.Warning, Task("io:P8").Status);

        // 人工确认覆盖自动结论：waive → waived；clear 恢复自动结论。
        var t = Task("io:P7");
        t.Manual = new CommissioningManualRecord { Result = "waive", Note = "该备用点位本期不接", By = "admin", Ts = t0 + 72_000 };
        t.Status = CommissioningEvaluator.EffectiveStatus(t);
        Assert.Equal(CommissioningTaskStatus.Waived, t.Status);
        t.Manual = null;
        Assert.Equal(CommissioningTaskStatus.Blocked, CommissioningEvaluator.EffectiveStatus(t));
    }

    // ---------------------------------------------------------------------
    // 端到端：报告生成 / 导出 XLSX+PDF / FAT-SAT 验收关联
    // ---------------------------------------------------------------------

    [Fact]
    public async Task ReportExportAndAcceptanceLinkWorkEndToEnd()
    {
        var admin = await _site.ClientAsync("admin");
        var tagName = Unique("调试合格按钮");
        var tag = await ReadJsonAsync(await admin.PostAsJsonAsync("/api/tags", _site.TagBody(_site.DeviceA, tagName)), HttpStatusCode.Created);
        var tagId = tag.GetProperty("id").GetInt32();
        var sessionId = await NewSessionAsync(admin, "FAT 前调试");

        var imported = await ReadJsonAsync(await admin.PostAsJsonAsync($"/api/commissioning/sessions/{sessionId}/imports",
            new { kind = "io", fileName = "io.csv", text = Csv("点位编号,名称,方向,地址,工站,测点名称", $"DI-1,{tagName},DI,I0.0,工站1,{tagName}") }));
        Assert.Equal(1, imported.GetProperty("pointsMapped").GetInt32());
        Assert.Equal(0, imported.GetProperty("issuesTotal").GetInt32());

        await ReadJsonAsync(await admin.PostAsync($"/api/commissioning/sessions/{sessionId}/monitor/start", null));
        var bus = _site.Services.GetRequiredService<IRealtimeBus>();
        var ts = Now;
        bus.Publish(new TagValue(tagId, 0, TagQuality.Good, ts + 1));
        bus.Publish(new TagValue(tagId, 1, TagQuality.Good, ts + 2));
        await WaitForAsync(async () =>
        {
            var d = await ReadJsonAsync(await admin.GetAsync($"/api/commissioning/sessions/{sessionId}"));
            return d.GetProperty("points").EnumerateArray().First();
        }, p => p.GetProperty("validChangeCount").GetInt32() >= 1);
        await ReadJsonAsync(await admin.PostAsync($"/api/commissioning/sessions/{sessionId}/evaluate", null));
        var stopped = await ReadJsonAsync(await admin.PostAsync($"/api/commissioning/sessions/{sessionId}/monitor/stop", null));
        Assert.Equal("stopped", stopped.GetProperty("status").GetString());

        var report = await ReadJsonAsync(await admin.PostAsync($"/api/commissioning/sessions/{sessionId}/reports", null));
        var reportId = report.GetProperty("id").GetString()!;
        Assert.StartsWith("CR-", reportId);
        var reportDebug = string.Join(" | ", report.GetProperty("categories").EnumerateArray().Select(c =>
            c.GetProperty("key").GetString() + ": " + c.GetProperty("counts").GetRawText() + " tasks=" + string.Join(",", c.GetProperty("tasks").EnumerateArray().Select(t => t.GetProperty("key").GetString() + "=" + t.GetProperty("status").GetString()))));
        Assert.True(report.GetProperty("result").GetString() == "pass", "report debug: " + report.GetProperty("taskCounts").GetRawText() + " cats=" + reportDebug);
        Assert.False(string.IsNullOrWhiteSpace(report.GetProperty("resultText").GetString()));
        Assert.True(report.GetProperty("readOnlyCollection").GetBoolean());
        Assert.Equal(64, report.GetProperty("contentHash").GetString()!.Length);
        Assert.Equal(1, report.GetProperty("points").GetProperty("verified").GetInt32());
        Assert.Equal(0, report.GetProperty("points").GetProperty("unverified").GetInt32());
        Assert.Equal(8, report.GetProperty("categories").GetArrayLength());
        Assert.Equal("admin", report.GetProperty("generatedBy").GetString());
        Assert.False(string.IsNullOrWhiteSpace(report.GetProperty("productVersion").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(report.GetProperty("configVersion").GetString()));

        // 再次读取报告与列表：内容指纹保持不变，列表可按会话过滤。
        var fetched = await ReadJsonAsync(await admin.GetAsync($"/api/commissioning/reports/{reportId}"));
        Assert.Equal(report.GetProperty("contentHash").GetString(), fetched.GetProperty("contentHash").GetString());
        var list = await ReadJsonAsync(await admin.GetAsync($"/api/commissioning/sessions/{sessionId}/reports"));
        Assert.Contains(list.EnumerateArray(), r => r.GetProperty("id").GetString() == reportId && r.GetProperty("result").GetString() == "pass");
        var all = await ReadJsonAsync(await admin.GetAsync($"/api/commissioning/reports?sessionId={sessionId}"));
        Assert.Single(all.EnumerateArray());

        // Excel 导出：5 个工作表，表头与数据齐全。
        var xlsxResponse = await admin.GetAsync($"/api/commissioning/reports/{reportId}/export?format=xlsx");
        Assert.Equal(HttpStatusCode.OK, xlsxResponse.StatusCode);
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", xlsxResponse.Content.Headers.ContentType?.MediaType);
        using (var workbook = new XLWorkbook(await xlsxResponse.Content.ReadAsStreamAsync()))
        {
            Assert.Equal(["调试报告", "检查任务", "点位清单", "问题清单", "未验证点位"], workbook.Worksheets.Select(s => s.Name).ToArray());
            var taskSheet = workbook.Worksheet("检查任务");
            Assert.Equal("检查大类", taskSheet.Cell(1, 1).GetString());
            Assert.Equal(2, taskSheet.LastRowUsed()!.RowNumber());
            Assert.Equal("通过", taskSheet.Cell(2, 4).GetString());
            var pointSheet = workbook.Worksheet("点位清单");
            Assert.Equal("DI-1", pointSheet.Cell(2, 1).GetString());
            Assert.Equal(1, (int)pointSheet.Cell(2, 9).GetDouble());
            Assert.Equal("已验证", pointSheet.Cell(2, 17).GetString());
            Assert.Equal(1, workbook.Worksheet("未验证点位").LastRowUsed()!.RowNumber());
            Assert.Equal(1, workbook.Worksheet("问题清单").LastRowUsed()!.RowNumber());
            Assert.Contains("设备自动调试报告", workbook.Worksheet("调试报告").Cell(1, 1).GetString());
        }

        // PDF 导出：合法 PDF 文件。
        var pdfResponse = await admin.GetAsync($"/api/commissioning/reports/{reportId}/export?format=pdf");
        var pdfError = pdfResponse.IsSuccessStatusCode ? "" : await pdfResponse.Content.ReadAsStringAsync();
        Assert.True(pdfResponse.StatusCode == HttpStatusCode.OK, pdfError);
        Assert.Equal("application/pdf", pdfResponse.Content.Headers.ContentType?.MediaType);
        var pdfBytes = await pdfResponse.Content.ReadAsByteArrayAsync();
        Assert.True(pdfBytes.Length > 1000);
        Assert.Equal("%PDF", Encoding.ASCII.GetString(pdfBytes, 0, 4));
        var badFormat = await admin.GetAsync($"/api/commissioning/reports/{reportId}/export?format=docx");
        Assert.Equal(HttpStatusCode.BadRequest, badFormat.StatusCode);
        var missing = await admin.GetAsync("/api/commissioning/reports/CR-20000101000000-ffff/export?format=xlsx");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        // 关联 FAT 验收：未指定验收报告时即时运行一次项目验收并记录关联。
        var link = await ReadJsonAsync(await admin.PostAsJsonAsync($"/api/commissioning/sessions/{sessionId}/acceptance",
            new { phase = "fat", note = "调试完成，进入 FAT" }));
        var acceptanceId = link.GetProperty("acceptanceReportId").GetString()!;
        Assert.StartsWith("AR", acceptanceId);
        Assert.Equal("fat", link.GetProperty("phase").GetString());
        Assert.Equal("admin", link.GetProperty("linkedBy").GetString());
        Assert.Equal(64, link.GetProperty("acceptanceSnapshotHash").GetString()!.Length);
        Assert.False(string.IsNullOrWhiteSpace(link.GetProperty("acceptanceStatus").GetString()));

        // 验收报告真实存在且可读取。
        var acceptance = await ReadJsonAsync(await admin.GetAsync($"/api/project-acceptance/reports/{acceptanceId}"));
        Assert.Equal("fat", acceptance.GetProperty("phase").GetString());

        // 会话详情、验收视图、报告里都能看到同一关联。
        var acceptanceView = await ReadJsonAsync(await admin.GetAsync($"/api/commissioning/sessions/{sessionId}/acceptance"));
        Assert.Equal(acceptanceId, acceptanceView.GetProperty("link").GetProperty("acceptanceReportId").GetString());
        Assert.True(acceptanceView.GetProperty("ready").GetBoolean());
        Assert.Equal(0, acceptanceView.GetProperty("activeIssues").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(acceptanceView.GetProperty("readinessText").GetString()));
        var detail = await ReadJsonAsync(await admin.GetAsync($"/api/commissioning/sessions/{sessionId}"));
        Assert.Equal(acceptanceId, detail.GetProperty("acceptance").GetProperty("link").GetProperty("acceptanceReportId").GetString());
        var reportWithLink = await ReadJsonAsync(await admin.PostAsync($"/api/commissioning/sessions/{sessionId}/reports", null));
        Assert.Equal(acceptanceId, reportWithLink.GetProperty("acceptance").GetProperty("acceptanceReportId").GetString());
        Assert.NotEqual(reportId, reportWithLink.GetProperty("id").GetString());

        // 用已有验收报告关联 SAT：阶段不匹配必须拒绝。
        var satLink = await ReadJsonAsync(await admin.PostAsJsonAsync($"/api/commissioning/sessions/{sessionId}/acceptance",
            new { phase = "sat" }));
        Assert.Equal("sat", satLink.GetProperty("phase").GetString());
        var mismatch = await admin.PostAsJsonAsync($"/api/commissioning/sessions/{sessionId}/acceptance",
            new { phase = "sat", acceptanceReportId = acceptanceId });
        Assert.Equal(HttpStatusCode.BadRequest, mismatch.StatusCode);
        var badPhase = await admin.PostAsJsonAsync($"/api/commissioning/sessions/{sessionId}/acceptance", new { phase = "uat" });
        Assert.Equal(HttpStatusCode.BadRequest, badPhase.StatusCode);
    }

    // ---------------------------------------------------------------------
    // 权限、审计、只读保证与导入校验
    // ---------------------------------------------------------------------

    [Fact]
    public async Task PermissionsAuditAndReadOnlyGuaranteesHold()
    {
        var admin = await _site.ClientAsync("admin");
        var op = await _site.ClientAsync("opA");
        var cfg = await _site.ClientAsync("cfgA");
        var watch = await _site.ClientAsync("watchA");
        var runtimeFactory = _site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
        int requestsBefore, commandsBefore;
        await using (var runtime = await runtimeFactory.CreateDbContextAsync())
        {
            requestsBefore = await runtime.ControlRequests.CountAsync();
            commandsBefore = await runtime.GatewayCommands.CountAsync();
        }

        // 只读角色可以查看目录与会话列表，但不能创建或修改。
        var catalog = await ReadJsonAsync(await watch.GetAsync("/api/commissioning/catalog"));
        Assert.Equal(4, catalog.GetProperty("templates").GetArrayLength());
        Assert.Equal(HttpStatusCode.OK, (await watch.GetAsync("/api/commissioning/sessions")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await op.PostAsJsonAsync("/api/commissioning/sessions", new { name = "越权会话" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/commissioning/sessions")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _site.CreateClient().GetAsync("/api/commissioning/sessions")).StatusCode);

        // 配置员可在授权区域内创建会话并执行导入、监测、确认、报告等全部写操作；写入审计日志。
        var session = await ReadJsonAsync(await cfg.PostAsJsonAsync("/api/commissioning/sessions", new { name = "配置员调试会话", note = "权限验证" }));
        var sessionId = session.GetProperty("id").GetString()!;
        var badImport = await cfg.PostAsJsonAsync($"/api/commissioning/sessions/{sessionId}/imports", new { kind = "unknown", text = "a,b\n1,2" });
        Assert.Equal(HttpStatusCode.BadRequest, badImport.StatusCode);
        var emptyStart = await cfg.PostAsync($"/api/commissioning/sessions/{sessionId}/monitor/start", null);
        Assert.Equal(HttpStatusCode.BadRequest, emptyStart.StatusCode);

        var badConfirm = await cfg.PostAsJsonAsync($"/api/commissioning/sessions/{sessionId}/tasks/confirm", new { taskKey = "io:x", result = "pass", note = "无此任务" });
        Assert.Equal(HttpStatusCode.NotFound, badConfirm.StatusCode);
        var missingNote = await cfg.PostAsJsonAsync($"/api/commissioning/sessions/{sessionId}/tasks/confirm", new { taskKey = "io:x", result = "pass" });
        Assert.Equal(HttpStatusCode.BadRequest, missingNote.StatusCode);

        var preview = await ReadJsonAsync(await cfg.PostAsJsonAsync($"/api/commissioning/sessions/{sessionId}/imports/preview",
            new { kind = "takt", fileName = "takt.csv", text = Csv("工站,节拍要求(秒),最大等待(ms)", "工站1,12.5,800") }));
        Assert.Equal(1, preview.GetProperty("acceptedCount").GetInt32());
        Assert.Empty(preview.GetProperty("errors").EnumerateArray());
        var detailAfterPreview = await ReadJsonAsync(await cfg.GetAsync($"/api/commissioning/sessions/{sessionId}"));
        Assert.Empty(detailAfterPreview.GetProperty("stations").EnumerateArray()); // 预览不落库

        var taktImport = await ReadJsonAsync(await cfg.PostAsJsonAsync($"/api/commissioning/sessions/{sessionId}/imports",
            new { kind = "takt", fileName = "takt.csv", text = Csv("工站,节拍要求(秒),最大等待(ms)", "工站1,12.5,800") }));
        Assert.Equal(1, taktImport.GetProperty("stationsTotal").GetInt32());
        var detail = await ReadJsonAsync(await cfg.GetAsync($"/api/commissioning/sessions/{sessionId}"));
        Assert.Equal(12500, detail.GetProperty("stations")[0].GetProperty("taktTargetMs").GetInt64());
        Assert.Equal(800, detail.GetProperty("stations")[0].GetProperty("maxWaitMs").GetInt64());
        Assert.Contains(detail.GetProperty("tasks").EnumerateArray(), t => t.GetProperty("key").GetString() == "takt:station:工站1" && t.GetProperty("category").GetString() == "takt");

        var report = await ReadJsonAsync(await cfg.PostAsync($"/api/commissioning/sessions/{sessionId}/reports", null));
        Assert.Equal("warning", report.GetProperty("result").GetString()); // 有任务但未全部通过 → 警告

        // 审计日志：全部经 /api/commissioning 的写操作都有记录。
        await using (var runtime = await runtimeFactory.CreateDbContextAsync())
        {
            var logs = await runtime.OperationLogs.AsNoTracking().Where(l => l.TargetType == "Commissioning").Select(l => new { l.Action, l.UserName, l.Details }).ToListAsync();
            Assert.Contains(logs, l => l.Action == "创建设备调试会话" && l.UserName == "cfgA" && l.Details!.Contains(sessionId));
            Assert.Contains(logs, l => l.Action == "导入设备调试清单" && l.UserName == "cfgA");
            Assert.Contains(logs, l => l.Action == "生成设备调试报告" && l.UserName == "cfgA");
            Assert.DoesNotContain(logs, l => l.UserName == "opA" || l.UserName == "watchA");
        }

        // 只读保证：整个流程不产生任何控制请求或网关命令。
        await using (var runtime = await runtimeFactory.CreateDbContextAsync())
        {
            Assert.Equal(requestsBefore, await runtime.ControlRequests.CountAsync());
            Assert.Equal(commandsBefore, await runtime.GatewayCommands.CountAsync());
        }

        // 错误场景：不存在的会话 404，缺失字段 400，非法 JSON 处理路径。
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/commissioning/sessions/CM-00000000-ffffff")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsJsonAsync("/api/commissioning/sessions/CM-00000000-ffffff/imports", new { kind = "io", text = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/commissioning/sessions", new { name = "" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync($"/api/commissioning/sessions/{sessionId}/points/mapping", new { pointKey = "" })).StatusCode);
    }

    [Fact]
    public async Task ImportParsesAllFourTemplatesAndReplacesSameSource()
    {
        var admin = await _site.ClientAsync("admin");
        var tagA = Unique("气缸到位");
        var tagACreated = await admin.PostAsJsonAsync("/api/tags", _site.TagBody(_site.DeviceA, tagA));
        var tagAId = (await ReadJsonAsync(tagACreated, HttpStatusCode.Created)).GetProperty("id").GetInt32();
        var tagB = Unique("气缸开始");
        var tagBCreated = await admin.PostAsJsonAsync("/api/tags", _site.TagBody(_site.DeviceA, tagB));
        var tagBId = (await ReadJsonAsync(tagBCreated, HttpStatusCode.Created)).GetProperty("id").GetInt32();
        var tagNameA = await TagNameAsync(admin, tagAId);
        var tagNameB = await TagNameAsync(admin, tagBId);
        var sessionId = await NewSessionAsync(admin, "导入格式");

        // PLC 变量表（TSV）
        var plc = "变量名\t地址\t数据类型\t注释\t设备\t工站\t测点名称\n"
                + $"DB1.DBW0\tMW100\tReal\t压力\t设备A\t工站1\t{tagNameA}\n"
                + "DB1.DBX4.0\tM10.0\tBool\t启动\t设备A\t工站1\t\n";
        var plcResult = await ReadJsonAsync(await admin.PostAsJsonAsync($"/api/commissioning/sessions/{sessionId}/imports",
            new { kind = "plc", fileName = "plc.tsv", text = plc }));
        Assert.Equal(2, plcResult.GetProperty("pointsTotal").GetInt32());
        Assert.Equal(1, plcResult.GetProperty("pointsMapped").GetInt32());

        // 动作清单：气缸（信号同时用测点名称与测点ID两种写法）+ 一行非法类型（拒绝）+ 一行真空缺压力上限（仍接收但标记缺失参数）。
        var actions = Csv(
            "动作编号,动作名称,类型,工站,顺序,开始信号,到位信号,超时(ms),节拍要求(ms)",
            $"A1,夹紧气缸,气缸,工站1,1,{tagNameB},{tagAId},800,600",
            "A2,不明动作,飞碟,工站1,2,,,",
            "A3,取料真空,真空,工站2,1,,");
        var actionResult = await ReadJsonAsync(await admin.PostAsJsonAsync($"/api/commissioning/sessions/{sessionId}/imports",
            new { kind = "actions", fileName = "actions.csv", text = actions }));
        var actionBatch = actionResult.GetProperty("batch");
        Assert.Equal(3, actionBatch.GetProperty("rowCount").GetInt32());
        Assert.Equal(2, actionBatch.GetProperty("acceptedCount").GetInt32());
        Assert.Equal(1, actionBatch.GetProperty("rejectedCount").GetInt32());
        Assert.Equal(2, actionResult.GetProperty("actionsTotal").GetInt32());
        Assert.Equal(1, actionResult.GetProperty("actionsBlocked").GetInt32());
        Assert.Equal(1, actionResult.GetProperty("batch").GetProperty("errors").GetArrayLength());
        Assert.Equal("kind", actionBatch.GetProperty("errors")[0].GetProperty("field").GetString());

        var detail = await ReadJsonAsync(await admin.GetAsync($"/api/commissioning/sessions/{sessionId}"));
        var a1 = detail.GetProperty("actions").EnumerateArray().Single(a => a.GetProperty("key").GetString() == "A1");
        Assert.Equal("cylinder", a1.GetProperty("kind").GetString());
        Assert.Equal(tagBId, a1.GetProperty("startTagId").GetInt32());
        Assert.Equal(tagAId, a1.GetProperty("doneTagId").GetInt32());
        Assert.Equal(800, a1.GetProperty("timeoutMs").GetInt64());
        var a3 = detail.GetProperty("actions").EnumerateArray().Single(a => a.GetProperty("key").GetString() == "A3");
        Assert.Contains("压力上限", a3.GetProperty("missingParams").EnumerateArray().Select(x => x.GetString()));
        var detailTaskKeys = detail.GetProperty("tasks").EnumerateArray().Select(t => t.GetProperty("key").GetString()).ToList();
        Assert.Contains("cylinder:inposition:A1", detailTaskKeys);
        Assert.Contains("cylinder:duration:A1", detailTaskKeys);
        Assert.Contains("vacuum:establish:A3", detailTaskKeys);

        // 重新导入同类型（IO）清单：同来源点位被整体替换，不同来源（PLC）的点位保留。
        var io1 = await ReadJsonAsync(await admin.PostAsJsonAsync($"/api/commissioning/sessions/{sessionId}/imports",
            new { kind = "io", fileName = "io1.csv", text = Csv("点位编号,名称,方向,地址", "IO1,旧点位,DI,I0.0", "IO2,保留点位,DI,I0.1") }));
        Assert.Equal(4, io1.GetProperty("pointsTotal").GetInt32()); // 2 个 PLC 点位 + 2 个 IO 点位
        var io2 = await ReadJsonAsync(await admin.PostAsJsonAsync($"/api/commissioning/sessions/{sessionId}/imports",
            new { kind = "io", fileName = "io2.csv", text = Csv("点位编号,名称,方向,地址", "IO3,新点位,DO,Q0.0") }));
        Assert.Equal(3, io2.GetProperty("pointsTotal").GetInt32()); // 2 个 PLC 点位 + 1 个新 IO 点位
        var detail2 = await ReadJsonAsync(await admin.GetAsync($"/api/commissioning/sessions/{sessionId}"));
        var pointKeys = detail2.GetProperty("points").EnumerateArray().Select(p => p.GetProperty("key").GetString()).ToList();
        Assert.Contains("IO3", pointKeys);
        Assert.DoesNotContain("IO1", pointKeys);
        Assert.Equal(2, detail2.GetProperty("points").EnumerateArray().Count(p => p.GetProperty("source").GetString() == "plc"));
        Assert.DoesNotContain(detail2.GetProperty("tasks").EnumerateArray(), t => t.GetProperty("key").GetString() == "io:IO1");
        Assert.Contains(detail2.GetProperty("tasks").EnumerateArray(), t => t.GetProperty("key").GetString() == "io:IO3");

        // 导入批次保留历史，可按批次追溯。
        var imports = detail2.GetProperty("imports").EnumerateArray().ToList();
        Assert.Equal(4, imports.Count);
        Assert.All(imports, b => Assert.Equal(64, b.GetProperty("sha256").GetString()!.Length));
    }
}