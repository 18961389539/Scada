using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Data;
using Scada.Engine.History;
using Scada.Engine.Oee;
using Scada.Engine.Traceability;
using HistoryValue = Scada.Core.Models.HistoryValue;

namespace Scada.Server.Tests;

/// <summary>
/// 评审项 34「AI 只读查询与现场诊断」验收：
/// 三类查询（本班最久停机 / 报警发生前后五分钟 / 这个 SN 为什么判 NG）按三组问题验收——
/// 有明确答案（并与对应报表核对）、数据残缺（列出缺口、不编造原因）、跨区域无权（403 且不泄露数据）；
/// 另验证可验证事件顺序与待检查原因分离、一键生成交班草稿需人工确认、查询过程不触发任何控制。
/// </summary>
public sealed class AiFieldDiagnosisTests : IClassFixture<AuthorizationTests.Site>
{
    private readonly AuthorizationTests.Site _site;
    public AiFieldDiagnosisTests(AuthorizationTests.Site site) => _site = site;

    private const long Minute = 60_000L;
    private const long Hour = 3_600_000L;
    private const long Day = 86_400_000L;

    private IServiceProvider Services => _site.Services;
    private IDbContextFactory<ConfigDbContext> ConfigFactory => Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
    private IDbContextFactory<RuntimeDbContext> RuntimeFactory => Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
    private TimeZoneInfo Zone => Services.GetRequiredService<OeeService>().Zone;

    // ── 基础设施 ───────────────────────────────────────────────────────────────

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        var body = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {body}");
        return JsonDocument.Parse(body).RootElement;
    }

    private static async Task<string> BodyAsync(HttpResponseMessage r, HttpStatusCode expected)
    {
        var body = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == expected, $"期望 {(int)expected}，实际 {(int)r.StatusCode}：{body}");
        return body;
    }

    private async Task<(HttpClient Client, int KeyId)> CreateKeyAsync(int[]? areaIds, params string[] scopes)
    {
        var admin = await _site.ClientAsync("admin");
        var created = await Json(await admin.PostAsJsonAsync("/api/external/keys", new
        {
            name = "diag-" + Guid.NewGuid().ToString("N")[..8],
            scopes = scopes.Length == 0 ? new[] { "ReadTags", "ReadHistory", "ReadAlarms" } : scopes,
            areaIds,
            rateLimitPerMinute = 1000,
            notes = "ai field diagnosis test"
        }));
        var secret = created.GetProperty("secret").GetString()!;
        var id = created.GetProperty("key").GetProperty("id").GetInt32();
        var client = _site.Server.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", secret);
        return (client, id);
    }

    /// <summary>全局密钥（areaIds=null）：可读取所有区域，用于“有明确答案 / 数据残缺”两组用例。</summary>
    private Task<(HttpClient Client, int KeyId)> GlobalKeyAsync() => CreateKeyAsync(null);

    private static bool HasKind(JsonElement list, string kind) =>
        list.EnumerateArray().Any(x => x.TryGetProperty("kind", out var k) && k.GetString() == kind);

    private static string[] Strings(JsonElement list, string prop) =>
        list.EnumerateArray().Select(x => x.GetProperty(prop).GetString() ?? "").ToArray();

    private static long[] Longs(JsonElement list, string prop) =>
        list.EnumerateArray().Select(x => x.GetProperty(prop).GetInt64()).ToArray();

    private static string Text(JsonElement el, string prop) => el.GetProperty(prop).GetString() ?? "";

    private long LocalToday(int hour)
    {
        var zone = Zone;
        var localNow = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone);
        var dt = new DateTime(localNow.Year, localNow.Month, localNow.Day, hour, 0, 0, DateTimeKind.Unspecified);
        return new DateTimeOffset(dt, zone.GetUtcOffset(dt)).ToUnixTimeMilliseconds();
    }

    private static string Tag() => Guid.NewGuid().ToString("N")[..6];

    // ── 配置库/运行库种子 ───────────────────────────────────────────────────────

    private async Task<int> NewAreaAsync(string name)
    {
        var admin = await _site.ClientAsync("admin");
        return (await Json(await admin.PostAsJsonAsync("/api/areas", new { name }))).GetProperty("id").GetInt32();
    }

    private async Task<int> AddDeviceAsync(int areaId, string name)
    {
        var admin = await _site.ClientAsync("admin");
        return (await Json(await admin.PostAsJsonAsync("/api/devices", AuthorizationTests.Site.DeviceRequest(name, areaId)))).GetProperty("id").GetInt32();
    }

    private async Task<int> AddTagAsync(int deviceId, string name)
    {
        var admin = await _site.ClientAsync("admin");
        return (await Json(await admin.PostAsJsonAsync("/api/tags", _site.TagBody(deviceId, name)))).GetProperty("id").GetInt32();
    }

    private async Task<ProductionLine> AddLineAsync(int areaId, string name, int? stateTagId = null)
    {
        await using var db = await ConfigFactory.CreateDbContextAsync();
        var line = new ProductionLine { Name = name, AreaId = areaId, IdealCycleSec = 60, Enabled = true, StateTagId = stateTagId };
        db.ProductionLines.Add(line);
        await db.SaveChangesAsync();
        return line;
    }

    private async Task<ProductionShift> AddShiftAsync(int areaId, string name, int startMinute = 0, int endMinute = 1439)
    {
        await using var db = await ConfigFactory.CreateDbContextAsync();
        var shift = new ProductionShift { Name = name, AreaId = areaId, StartMinute = startMinute, EndMinute = endMinute, Days = 127, Enabled = true };
        db.ProductionShifts.Add(shift);
        await db.SaveChangesAsync();
        return shift;
    }

    private async Task<DowntimeReason> AddReasonAsync(string code, string name, bool planned = false, OeeLossCategory category = OeeLossCategory.Availability)
    {
        await using var db = await ConfigFactory.CreateDbContextAsync();
        var reason = new DowntimeReason { Code = code, Name = name, Category = category, IsPlanned = planned, Enabled = true };
        db.DowntimeReasons.Add(reason);
        await db.SaveChangesAsync();
        return reason;
    }

    private async Task<DowntimeEvent> AddDowntimeAsync(int lineId, long startTs, long? endTs, int? reasonId,
        LineState state = LineState.Stopped, bool confirmed = true, string source = "manual", int? alarmEventId = null, string? note = null)
    {
        await using var db = await RuntimeFactory.CreateDbContextAsync();
        var row = new DowntimeEvent
        {
            LineId = lineId, StartTs = startTs, EndTs = endTs, ReasonId = reasonId, State = state, Source = source,
            Confirmed = confirmed, AlarmEventId = alarmEventId, Note = note, CreatedBy = "test", CreatedTs = startTs
        };
        db.DowntimeEvents.Add(row);
        await db.SaveChangesAsync();
        return row;
    }

    private async Task<AlarmRule> AddRuleAsync(int tagId, string? cause, string? action, string? message = null)
    {
        await using var db = await ConfigFactory.CreateDbContextAsync();
        var rule = new AlarmRule
        {
            Key = "diag-" + Guid.NewGuid().ToString("N")[..8], TagId = tagId, Type = AlarmRuleType.High, Threshold = 80,
            Level = AlarmLevel.Warning, Enabled = true, Message = message ?? "超温报警", Cause = cause, Action = action
        };
        db.AlarmRules.Add(rule);
        await db.SaveChangesAsync();
        return rule;
    }

    private async Task<AlarmEvent> AddAlarmAsync(AlarmEvent row)
    {
        await using var db = await RuntimeFactory.CreateDbContextAsync();
        db.AlarmEvents.Add(row);
        await db.SaveChangesAsync();
        return row;
    }

    private async Task<TraceabilityJob> AddJobAsync(string name, params TraceabilityField[] fields)
    {
        await using var db = await ConfigFactory.CreateDbContextAsync();
        var job = new TraceabilityJob
        {
            Name = name, Enabled = true, TriggerTagId = fields.Length > 0 ? fields[0].TagId : 0,
            SnSource = TraceabilitySnSource.Plc, FieldsJson = JsonSerializer.Serialize(fields, TraceabilityService.Json),
            AllowSimulated = true, Revision = 1
        };
        db.TraceabilityJobs.Add(job);
        await db.SaveChangesAsync();
        return job;
    }

    private async Task<TraceabilityRecord> AddTraceRecordAsync(int jobId, string jobName, int areaId, string sn, long ts,
        TraceabilityOutcome outcome, IEnumerable<TraceabilityValue> values, TraceabilityRunKind runKind = TraceabilityRunKind.Normal)
    {
        await using var db = await RuntimeFactory.CreateDbContextAsync();
        var row = new TraceabilityRecord
        {
            CycleId = Guid.NewGuid(), JobId = jobId, JobName = jobName, AreaId = areaId, Sn = sn, Ts = ts,
            ValuesJson = JsonSerializer.Serialize(values.ToList(), TraceabilityService.Json), Outcome = outcome,
            RunKind = runKind, JobRevision = 1
        };
        db.TraceabilityRecords.Add(row);
        await db.SaveChangesAsync();
        return row;
    }

    private async Task<(int Requests, int Local, int Gateway, int Handovers)> SideEffectCountsAsync()
    {
        await using var db = await RuntimeFactory.CreateDbContextAsync();
        return (await db.ControlRequests.CountAsync(), await db.LocalControlCommands.CountAsync(),
            await db.GatewayCommands.CountAsync(), await db.ShiftHandovers.CountAsync());
    }

    // ════════════════════════════════════════════════════════════════════════════
    // 一、本班最久停机
    // ════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task ShiftDowntime_ClearAnswer_MatchesDowntimeAndOeeReports_AndSeparatesFactsFromChecks()
    {
        var (client, _) = await GlobalKeyAsync();
        var admin = await _site.ClientAsync("admin");
        var t = Tag();
        var area = await NewAreaAsync("诊断一区-" + t);
        var line = await AddLineAsync(area, "诊断一线-" + t);
        var shift = await AddShiftAsync(area, "白班-" + t);
        var mech = await AddReasonAsync("MECH-" + t, "机械故障-" + t);
        var pm = await AddReasonAsync("PM-" + t, "计划保养-" + t, planned: true);
        var at = LocalToday(14);
        var e1 = await AddDowntimeAsync(line.Id, at - 3 * Hour, at - Hour, mech.Id, LineState.Fault, source: "alarm", alarmEventId: 777);
        var e2 = await AddDowntimeAsync(line.Id, at - 55 * Minute, at - 35 * Minute, pm.Id, LineState.Stopped);
        var e5 = await AddDowntimeAsync(line.Id, at - 30 * Minute, at - 25 * Minute, null, LineState.Stopped);
        var e3 = await AddDowntimeAsync(line.Id, at - 10 * Minute, null, mech.Id, LineState.Fault);
        var e4 = await AddDowntimeAsync(line.Id, at - 4 * Hour, at - 210 * Minute, mech.Id, LineState.Fault, confirmed: false);

        var doc = await Json(await client.GetAsync($"/api/ai/field/shift-downtime?areaId={area}&at={at}&top=5"));
        Assert.Equal("shift-downtime", Text(doc, "diagnosis"));
        Assert.True(doc.GetProperty("hasAnswer").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(Text(doc, "question")));
        Assert.True(doc.GetProperty("dataAsOf").GetInt64() > 0);

        // 时间范围：本班窗口 [班次开始, 班次结束)，截至于参考时间 at
        var range = doc.GetProperty("timeRange");
        Assert.Equal(at, range.GetProperty("to").GetInt64());
        Assert.Equal(at, range.GetProperty("anchorTs").GetInt64());
        Assert.True(range.GetProperty("from").GetInt64() < at);
        Assert.True(range.GetProperty("from").GetInt64() <= at && at < range.GetProperty("shiftEndTs").GetInt64());
        Assert.Equal(shift.Id, range.GetProperty("shiftId").GetInt32());
        Assert.Equal("白班-" + t, Text(range, "shiftName"));
        Assert.True(range.GetProperty("shiftEndTs").GetInt64() - range.GetProperty("from").GetInt64() <= Day);

        // 设备
        var dev = Assert.Single(doc.GetProperty("devices").EnumerateArray());
        Assert.Equal(line.Id, dev.GetProperty("id").GetInt32());
        Assert.Equal("诊断一线-" + t, Text(dev, "name"));
        Assert.Equal(area, dev.GetProperty("areaId").GetInt32());
        Assert.Equal("productionLine", Text(dev, "role"));

        // 答案：最久停机 + 排名；未确认与无原因不编造
        var answer = doc.GetProperty("answer");
        var longest = answer.GetProperty("longest");
        Assert.Equal(e1.Id, longest.GetProperty("eventId").GetInt64());
        Assert.Equal(120, longest.GetProperty("durationMinutes").GetDouble(), 3);
        Assert.Equal(120 * Minute, longest.GetProperty("durationMs").GetInt64());
        Assert.Equal("机械故障-" + t, Text(longest, "reasonName"));
        Assert.Equal("MECH-" + t, Text(longest, "reasonCode"));
        Assert.Equal("Fault", Text(longest, "classification"));
        Assert.Equal("Fault", Text(longest, "state"));
        Assert.Equal("alarm", Text(longest, "source"));
        Assert.Equal(777, longest.GetProperty("alarmEventId").GetInt32());
        Assert.True(longest.GetProperty("confirmed").GetBoolean());
        Assert.False(longest.GetProperty("isPlanned").GetBoolean());
        Assert.False(longest.GetProperty("ongoing").GetBoolean());
        Assert.False(longest.GetProperty("clipped").GetBoolean());
        Assert.Equal(e1.StartTs, longest.GetProperty("clippedStartTs").GetInt64());
        Assert.Equal(e1.EndTs, longest.GetProperty("clippedEndTs").GetInt64());

        var top = answer.GetProperty("top").EnumerateArray().ToArray();
        Assert.Equal(new[] { e1.Id, e2.Id, e3.Id, e5.Id }, top.Select(x => x.GetProperty("eventId").GetInt64()).ToArray());
        Assert.True(top[1].GetProperty("isPlanned").GetBoolean());
        Assert.Equal("PlannedDown", Text(top[1], "classification"));
        Assert.True(top[2].GetProperty("ongoing").GetBoolean());
        Assert.Equal(10 * Minute, top[2].GetProperty("durationMs").GetInt64());
        Assert.Equal(at, top[2].GetProperty("clippedEndTs").GetInt64());
        Assert.Equal(JsonValueKind.Null, top[2].GetProperty("alarmEventId").ValueKind);
        Assert.Equal(JsonValueKind.Null, top[3].GetProperty("reasonName").ValueKind);
        Assert.Equal(5 * Minute, top[3].GetProperty("durationMs").GetInt64());

        Assert.Equal(4, answer.GetProperty("confirmedEventCount").GetInt32());
        Assert.Equal(1, answer.GetProperty("unconfirmedEventCount").GetInt32());
        Assert.Equal(1, answer.GetProperty("lineCount").GetInt32());
        Assert.Equal(0, answer.GetProperty("lineCountWithoutShift").GetInt32());
        Assert.Equal(at, answer.GetProperty("measuredTo").GetInt64());

        // 数据缺口：未确认候选、已确认但缺原因
        var gaps = doc.GetProperty("gaps");
        Assert.True(HasKind(gaps, "unconfirmed_downtime"));
        Assert.True(HasKind(gaps, "missing_reason"));
        var unconfirmedGap = gaps.EnumerateArray().Single(g => Text(g, "kind") == "unconfirmed_downtime");
        Assert.Equal(e4.Id, unconfirmedGap.GetProperty("eventId").GetInt64());
        Assert.Contains("OEE 报表不计入", Text(unconfirmedGap, "detail"));
        var missingReasonGap = gaps.EnumerateArray().Single(g => Text(g, "kind") == "missing_reason");
        Assert.Equal(e5.Id, missingReasonGap.GetProperty("eventId").GetInt64());
        Assert.Contains("未作推断", Text(missingReasonGap, "detail"));
        var quality = doc.GetProperty("quality");
        Assert.Equal("partial", Text(quality, "status"));
        Assert.Equal(gaps.GetArrayLength(), quality.GetProperty("gapCount").GetInt32());

        // 可验证的事件顺序：有序、带记录类型/记录 ID/原始记录链接；未确认事件不进入已验证序列
        var verified = doc.GetProperty("verifiedSequence");
        var tsList = Longs(verified, "ts");
        Assert.Equal(tsList.OrderBy(x => x).ToArray(), tsList);
        Assert.Contains(verified.EnumerateArray(), v => Text(v, "kind") == "shift_start");
        var dStart = verified.EnumerateArray().First(v => Text(v, "kind") == "downtime_start" && Text(v, "recordId") == e1.Id.ToString(CultureInfo.InvariantCulture));
        Assert.Equal("DowntimeEvent", Text(dStart, "recordType"));
        Assert.Contains("/api/oee/downtimes?", Text(dStart, "link"));
        Assert.Contains(verified.EnumerateArray(), v => Text(v, "kind") == "downtime_end" && Text(v, "recordId") == e1.Id.ToString(CultureInfo.InvariantCulture));
        Assert.Contains(verified.EnumerateArray(), v => Text(v, "kind") == "downtime_ongoing" && Text(v, "recordId") == e3.Id.ToString(CultureInfo.InvariantCulture));
        var measured = verified.EnumerateArray().Last();
        Assert.Equal("measured_to", Text(measured, "kind"));
        Assert.Equal(at, measured.GetProperty("ts").GetInt64());
        Assert.DoesNotContain(verified.EnumerateArray(), v => Text(v, "recordId") == e4.Id.ToString(CultureInfo.InvariantCulture));

        // 待检查的原因与已验证事件分开：不是结论，且带依据
        var checks = doc.GetProperty("checkCandidates").EnumerateArray().ToArray();
        Assert.NotEmpty(checks);
        var rootCause = checks.Single(c => Text(c, "topic") == "停机根因");
        Assert.Contains("机械故障-" + t, Text(rootCause, "reason"));
        Assert.Contains("不是根因结论", Text(rootCause, "basis"));
        Assert.Contains(checks, c => Text(c, "topic") == "关联报警" && Text(c, "reason").Contains("#777") && Text(c, "link") == "/alarms?focus=777");
        Assert.Contains(checks, c => Text(c, "topic") == "重复停机");
        Assert.Contains("同一停机原因", checks.Single(c => Text(c, "topic") == "重复停机").GetProperty("reason").GetString() ?? "");
        // 已验证序列只陈述记录事实：不出现“根因/待检查”措辞
        Assert.DoesNotContain(verified.EnumerateArray(), v => Text(v, "detail").Contains("根因"));

        // 原始记录链接与草稿入口
        var links = doc.GetProperty("links");
        var raw = links.GetProperty("rawRecords");
        Assert.Equal(4, raw.GetArrayLength());
        var firstRaw = raw[0];
        Assert.Equal("downtimeEvent", Text(firstRaw, "kind"));
        Assert.Equal(e1.Id.ToString(CultureInfo.InvariantCulture), Text(firstRaw, "id"));
        Assert.Contains("/oee?from=", Text(firstRaw, "uiPath"));
        Assert.Contains($"/api/oee/downtimes?from=", Text(firstRaw, "apiPath"));
        Assert.Contains($"lineId={line.Id}", Text(firstRaw, "apiPath"));
        var report = links.GetProperty("report");
        Assert.Contains($"/api/oee/analytics?from=", Text(report, "apiPath"));
        Assert.Contains($"lineId={line.Id}", Text(report, "apiPath"));
        Assert.Contains($"shiftId={shift.Id}", Text(report, "apiPath"));
        var draftLink = links.GetProperty("handoverDraft");
        Assert.Equal("POST", Text(draftLink, "method"));
        Assert.Equal("/api/handover/drafts/from-diagnosis", Text(draftLink, "path"));
        Assert.Equal("shift-downtime", Text(draftLink.GetProperty("body"), "source"));
        Assert.Equal(area, draftLink.GetProperty("body").GetProperty("areaId").GetInt32());
        Assert.Equal(at, draftLink.GetProperty("body").GetProperty("at").GetInt64());

        // ── 与对应报表核对 ──
        var from = range.GetProperty("from").GetInt64();
        var downtimes = await Json(await admin.GetAsync($"/api/oee/downtimes?from={from}&to={at}&lineId={line.Id}"));
        var rows = downtimes.EnumerateArray().ToDictionary(x => x.GetProperty("id").GetInt64());
        Assert.Equal(new[] { e1.Id, e2.Id, e3.Id, e4.Id, e5.Id }.OrderBy(x => x), rows.Keys.OrderBy(x => x));
        Assert.Equal(e1.StartTs, rows[e1.Id].GetProperty("startTs").GetInt64());
        Assert.Equal(e1.EndTs, rows[e1.Id].GetProperty("endTs").GetInt64());
        Assert.False(rows[e4.Id].GetProperty("confirmed").GetBoolean());

        var analytics = await Json(await admin.GetAsync($"/api/oee/analytics?from={from}&to={at}&lineId={line.Id}&shiftId={shift.Id}"));
        var kpi = analytics.GetProperty("kpi");
        Assert.Equal(130 * Minute, kpi.GetProperty("faultMs").GetInt64());
        Assert.Equal(20 * Minute, kpi.GetProperty("plannedDownMs").GetInt64());
        Assert.Equal(135 * Minute, kpi.GetProperty("downMs").GetInt64());
        var faults = kpi.GetProperty("faults").EnumerateArray().ToArray();
        Assert.Equal(2, faults.Length);
        Assert.Equal(e1.StartTs, faults[0].GetProperty("startTs").GetInt64());
        Assert.Equal(e1.EndTs, faults[0].GetProperty("endTs").GetInt64());
        Assert.Equal(120 * Minute, faults[0].GetProperty("ms").GetInt64());
        Assert.Equal(e3.StartTs, faults[1].GetProperty("startTs").GetInt64());
        Assert.Equal(at, faults[1].GetProperty("endTs").GetInt64());
        Assert.Equal(10 * Minute, faults[1].GetProperty("ms").GetInt64());
    }

    [Fact]
    public async Task ShiftDowntime_DataGaps_NoShift_UnconfirmedAndMissingReason_AreListedNotFabricated()
    {
        var (client, _) = await GlobalKeyAsync();
        var t = Tag();
        var at = LocalToday(14);

        // 1) 产线所在区域没有任何已启用班次 → 无法确定本班，不给结论
        var areaNoShift = await NewAreaAsync("无班次区-" + t);
        var lineNoShift = await AddLineAsync(areaNoShift, "无班次线-" + t);
        var noShift = await Json(await client.GetAsync($"/api/ai/field/shift-downtime?areaId={areaNoShift}&at={at}"));
        Assert.False(noShift.GetProperty("hasAnswer").GetBoolean());
        var noShiftAnswer = noShift.GetProperty("answer");
        Assert.False(noShiftAnswer.GetProperty("hasAnswer").GetBoolean());
        Assert.Equal(JsonValueKind.Null, noShiftAnswer.GetProperty("longest").ValueKind);
        Assert.Empty(noShiftAnswer.GetProperty("top").EnumerateArray());
        Assert.Equal(1, noShiftAnswer.GetProperty("lineCountWithoutShift").GetInt32());
        Assert.Equal("insufficient", Text(noShift.GetProperty("quality"), "status"));
        var noShiftGaps = noShift.GetProperty("gaps");
        Assert.True(HasKind(noShiftGaps, "no_shift_configured"));
        Assert.Equal(lineNoShift.Id, noShiftGaps.EnumerateArray().Single(g => Text(g, "kind") == "no_shift_configured").GetProperty("lineId").GetInt32());
        Assert.Contains(noShift.GetProperty("checkCandidates").EnumerateArray(), c => Text(c, "topic") == "班次配置");
        Assert.Contains("无法确定本班", Text(noShift, "summary"));
        Assert.Equal(JsonValueKind.Null, noShift.GetProperty("links").GetProperty("report").ValueKind);
        // 找不到任何班次时只有“诊断截止”这一条事实，没有任何停机事件
        Assert.Equal(new[] { "measured_to" }, Strings(noShift.GetProperty("verifiedSequence"), "kind"));

        // 2) 只有未确认的停机候选 → 不给结论、不编造原因，但明确列出候选
        var areaUnc = await NewAreaAsync("未确认区-" + t);
        var lineUnc = await AddLineAsync(areaUnc, "未确认线-" + t);
        var shiftUnc = await AddShiftAsync(areaUnc, "白班-" + t);
        var unc = await AddDowntimeAsync(lineUnc.Id, at - 40 * Minute, at - 10 * Minute, null, LineState.Stopped, confirmed: false, source: "alarm");
        var uncDoc = await Json(await client.GetAsync($"/api/ai/field/shift-downtime?areaId={areaUnc}&at={at}"));
        Assert.True(uncDoc.GetProperty("hasAnswer").GetBoolean()); // 有班次窗口，可以回答“本班没有已确认停机”
        var uncAnswer = uncDoc.GetProperty("answer");
        Assert.Equal(JsonValueKind.Null, uncAnswer.GetProperty("longest").ValueKind);
        Assert.Equal(0, uncAnswer.GetProperty("confirmedEventCount").GetInt32());
        Assert.Equal(1, uncAnswer.GetProperty("unconfirmedEventCount").GetInt32());
        Assert.Contains("没有已确认的停机事件", Text(uncDoc, "summary"));
        Assert.Contains("未确认停机候选未计入", Text(uncDoc, "summary"));
        Assert.True(HasKind(uncDoc.GetProperty("gaps"), "unconfirmed_downtime"));
        Assert.Equal(unc.Id, uncDoc.GetProperty("gaps").EnumerateArray().Single(g => Text(g, "kind") == "unconfirmed_downtime").GetProperty("eventId").GetInt64());
        Assert.Contains(uncDoc.GetProperty("checkCandidates").EnumerateArray(), c => Text(c, "topic") == "未确认停机");
        Assert.DoesNotContain(uncDoc.GetProperty("verifiedSequence").EnumerateArray(), v => Text(v, "kind").StartsWith("downtime", StringComparison.Ordinal));
        Assert.Equal("partial", Text(uncDoc.GetProperty("quality"), "status"));
        Assert.Equal(shiftUnc.Id, uncDoc.GetProperty("timeRange").GetProperty("shiftId").GetInt32());

        // 3) 已确认但未填写原因 / 原因已删除 → 计入停机时长，缺口写明“原因未知（未作推断）”，不编造原因
        var areaNoReason = await NewAreaAsync("缺原因区-" + t);
        var lineNoReason = await AddLineAsync(areaNoReason, "缺原因线-" + t);
        await AddShiftAsync(areaNoReason, "白班-" + t);
        var eNull = await AddDowntimeAsync(lineNoReason.Id, at - 30 * Minute, at - 18 * Minute, null, LineState.Stopped);
        var eGone = await AddDowntimeAsync(lineNoReason.Id, at - 60 * Minute, at - 55 * Minute, 987_654, LineState.Fault);
        var nrDoc = await Json(await client.GetAsync($"/api/ai/field/shift-downtime?areaId={areaNoReason}&at={at}&top=1"));
        var nrAnswer = nrDoc.GetProperty("answer");
        var nrLongest = nrAnswer.GetProperty("longest");
        Assert.Equal(eNull.Id, nrLongest.GetProperty("eventId").GetInt64());
        Assert.Equal(12 * Minute, nrLongest.GetProperty("durationMs").GetInt64());
        Assert.Equal(JsonValueKind.Null, nrLongest.GetProperty("reasonId").ValueKind);
        Assert.Equal(JsonValueKind.Null, nrLongest.GetProperty("reasonName").ValueKind);
        Assert.False(nrLongest.GetProperty("isPlanned").GetBoolean());
        Assert.Equal(JsonValueKind.Null, nrLongest.GetProperty("lossCategory").ValueKind);
        Assert.Single(nrAnswer.GetProperty("top").EnumerateArray()); // top=1 生效
        Assert.Equal(2, nrAnswer.GetProperty("confirmedEventCount").GetInt32());
        var nrGaps = nrDoc.GetProperty("gaps");
        Assert.Equal(2, nrGaps.EnumerateArray().Count(g => Text(g, "kind") == "missing_reason"));
        var nullGap = nrGaps.EnumerateArray().Single(g => Text(g, "kind") == "missing_reason" && g.GetProperty("eventId").GetInt64() == eNull.Id);
        Assert.Contains("未填写停机原因", Text(nullGap, "detail"));
        Assert.Contains("未作推断", Text(nullGap, "detail"));
        var goneGap = nrGaps.EnumerateArray().Single(g => Text(g, "kind") == "missing_reason" && g.GetProperty("eventId").GetInt64() == eGone.Id);
        Assert.Contains("不存在或已删除", Text(goneGap, "detail"));
        Assert.Contains(nrDoc.GetProperty("checkCandidates").EnumerateArray(), c => Text(c, "topic") == "停机原因" && Text(c, "reason").Contains("补录"));
        Assert.DoesNotContain(nrDoc.GetProperty("checkCandidates").EnumerateArray(), c => Text(c, "topic") == "停机根因");
        Assert.Contains("未填写原因", Text(nrDoc, "summary"));
        Assert.Contains(nrDoc.GetProperty("verifiedSequence").EnumerateArray(), v => Text(v, "title").Contains("未填写原因"));

        // 4) 参数校验：非法 lineId → 400；不存在的产线/班次 → 404
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/ai/field/shift-downtime?lineId=0")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/ai/field/shift-downtime?lineId=999999")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/ai/field/shift-downtime?shiftId=999999&at={at}")).StatusCode);
    }

    // ════════════════════════════════════════════════════════════════════════════
    // 二、这次报警发生前后五分钟
    // ════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task AlarmContext_ClearAnswer_ShowsLifecycleSignalsQualityGaps_AndRuleTextOnlyAsCheckCandidate()
    {
        var (client, _) = await GlobalKeyAsync();
        var admin = await _site.ClientAsync("admin");
        var t = Tag();
        var device = await AddDeviceAsync(_site.AreaA, "报警诊断设备-" + t);
        var primary = await AddTagAsync(device, "炉温-" + t);
        var secondary = await AddTagAsync(device, "压力-" + t);
        var rule = await AddRuleAsync(primary, "可能冷却水不足", "检查冷却泵与阀门", "炉温超温报警");
        var t0 = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 2 * Hour;
        var alarm = await AddAlarmAsync(new AlarmEvent
        {
            TagId = primary, DeviceId = device, RuleId = rule.Id, Message = "炉温超温报警-" + t, Level = AlarmLevel.Critical, Value = 95.3,
            StartTs = t0, EndTs = t0 + 5 * Minute, AckTs = t0 + Minute, AckUser = "opA", EndReason = "恢复正常"
        });
        var related = await AddAlarmAsync(new AlarmEvent
        {
            TagId = secondary, DeviceId = device, Message = "压力低报警-" + t, Level = AlarmLevel.Warning, Value = 0.2,
            StartTs = t0 + 2 * Minute, EndTs = t0 + 4 * Minute
        });
        // 报警监控缺口：窗口内丢失 3 条边沿
        await using (var rt = await RuntimeFactory.CreateDbContextAsync())
        {
            rt.AlarmMonitoringGaps.Add(new AlarmMonitoringGap
            {
                StartTs = t0 + Minute, EndTs = t0 + 2 * Minute, Reason = "订阅断开-" + t, LostEdges = 3,
                AreaIds = _site.AreaA.ToString(CultureInfo.InvariantCulture), Detail = "边缘丢失"
            });
            await rt.SaveChangesAsync();
        }
        // 历史采样：每 30 秒一个点；[t0, t0+60s] 三个非 Good 点；(t0+2m, t0+5m) 缺 3 分钟
        var from = t0 - 5 * Minute;
        var to = t0 + 10 * Minute;
        var samples = new List<HistoryValue>();
        for (var ts = from; ts <= to; ts += 30_000)
        {
            if (ts > t0 + 2 * Minute && ts < t0 + 5 * Minute) continue;
            var bad = ts >= t0 && ts <= t0 + Minute;
            var value = ts < t0 ? 70 + (ts - from) / 30_000.0 : 85 + (ts - t0) / Minute;
            samples.Add(new HistoryValue(primary, ts, value, bad ? TagQuality.Bad : TagQuality.Good));
        }
        await Services.GetRequiredService<IHistoryStore>().WriteRawAsync(samples, default);

        var doc = await Json(await client.GetAsync($"/api/ai/field/alarm-context?alarmId={alarm.Id}&windowMinutes=5"));
        Assert.Equal("alarm-context", Text(doc, "diagnosis"));
        Assert.True(doc.GetProperty("hasAnswer").GetBoolean());

        // 时间范围：报警开始前 5 分钟 → 报警结束后 5 分钟
        var range = doc.GetProperty("timeRange");
        Assert.Equal(from, range.GetProperty("from").GetInt64());
        Assert.Equal(to, range.GetProperty("to").GetInt64());
        Assert.Equal(t0, range.GetProperty("anchorTs").GetInt64());
        Assert.Equal(5, range.GetProperty("windowMinutes").GetInt32());

        // 告警本体与设备
        var answer = doc.GetProperty("answer");
        Assert.Equal(5, answer.GetProperty("windowMinutes").GetInt32());
        var item = answer.GetProperty("alarm");
        Assert.Equal(alarm.Id, item.GetProperty("id").GetInt32());
        Assert.True(item.GetProperty("isPrimary").GetBoolean());
        Assert.Equal("Normal", Text(item, "state"));
        Assert.Equal("Critical", Text(item, "level"));
        Assert.Equal("炉温超温报警-" + t, Text(item, "message"));
        Assert.Equal("可能冷却水不足", Text(item, "cause"));
        Assert.Equal("检查冷却泵与阀门", Text(item, "action"));
        Assert.Equal($"/alarms?focus={alarm.Id}", Text(item, "uiPath"));
        Assert.Equal($"/api/alarms/{alarm.Id}/timeline", Text(item, "apiPath"));
        var dev = Assert.Single(doc.GetProperty("devices").EnumerateArray());
        Assert.Equal(device, dev.GetProperty("id").GetInt32());
        Assert.Equal("alarmSourceDevice", Text(dev, "role"));

        // 相关报警（窗口重叠、可见、非本报警）
        var rel = Assert.Single(doc.GetProperty("relatedAlarms").EnumerateArray());
        Assert.Equal(related.Id, rel.GetProperty("id").GetInt32());
        Assert.False(rel.GetProperty("isPrimary").GetBoolean());
        Assert.Equal("压力低报警-" + t, Text(rel, "message"));

        // 信号与质量统计（与历史查询服务的结果一致）
        var signals = doc.GetProperty("signals").EnumerateArray().ToArray();
        Assert.Equal(2, signals.Length);
        var sig = signals.Single(s => s.GetProperty("tagId").GetInt32() == primary);
        Assert.True(sig.GetProperty("isPrimary").GetBoolean());
        Assert.Equal(26, sig.GetProperty("samples").GetInt32());
        Assert.Equal(23, sig.GetProperty("goodSamples").GetInt32());
        Assert.Equal(3, sig.GetProperty("badSamples").GetInt32());
        Assert.Equal(0, sig.GetProperty("simulatedSamples").GetInt32());
        Assert.Equal(70, sig.GetProperty("min").GetDouble(), 3);
        Assert.Equal(95, sig.GetProperty("max").GetDouble(), 3);
        Assert.Equal(70, sig.GetProperty("firstValue").GetDouble(), 3);
        Assert.Equal(95, sig.GetProperty("lastValue").GetDouble(), 3);
        Assert.True(sig.GetProperty("hasData").GetBoolean());
        Assert.Contains("/trends?tagId=", Text(sig, "uiPath"));
        Assert.Contains("/api/history?tagIds=", Text(sig, "apiPath"));
        var sigSecondary = signals.Single(s => s.GetProperty("tagId").GetInt32() == secondary);
        Assert.False(sigSecondary.GetProperty("hasData").GetBoolean());
        var hq = Services.GetRequiredService<HistoryQueryService>();
        var direct = await hq.QueryRawExactResultAsync(new[] { primary }, from, to, default);
        Assert.Equal(direct.Series.Single().Points.Count, sig.GetProperty("samples").GetInt32());

        // 数据缺口：非 Good 区间、缺失区间、同设备无数据测点、报警监控缺口
        var gaps = doc.GetProperty("gaps");
        var badGap = gaps.EnumerateArray().Single(g => Text(g, "kind") == "bad_quality" && g.GetProperty("tagId").GetInt32() == primary);
        Assert.Equal(t0, badGap.GetProperty("from").GetInt64());
        Assert.Equal(t0 + 90_000, badGap.GetProperty("to").GetInt64());
        var missingGap = gaps.EnumerateArray().Single(g => Text(g, "kind") == "missing_history" && g.GetProperty("tagId").GetInt32() == primary);
        Assert.Equal(t0 + 2 * Minute, missingGap.GetProperty("from").GetInt64());
        Assert.Equal(t0 + 5 * Minute, missingGap.GetProperty("to").GetInt64());
        Assert.Contains(gaps.EnumerateArray(), g => Text(g, "kind") == "missing_history" && g.GetProperty("tagId").GetInt32() == secondary);
        var monitorGap = gaps.EnumerateArray().Single(g => Text(g, "kind") == "alarm_monitoring_gap");
        Assert.Contains("订阅断开-" + t, Text(monitorGap, "detail"));
        Assert.Contains("丢失边沿 3 条", Text(monitorGap, "detail"));
        Assert.Equal(t0 + Minute, monitorGap.GetProperty("from").GetInt64());
        Assert.Equal(t0 + 2 * Minute, monitorGap.GetProperty("to").GetInt64());
        Assert.False(HasKind(gaps, "alarm_rule_missing"));
        Assert.False(HasKind(gaps, "alarm_still_active"));
        var quality = doc.GetProperty("quality");
        Assert.Equal("partial", Text(quality, "status"));
        Assert.Equal(gaps.GetArrayLength(), quality.GetProperty("gapCount").GetInt32());
        var qt = quality.GetProperty("tags").EnumerateArray().Single(x => x.GetProperty("tagId").GetInt32() == primary);
        Assert.Equal(26, qt.GetProperty("samples").GetInt32());
        Assert.Equal(23, qt.GetProperty("goodSamples").GetInt32());
        Assert.Equal(3, qt.GetProperty("badSamples").GetInt32());

        // 可验证事件顺序：触发 → 确认、相关报警触发/恢复、主测点质量变化
        var verified = doc.GetProperty("verifiedSequence");
        var tsList = Longs(verified, "ts");
        Assert.Equal(tsList.OrderBy(x => x).ToArray(), tsList);
        var raised = verified.EnumerateArray().Single(v => Text(v, "kind") == "alarm_raised");
        Assert.Equal(t0, raised.GetProperty("ts").GetInt64());
        Assert.Equal("AlarmEvent", Text(raised, "recordType"));
        Assert.Equal(alarm.Id.ToString(CultureInfo.InvariantCulture), Text(raised, "recordId"));
        Assert.Equal($"/api/alarms/{alarm.Id}/timeline", Text(raised, "link"));
        Assert.Contains(verified.EnumerateArray(), v => Text(v, "kind") == "alarm_acked" && v.GetProperty("ts").GetInt64() == t0 + Minute);
        Assert.Contains(verified.EnumerateArray(), v => Text(v, "kind") == "alarm_recovered" && v.GetProperty("ts").GetInt64() == t0 + 5 * Minute);
        Assert.Contains(verified.EnumerateArray(), v => Text(v, "kind") == "related_alarm_raised" && Text(v, "recordId") == related.Id.ToString(CultureInfo.InvariantCulture));
        Assert.Contains(verified.EnumerateArray(), v => Text(v, "kind") == "related_alarm_recovered" && Text(v, "recordId") == related.Id.ToString(CultureInfo.InvariantCulture));
        Assert.Equal(2, verified.EnumerateArray().Count(v => Text(v, "kind") == "quality_change"));
        // 规则里的原因/处置只出现在待检查项，不出现在已验证事件里
        Assert.DoesNotContain(verified.EnumerateArray(), v => Text(v, "detail").Contains("冷却水不足") || Text(v, "detail").Contains("冷却泵"));

        var checks = doc.GetProperty("checkCandidates").EnumerateArray().ToArray();
        var causeCheck = checks.Single(c => Text(c, "topic") == "报警原因");
        Assert.Equal("可能冷却水不足", Text(causeCheck, "reason"));
        Assert.Contains("配置文本", Text(causeCheck, "basis"));
        Assert.Contains("不是已验证结论", Text(causeCheck, "basis"));
        Assert.Equal("AlarmRule", Text(causeCheck, "recordType"));
        var actionCheck = checks.Single(c => Text(c, "topic") == "处置建议");
        Assert.Equal("检查冷却泵与阀门", Text(actionCheck, "reason"));
        Assert.Contains(checks, c => Text(c, "topic") == "报警关联性" && Text(c, "reason").Contains("压力低报警-" + t));
        Assert.Contains(checks, c => Text(c, "topic") == "数据质量");
        Assert.DoesNotContain(checks, c => Text(c, "topic") == "数据采集"); // 主测点有数据，不提示采集问题

        // 链接与草稿入口
        var links = doc.GetProperty("links");
        var rawAlarm = links.GetProperty("rawRecords")[0];
        Assert.Equal("alarmEvent", Text(rawAlarm, "kind"));
        Assert.Equal(alarm.Id.ToString(CultureInfo.InvariantCulture), Text(rawAlarm, "id"));
        Assert.Equal($"/alarms?focus={alarm.Id}", Text(rawAlarm, "uiPath"));
        Assert.Equal($"/api/alarms/{alarm.Id}/timeline", Text(rawAlarm, "apiPath"));
        Assert.Contains(links.GetProperty("rawRecords").EnumerateArray(), l => Text(l, "kind") == "tagHistory" && Text(l, "id") == primary.ToString(CultureInfo.InvariantCulture));
        Assert.Equal($"/api/alarms/page?from={from}&to={to}&limit=50", Text(links.GetProperty("report"), "apiPath"));
        var draft = links.GetProperty("handoverDraft");
        Assert.Equal("alarm-context", Text(draft.GetProperty("body"), "source"));
        Assert.Equal(alarm.Id, draft.GetProperty("body").GetProperty("alarmId").GetInt32());
        Assert.Equal(5, draft.GetProperty("body").GetProperty("windowMinutes").GetInt32());

        // 与原始记录接口核对：报警时间线可打开，历史采样点与诊断一致
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/alarms/{alarm.Id}/timeline")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/history?tagIds={primary}&from={from}&to={to}&resolution=Raw")).StatusCode);
    }

    [Fact]
    public async Task AlarmContext_DataGaps_ActiveAlarmWithoutRuleOrHistory_ListsGapsWithoutFabrication()
    {
        var (client, _) = await GlobalKeyAsync();
        var t = Tag();
        var device = await AddDeviceAsync(_site.AreaA, "无规则设备-" + t);
        var tag = await AddTagAsync(device, "无数据测点-" + t);
        var start = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - Day;
        var alarm = await AddAlarmAsync(new AlarmEvent
        {
            TagId = tag, DeviceId = device, Message = "无名报警-" + t, Level = AlarmLevel.Critical, Value = 1, StartTs = start
        });

        var doc = await Json(await client.GetAsync($"/api/ai/field/alarm-context?alarmId={alarm.Id}"));
        Assert.Equal("alarm-context", Text(doc, "diagnosis"));
        Assert.True(doc.GetProperty("hasAnswer").GetBoolean());
        // 未恢复：窗口截至 开始 + 5 分钟
        var range = doc.GetProperty("timeRange");
        Assert.Equal(start - 5 * Minute, range.GetProperty("from").GetInt64());
        Assert.Equal(start + 5 * Minute, range.GetProperty("to").GetInt64());
        Assert.Equal("Unack", Text(doc.GetProperty("answer").GetProperty("alarm"), "state"));

        var gaps = doc.GetProperty("gaps");
        Assert.True(HasKind(gaps, "alarm_still_active"));
        Assert.True(HasKind(gaps, "alarm_rule_missing"));
        Assert.True(HasKind(gaps, "missing_history"));
        var missing = gaps.EnumerateArray().Single(g => Text(g, "kind") == "missing_history");
        Assert.Equal(tag, missing.GetProperty("tagId").GetInt32());
        Assert.Equal(start - 5 * Minute, missing.GetProperty("from").GetInt64());
        Assert.Equal(start + 5 * Minute, missing.GetProperty("to").GetInt64());
        Assert.Equal("partial", Text(doc.GetProperty("quality"), "status"));
        Assert.Equal(gaps.GetArrayLength(), doc.GetProperty("quality").GetProperty("gapCount").GetInt32());

        var sig = Assert.Single(doc.GetProperty("signals").EnumerateArray());
        Assert.Equal(0, sig.GetProperty("samples").GetInt32());
        Assert.False(sig.GetProperty("hasData").GetBoolean());
        Assert.True(HasKind(sig.GetProperty("qualityGaps"), "missing_history"));

        // 没有规则、没有数据：待检查项只给出“去查什么”，不编造原因
        var checks = doc.GetProperty("checkCandidates").EnumerateArray().ToArray();
        var cause = checks.Single(c => Text(c, "topic") == "报警原因");
        Assert.Contains("未作原因推断", Text(cause, "basis"));
        Assert.Contains("无报警规则说明可参考", Text(cause, "reason"));
        Assert.Contains(checks, c => Text(c, "topic") == "数据采集");
        Assert.Contains("仍未恢复", Text(doc, "summary"));
        Assert.Contains("数据缺口", Text(doc, "summary"));
        Assert.Equal("AlarmEvent", Text(doc.GetProperty("verifiedSequence").EnumerateArray().Single(v => Text(v, "kind") == "alarm_raised"), "recordType"));

        // 参数校验
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/ai/field/alarm-context")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/ai/field/alarm-context?alarmId=0")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/ai/field/alarm-context?alarmId=999999")).StatusCode);
    }

    // ════════════════════════════════════════════════════════════════════════════
    // 三、这个 SN 为什么判 NG
    // ════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task SnNg_ClearAnswer_ExplainsFailedFieldsAndInspectionItems_AndMatchesRecords()
    {
        var (client, _) = await GlobalKeyAsync();
        var admin = await _site.ClientAsync("admin");
        var t = Tag();
        var sn = "SN-NG-" + t;
        var device = await AddDeviceAsync(_site.AreaA, "追溯工位设备-" + t);
        var tagJudge = await AddTagAsync(device, "判定测点-" + t);
        var tagLen = await AddTagAsync(device, "长度测点-" + t);
        var job = await AddJobAsync("终检工位-" + t,
            new TraceabilityField("判定", tagJudge, new TraceabilityOutcomeMapping(1, 2)),
            new TraceabilityField("长度", tagLen, new TraceabilityOutcomeMapping(1, 2)));

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var r1 = await AddTraceRecordAsync(job.Id, job.Name, _site.AreaA, sn, now - Hour, TraceabilityOutcome.Failed, new[]
        {
            new TraceabilityValue("判定", tagJudge, 2, "", TraceabilityOutcome.Failed, now - Hour),
            new TraceabilityValue("长度", tagLen, 12.5, "mm", TraceabilityOutcome.Passed, now - Hour)
        });
        var r2 = await AddTraceRecordAsync(job.Id, job.Name, _site.AreaA, sn, now - 20 * Minute, TraceabilityOutcome.Passed, new[]
        {
            new TraceabilityValue("判定", tagJudge, 1, "", TraceabilityOutcome.Passed, now - 20 * Minute),
            new TraceabilityValue("长度", tagLen, 10, "mm", TraceabilityOutcome.Passed, now - 20 * Minute)
        }, TraceabilityRunKind.Retest);

        int defectId;
        await using (var db = await ConfigFactory.CreateDbContextAsync())
        {
            var defect = new QualityDefectCode { Code = "D-SIZE-" + t, Name = "尺寸超差-" + t, Category = "尺寸", Enabled = true };
            db.QualityDefectCodes.Add(defect);
            await db.SaveChangesAsync();
            defectId = defect.Id;
        }
        QualityInspection inspection;
        await using (var rt = await RuntimeFactory.CreateDbContextAsync())
        {
            inspection = new QualityInspection
            {
                Sn = sn, BatchNo = "B1", Product = "P1", AreaId = _site.AreaA, DeviceId = device, Result = QualityResult.Failed,
                DefectCodeId = defectId, Inspector = "质检员甲", Ts = now - 15 * Minute, Note = "首件不合格"
            };
            rt.QualityInspections.Add(inspection);
            await rt.SaveChangesAsync();
            rt.QualityInspectionItems.AddRange(
                new QualityInspectionItem { InspectionId = inspection.Id, Seq = 1, Name = "长度", Unit = "mm", Nominal = 10, LowerTolerance = 9, UpperTolerance = 11, MeasuredValue = 12.5, Passed = false },
                new QualityInspectionItem { InspectionId = inspection.Id, Seq = 2, Name = "外观", Unit = "", Passed = true });
            await rt.SaveChangesAsync();
        }

        var doc = await Json(await client.GetAsync($"/api/ai/field/sn-ng?sn={sn}"));
        Assert.Equal("sn-ng", Text(doc, "diagnosis"));
        Assert.True(doc.GetProperty("hasAnswer").GetBoolean());
        var range = doc.GetProperty("timeRange");
        Assert.True(range.GetProperty("to").GetInt64() >= now);
        Assert.Equal(range.GetProperty("to").GetInt64() - 30 * Day, range.GetProperty("from").GetInt64());

        var answer = doc.GetProperty("answer");
        Assert.Equal("ng", Text(answer, "verdict"));
        Assert.Equal(2, answer.GetProperty("recordCount").GetInt32());
        Assert.Equal(1, answer.GetProperty("failedFieldCount").GetInt32());

        // 判 NG 的直接证据：最新 Failed 采集记录的字段级判定
        var target = answer.GetProperty("targetRecord");
        Assert.Equal(r1.Id, target.GetProperty("id").GetInt64());
        Assert.Equal("capture", Text(target, "source"));
        Assert.Equal("Failed", Text(target, "outcome"));
        Assert.Equal("Normal", Text(target, "runKind"));
        var failedFields = target.GetProperty("failedFields").EnumerateArray().ToArray();
        var ff = Assert.Single(failedFields);
        Assert.Equal("判定", Text(ff, "name"));
        Assert.Equal(2, ff.GetProperty("value").GetDouble(), 3);
        Assert.Equal(2, ff.GetProperty("failValue").GetDouble(), 3);
        Assert.Equal(1, ff.GetProperty("passValue").GetDouble(), 3);
        Assert.Equal("Failed", Text(ff, "outcome"));
        Assert.Equal("判定测点-" + t, Text(ff, "tagName"));
        Assert.Contains("FailValue=2", Text(ff, "explanation"));
        Assert.Contains("PassValue=1", Text(ff, "explanation"));
        var lenField = target.GetProperty("fields").EnumerateArray().Single(f => Text(f, "name") == "长度");
        Assert.Equal("Passed", Text(lenField, "outcome"));
        Assert.Contains("PassValue=1", Text(lenField, "explanation"));
        Assert.Contains($"/traceability?sn={Uri.EscapeDataString(sn)}", Text(target, "uiPath"));
        Assert.Contains("/api/traceability/records?sn=", Text(target, "apiPath"));

        // 质检单：不合格项给出实测值与上下限
        var failedInspection = answer.GetProperty("failedInspection");
        Assert.Equal(inspection.Id, failedInspection.GetProperty("id").GetInt32());
        Assert.Equal("Failed", Text(failedInspection, "result"));
        Assert.Equal("尺寸超差-" + t, Text(failedInspection, "defectName"));
        var fi = Assert.Single(failedInspection.GetProperty("failedItems").EnumerateArray());
        Assert.Equal("长度", Text(fi, "name"));
        Assert.Equal(12.5, fi.GetProperty("measuredValue").GetDouble(), 3);
        Assert.False(fi.GetProperty("passed").GetBoolean());
        Assert.Contains("高于上限 11", Text(fi, "explanation"));
        Assert.Contains("12.5", Text(fi, "explanation"));
        Assert.Single(answer.GetProperty("inspections").EnumerateArray());

        // 可验证的事件顺序：采集（Failed、Retest Passed）+ 质检，按时间升序
        var verified = doc.GetProperty("verifiedSequence");
        var tsList = Longs(verified, "ts");
        Assert.Equal(tsList.OrderBy(x => x).ToArray(), tsList);
        var captures = verified.EnumerateArray().Where(v => Text(v, "kind") == "capture").ToArray();
        Assert.Equal(2, captures.Length);
        Assert.Equal(r1.Id.ToString(CultureInfo.InvariantCulture), Text(captures[0], "recordId"));
        Assert.Equal("TraceabilityRecord", Text(captures[0], "recordType"));
        Assert.Contains("不合格（Failed）", Text(captures[0], "title"));
        Assert.Equal(r2.Id.ToString(CultureInfo.InvariantCulture), Text(captures[1], "recordId"));
        Assert.Contains("合格（Passed）", Text(captures[1], "title"));
        Assert.Contains("Retest", Text(captures[1], "detail"));
        var qEvent = verified.EnumerateArray().Single(v => Text(v, "kind") == "quality_inspection");
        Assert.Equal("QualityInspection", Text(qEvent, "recordType"));
        Assert.Equal(inspection.Id.ToString(CultureInfo.InvariantCulture), Text(qEvent, "recordId"));

        // 待检查的原因：字段级判定是已验证事实，具体根因留给现场
        var checks = doc.GetProperty("checkCandidates").EnumerateArray().ToArray();
        var fieldCheck = checks.Single(c => Text(c, "topic") == "字段判定：判定");
        Assert.Contains("FailValue=2", Text(fieldCheck, "reason"));
        Assert.Contains("判定测点-" + t, Text(fieldCheck, "reason"));
        Assert.Contains("已验证事实", Text(fieldCheck, "basis"));
        Assert.Contains("具体根因需现场核查", Text(fieldCheck, "basis"));
        Assert.Contains("/trends?tagId=", Text(fieldCheck, "link"));
        var inspCheck = checks.Single(c => Text(c, "topic") == "质检不合格项：长度");
        Assert.Contains("高于上限 11", Text(inspCheck, "reason"));
        Assert.Equal("QualityInspection", Text(inspCheck, "recordType"));
        Assert.DoesNotContain(checks, c => Text(c, "topic") == "NG 判定依据"); // 有 Failed 字段时不需要“缺字段判定依据”提示

        // 记录完整：无数据缺口
        Assert.Equal(0, doc.GetProperty("gaps").GetArrayLength());
        Assert.Equal("complete", Text(doc.GetProperty("quality"), "status"));

        // 设备与链接
        Assert.Contains(doc.GetProperty("devices").EnumerateArray(), d => d.GetProperty("id").GetInt32() == device && Text(d, "role") == "traceabilityJobDevice");
        var raw = doc.GetProperty("links").GetProperty("rawRecords").EnumerateArray().ToArray();
        Assert.Equal("traceabilityRecord", Text(raw[0], "kind"));
        Assert.Equal(r1.Id.ToString(CultureInfo.InvariantCulture), Text(raw[0], "id"));
        Assert.Contains(raw, l => Text(l, "kind") == "traceabilityRecord" && Text(l, "id") == r2.Id.ToString(CultureInfo.InvariantCulture));
        Assert.Contains(raw, l => Text(l, "kind") == "qualityInspection" && Text(l, "id") == inspection.Id.ToString(CultureInfo.InvariantCulture));
        Assert.Equal($"/api/quality/inspections?sn={Uri.EscapeDataString(sn)}", Text(doc.GetProperty("links").GetProperty("report"), "apiPath"));
        var draftBody = doc.GetProperty("links").GetProperty("handoverDraft").GetProperty("body");
        Assert.Equal("sn-ng", Text(draftBody, "source"));
        Assert.Equal(sn, Text(draftBody, "sn"));
        Assert.False(draftBody.TryGetProperty("jobId", out _)); // 未指定 jobId 时草稿入参不带 jobId

        // ── 与对应报表核对 ──
        var page = await Json(await admin.GetAsync($"/api/traceability/records?sn={sn}&page=1&pageSize=20"));
        Assert.Equal(2, page.GetProperty("total").GetInt32());
        var pageIds = page.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetInt64()).ToArray();
        Assert.Contains(r1.Id, pageIds);
        Assert.Contains(r2.Id, pageIds);
        var inspections = await Json(await admin.GetAsync($"/api/quality/inspections?sn={sn}&allTime=true"));
        var list = inspections.ValueKind == JsonValueKind.Array ? inspections : inspections.GetProperty("items");
        Assert.Contains(list.EnumerateArray(), x => x.GetProperty("id").GetInt32() == inspection.Id);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/quality/inspections/{inspection.Id}/context")).StatusCode);
    }

    [Fact]
    public async Task SnNg_DataGaps_NoRecord_FailedAttempt_FailedWithoutField_NotEvaluated_AndPassed()
    {
        var (client, _) = await GlobalKeyAsync();
        var t = Tag();
        var device = await AddDeviceAsync(_site.AreaA, "追溯补录设备-" + t);
        var tagJudge = await AddTagAsync(device, "判定测点B-" + t);
        var tagLen = await AddTagAsync(device, "长度测点B-" + t);
        var job = await AddJobAsync("补录工位-" + t,
            new TraceabilityField("判定", tagJudge, new TraceabilityOutcomeMapping(1, 2)),
            new TraceabilityField("长度", tagLen, new TraceabilityOutcomeMapping(1, 2)));
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        // 1) 没有任何记录 → verdict=no_record，明确列出缺口，不推测原因
        var snNone = "SN-NONE-" + t;
        var none = await Json(await client.GetAsync($"/api/ai/field/sn-ng?sn={snNone}"));
        var noneAnswer = none.GetProperty("answer");
        Assert.Equal("no_record", Text(noneAnswer, "verdict"));
        Assert.False(none.GetProperty("hasAnswer").GetBoolean());
        Assert.False(noneAnswer.GetProperty("hasAnswer").GetBoolean());
        Assert.Equal(JsonValueKind.Null, noneAnswer.GetProperty("targetRecord").ValueKind);
        Assert.Equal(0, noneAnswer.GetProperty("recordCount").GetInt32());
        Assert.Equal("insufficient", Text(none.GetProperty("quality"), "status"));
        Assert.True(HasKind(none.GetProperty("gaps"), "no_record"));
        Assert.False(HasKind(none.GetProperty("gaps"), "partial_area_visibility")); // 全局密钥可见全部区域
        Assert.Contains(none.GetProperty("checkCandidates").EnumerateArray(), c => Text(c, "topic") == "记录缺失" && Text(c, "reason").Contains("SN 是否正确"));
        Assert.Contains("没有找到", Text(none, "summary"));
        Assert.Empty(none.GetProperty("verifiedSequence").EnumerateArray());
        Assert.Empty(none.GetProperty("checkCandidates").EnumerateArray().Where(c => Text(c, "topic").StartsWith("字段判定", StringComparison.Ordinal)));
        Assert.Equal(0, none.GetProperty("gaps").EnumerateArray().Count(g => Text(g, "kind") == "no_record" && Text(g, "detail").Contains("不存在")));
        Assert.Contains(snNone, Text(none, "summary"));

        // 2) 只有失败采集尝试 → 缺口 + 待检查项引用原始错误信息（不编造）
        var snAttempt = "SN-ATT-" + t;
        await using (var rt = await RuntimeFactory.CreateDbContextAsync())
        {
            rt.TraceabilityAttempts.Add(new TraceabilityAttempt
            {
                Id = Guid.NewGuid(), JobId = job.Id, JobName = job.Name, AreaId = _site.AreaA, DeviceId = device, Sn = snAttempt,
                StartedTs = now - 5 * Minute, Reply = 1, FailureKind = TraceabilityFailureKind.ReadFailed, Error = "读取判定测点超时"
            });
            await rt.SaveChangesAsync();
        }
        var attempt = await Json(await client.GetAsync($"/api/ai/field/sn-ng?sn={snAttempt}"));
        Assert.Equal("no_record", Text(attempt.GetProperty("answer"), "verdict"));
        Assert.True(HasKind(attempt.GetProperty("gaps"), "no_record"));
        var failedEvent = attempt.GetProperty("verifiedSequence").EnumerateArray().Single(v => Text(v, "kind") == "capture_failed");
        Assert.Contains("读取判定测点超时", Text(failedEvent, "detail"));
        Assert.Equal("TraceabilityAttempt", Text(failedEvent, "recordType"));
        var attemptCheck = attempt.GetProperty("checkCandidates").EnumerateArray().Single(c => Text(c, "topic") == "采集失败");
        Assert.Contains("读取判定测点超时", Text(attemptCheck, "reason"));
        Assert.Contains("FailureKind=ReadFailed", Text(attemptCheck, "basis"));
        Assert.Contains("采集尝试记录", Text(attempt, "summary"));

        // 3) 采集记录判 Failed 但字段级没有 Failed 项 → 列出缺口，不编造是哪个字段导致
        var snNoField = "SN-NOFIELD-" + t;
        var rNoField = await AddTraceRecordAsync(job.Id, job.Name, _site.AreaA, snNoField, now - 10 * Minute, TraceabilityOutcome.Failed, new[]
        {
            new TraceabilityValue("判定", tagJudge, 1, "", TraceabilityOutcome.Passed, now - 10 * Minute),
            new TraceabilityValue("长度", tagLen, 10, "mm", TraceabilityOutcome.Passed, now - 10 * Minute)
        });
        var noField = await Json(await client.GetAsync($"/api/ai/field/sn-ng?sn={snNoField}"));
        var nfAnswer = noField.GetProperty("answer");
        Assert.Equal("ng", Text(nfAnswer, "verdict"));
        Assert.Equal(rNoField.Id, nfAnswer.GetProperty("targetRecord").GetProperty("id").GetInt64());
        Assert.Empty(nfAnswer.GetProperty("targetRecord").GetProperty("failedFields").EnumerateArray());
        Assert.Equal(0, nfAnswer.GetProperty("failedFieldCount").GetInt32());
        Assert.True(HasKind(noField.GetProperty("gaps"), "failed_without_failed_field"));
        var nfChecks = noField.GetProperty("checkCandidates").EnumerateArray().ToArray();
        Assert.Contains(nfChecks, c => Text(c, "topic") == "NG 判定依据" && Text(c, "basis").Contains("未推断原因"));
        Assert.DoesNotContain(nfChecks, c => Text(c, "topic").StartsWith("字段判定", StringComparison.Ordinal));
        Assert.Contains("字段级没有 Failed 项", Text(noField, "summary"));
        Assert.Equal("partial", Text(noField.GetProperty("quality"), "status"));

        // 4) 未评价（NotEvaluated）→ 不算 NG，不解释成 NG
        var snNe = "SN-NE-" + t;
        await AddTraceRecordAsync(job.Id, job.Name, _site.AreaA, snNe, now - 8 * Minute, TraceabilityOutcome.NotEvaluated, new[]
        {
            new TraceabilityValue("判定", tagJudge, 1, "", null, now - 8 * Minute)
        });
        var ne = await Json(await client.GetAsync($"/api/ai/field/sn-ng?sn={snNe}"));
        Assert.Equal("not_judged", Text(ne.GetProperty("answer"), "verdict"));
        Assert.True(HasKind(ne.GetProperty("gaps"), "outcome_not_evaluated"));
        Assert.Contains("未完成合格/不合格判定", Text(ne, "summary"));

        // 5) Unknown：字段值既不等于 PassValue 也不等于 FailValue → 字段级缺口 + 解释
        var snUnknown = "SN-UNK-" + t;
        await AddTraceRecordAsync(job.Id, job.Name, _site.AreaA, snUnknown, now - 7 * Minute, TraceabilityOutcome.Unknown, new[]
        {
            new TraceabilityValue("判定", tagJudge, 5, "", TraceabilityOutcome.Unknown, now - 7 * Minute)
        });
        var unk = await Json(await client.GetAsync($"/api/ai/field/sn-ng?sn={snUnknown}"));
        Assert.Equal("not_judged", Text(unk.GetProperty("answer"), "verdict"));
        Assert.True(HasKind(unk.GetProperty("gaps"), "field_outcome_unknown"));
        var unkField = unk.GetProperty("answer").GetProperty("targetRecord").GetProperty("fields").EnumerateArray().Single();
        Assert.Equal("Unknown", Text(unkField, "outcome"));
        Assert.Contains("PassValue=1", Text(unkField, "explanation"));
        Assert.Contains("FailValue=2", Text(unkField, "explanation"));

        // 6) 仅合格记录 → passed，不被误报为 NG
        var snPass = "SN-PASS-" + t;
        await AddTraceRecordAsync(job.Id, job.Name, _site.AreaA, snPass, now - 6 * Minute, TraceabilityOutcome.Passed, new[]
        {
            new TraceabilityValue("判定", tagJudge, 1, "", TraceabilityOutcome.Passed, now - 6 * Minute)
        });
        var pass = await Json(await client.GetAsync($"/api/ai/field/sn-ng?sn={snPass}"));
        Assert.Equal("passed", Text(pass.GetProperty("answer"), "verdict"));
        Assert.True(pass.GetProperty("hasAnswer").GetBoolean());
        Assert.Equal("complete", Text(pass.GetProperty("quality"), "status"));
        Assert.Contains("未被判 NG", Text(pass, "summary"));

        // 7) 参数校验
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/ai/field/sn-ng")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/ai/field/sn-ng?sn=%20%20")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/ai/field/sn-ng?sn={snPass}&jobId=999999")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/api/ai/field/sn-ng?sn={snPass}&from={now}&to={now - 1000}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/api/ai/field/sn-ng?sn={snPass}&from={now - 40 * Day}&to={now}")).StatusCode);
    }

    // ════════════════════════════════════════════════════════════════════════════
    // 四、跨区域无权：403 且不泄露越权对象
    // ════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task CrossArea_AllThreeDiagnoses_AreDenied_WithoutLeakingData_AndGlobalKeyCanRead()
    {
        var t = Tag();
        var (areaAKey, _) = await CreateKeyAsync(new[] { _site.AreaA }, "ReadTags", "ReadHistory", "ReadAlarms");
        var (globalKey, _) = await GlobalKeyAsync();
        var at = LocalToday(14);

        // B 区：产线 + 班次 + 停机事件
        var lineB = await AddLineAsync(_site.AreaB, "B区产线-" + t);
        var shiftB = await AddShiftAsync(_site.AreaB, "B区班次-" + t);
        var reason = await AddReasonAsync("BR-" + t, "B区原因-" + t);
        var eventB = await AddDowntimeAsync(lineB.Id, at - Hour, at - 30 * Minute, reason.Id, LineState.Fault);
        // A 区：产线 + 班次 + 停机事件（对照）
        var lineA = await AddLineAsync(_site.AreaA, "A区产线-" + t);
        await AddShiftAsync(_site.AreaA, "A区班次-" + t);
        var reasonA = await AddReasonAsync("AR-" + t, "A区原因-" + t);
        var eventA = await AddDowntimeAsync(lineA.Id, at - 2 * Hour, at - Hour, reasonA.Id, LineState.Fault);
        // B 区报警（AlarmB 是 Site 种子：B区设备/B高温）
        // B 区追溯：仅在 B 区有 Failed 记录
        var snB = "SN-BONLY-" + t;
        var jobB = await AddJobAsync("B区追溯任务-" + t, new TraceabilityField("判定", await AddTagAsync(_site.DeviceB, "B判定-" + t), new TraceabilityOutcomeMapping(1, 2)));
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var recordB = await AddTraceRecordAsync(jobB.Id, jobB.Name, _site.AreaB, snB, now - 10 * Minute, TraceabilityOutcome.Failed, new[]
        {
            new TraceabilityValue("判定", jobB.TriggerTagId, 2, "", TraceabilityOutcome.Failed, now - 10 * Minute)
        });

        // 1) 越权 lineId / areaId / shiftId → 403，响应里不出现 B 区名称
        var byLine = await BodyAsync(await areaAKey.GetAsync($"/api/ai/field/shift-downtime?lineId={lineB.Id}&at={at}"), HttpStatusCode.Forbidden);
        Assert.DoesNotContain("B区产线-" + t, byLine);
        Assert.DoesNotContain("B区原因-" + t, byLine);
        var byArea = await BodyAsync(await areaAKey.GetAsync($"/api/ai/field/shift-downtime?areaId={_site.AreaB}&at={at}"), HttpStatusCode.Forbidden);
        Assert.DoesNotContain("B车间", byArea);
        var byShift = await BodyAsync(await areaAKey.GetAsync($"/api/ai/field/shift-downtime?shiftId={shiftB.Id}&at={at}"), HttpStatusCode.Forbidden);
        Assert.DoesNotContain("B区班次-" + t, byShift);

        // 不指定产线时：列表只包含可见区域的产线，B 区产线和事件完全不出现
        var listDoc = await Json(await areaAKey.GetAsync($"/api/ai/field/shift-downtime?at={at}"));
        Assert.DoesNotContain(listDoc.GetProperty("devices").EnumerateArray(), d => d.GetProperty("id").GetInt32() == lineB.Id);
        Assert.Contains(listDoc.GetProperty("devices").EnumerateArray(), d => d.GetProperty("id").GetInt32() == lineA.Id);
        Assert.DoesNotContain(listDoc.GetProperty("answer").GetProperty("top").EnumerateArray(), x => x.GetProperty("eventId").GetInt64() == eventB.Id);
        Assert.Contains(listDoc.GetProperty("answer").GetProperty("top").EnumerateArray(), x => x.GetProperty("eventId").GetInt64() == eventA.Id);
        var listBody = listDoc.GetRawText();
        Assert.DoesNotContain("B区产线-" + t, listBody);
        Assert.DoesNotContain("B区原因-" + t, listBody);

        // 2) 越权报警 → 403，不泄露报警消息
        var alarmBody = await BodyAsync(await areaAKey.GetAsync($"/api/ai/field/alarm-context?alarmId={_site.AlarmB}"), HttpStatusCode.Forbidden);
        Assert.DoesNotContain("B高温", alarmBody);
        Assert.Contains("无权访问报警", alarmBody);

        // 3) 该 SN 只有 B 区记录 → 403，不泄露任务名/记录内容
        var snBody = await BodyAsync(await areaAKey.GetAsync($"/api/ai/field/sn-ng?sn={snB}"), HttpStatusCode.Forbidden);
        Assert.DoesNotContain("B区追溯任务-" + t, snBody);
        Assert.Contains("无权访问该 SN", snBody);

        // 4) 对照：全局密钥可以正常读取同一对象（说明拒绝来自区域权限，而不是对象不存在）
        var gShift = await Json(await globalKey.GetAsync($"/api/ai/field/shift-downtime?lineId={lineB.Id}&at={at}"));
        Assert.Equal(eventB.Id, gShift.GetProperty("answer").GetProperty("longest").GetProperty("eventId").GetInt64());
        var gAlarm = await Json(await globalKey.GetAsync($"/api/ai/field/alarm-context?alarmId={_site.AlarmB}"));
        Assert.Equal("B高温", Text(gAlarm.GetProperty("answer").GetProperty("alarm"), "message"));
        var gSn = await Json(await globalKey.GetAsync($"/api/ai/field/sn-ng?sn={snB}"));
        Assert.Equal("ng", Text(gSn.GetProperty("answer"), "verdict"));
        Assert.Equal(recordB.Id, gSn.GetProperty("answer").GetProperty("targetRecord").GetProperty("id").GetInt64());

        // 5) 同一 SN 在 A 区也有记录时：只回答可见区域，并明确提示其他区域还有隐藏记录
        var recordA = await AddTraceRecordAsync(jobB.Id, jobB.Name, _site.AreaA, snB, now - 5 * Minute, TraceabilityOutcome.Passed, new[]
        {
            new TraceabilityValue("判定", jobB.TriggerTagId, 1, "", TraceabilityOutcome.Passed, now - 5 * Minute)
        });
        var partial = await Json(await areaAKey.GetAsync($"/api/ai/field/sn-ng?sn={snB}"));
        Assert.Equal("passed", Text(partial.GetProperty("answer"), "verdict"));
        Assert.Equal(1, partial.GetProperty("answer").GetProperty("recordCount").GetInt32());
        Assert.Equal(recordA.Id, partial.GetProperty("answer").GetProperty("targetRecord").GetProperty("id").GetInt64());
        var hiddenGap = partial.GetProperty("gaps").EnumerateArray().Single(g => Text(g, "kind") == "partial_area_visibility");
        Assert.Contains("其他区域也有 1 条记录", Text(hiddenGap, "detail"));
        Assert.Equal(1, partial.GetProperty("verifiedSequence").EnumerateArray().Count(v => Text(v, "kind") == "capture"));
        Assert.NotEqual(recordB.Id, partial.GetProperty("answer").GetProperty("targetRecord").GetProperty("id").GetInt64());
        // 全局密钥则能看到两条记录，并定位到 B 区那条 Failed
        var gBoth = await Json(await globalKey.GetAsync($"/api/ai/field/sn-ng?sn={snB}"));
        Assert.Equal("ng", Text(gBoth.GetProperty("answer"), "verdict"));
        Assert.Equal(2, gBoth.GetProperty("answer").GetProperty("recordCount").GetInt32());
        Assert.Equal(recordB.Id, gBoth.GetProperty("answer").GetProperty("targetRecord").GetProperty("id").GetInt64());

        // 6) 不存在的对象对受限密钥也返回 404/403，且不区分“存在但无权”以外的信息
        Assert.Equal(HttpStatusCode.NotFound, (await areaAKey.GetAsync("/api/ai/field/shift-downtime?lineId=999999")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await areaAKey.GetAsync("/api/ai/field/alarm-context?alarmId=999999")).StatusCode);
    }

    // ════════════════════════════════════════════════════════════════════════════
    // 五、一键生成交班草稿（供人确认）＋ 查询不触发控制
    // ════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task HandoverDraftFromDiagnosis_CreatesUnconfirmedDraft_AndReadOnlyQueriesNeverTouchControl()
    {
        var t = Tag();
        var (globalKey, _) = await GlobalKeyAsync();
        var admin = await _site.ClientAsync("admin");
        var opA = await _site.ClientAsync("opA");

        // 交班草稿（sh 来源）：独立区域，避免与其他班次重叠
        var area = await NewAreaAsync("交班区-" + t);
        var line = await AddLineAsync(area, "交班产线-" + t);
        var shift = await AddShiftAsync(area, "夜班-" + t);
        var reason = await AddReasonAsync("HR-" + t, "换型调整-" + t, category: OeeLossCategory.Performance);
        var at = LocalToday(14);
        var ev = await AddDowntimeAsync(line.Id, at - 2 * Hour, at - Hour, reason.Id, LineState.Stopped);
        // 交班草稿（报警来源）：A 区新报警
        var alarm = await AddAlarmAsync(new AlarmEvent { TagId = _site.TagA, DeviceId = _site.DeviceA, Message = "交班报警-" + t, Level = AlarmLevel.Warning, Value = 1, StartTs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 3 * Minute });
        var sn = "SN-NG-" + t; // 已在上面的用例写过？不一定同一次运行；这里用 AreaA 现造一条 NG 记录，避免用例间依赖
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var device = await AddDeviceAsync(_site.AreaA, "交班追溯设备-" + t);
        var tagJudge = await AddTagAsync(device, "交班判定-" + t);
        var job = await AddJobAsync("交班工位-" + t, new TraceabilityField("判定", tagJudge, new TraceabilityOutcomeMapping(1, 2)));
        await AddTraceRecordAsync(job.Id, job.Name, _site.AreaA, sn, now - 5 * Minute, TraceabilityOutcome.Failed, new[]
        {
            new TraceabilityValue("判定", tagJudge, 2, "", TraceabilityOutcome.Failed, now - 5 * Minute)
        });

        // 只读查询前后：控制相关表与交班表均不因查询而变化
        var before = await SideEffectCountsAsync();
        var sd = await Json(await globalKey.GetAsync($"/api/ai/field/shift-downtime?areaId={area}&at={at}"));
        Assert.Equal("shift-downtime", Text(sd, "diagnosis"));
        Assert.Equal(ev.Id, sd.GetProperty("answer").GetProperty("longest").GetProperty("eventId").GetInt64());
        // 性能类损失原因（非 Fault）按换型 Setup 统计，与 OEE 同口径
        Assert.Equal("Setup", Text(sd.GetProperty("answer").GetProperty("longest"), "classification"));
        var ac = await Json(await globalKey.GetAsync($"/api/ai/field/alarm-context?alarmId={alarm.Id}&windowMinutes=5"));
        Assert.Equal(alarm.Id, ac.GetProperty("answer").GetProperty("alarm").GetProperty("id").GetInt32());
        var ng = await Json(await globalKey.GetAsync($"/api/ai/field/sn-ng?sn={sn}"));
        Assert.Equal("ng", Text(ng.GetProperty("answer"), "verdict"));
        var afterQueries = await SideEffectCountsAsync();
        Assert.Equal(before, afterQueries);

        // 1) shift-downtime → 交班草稿
        var draftResponse = await admin.PostAsJsonAsync("/api/handover/drafts/from-diagnosis", new
        {
            source = "shift-downtime", areaId = area, at, top = 5, handoverBy = "甲班李四"
        });
        var draft = await Json(draftResponse);
        var draftId = draft.GetProperty("id").GetInt32();
        Assert.Equal("Draft", Text(draft, "status"));
        Assert.Equal(1, draft.GetProperty("version").GetInt64());
        Assert.Equal("甲班李四", Text(draft, "handoverBy"));
        Assert.Equal("夜班-" + t, Text(draft, "shiftName"));
        Assert.Equal(area, draft.GetProperty("areaId").GetInt32());
        Assert.Equal("交班区-" + t, Text(draft, "areaName"));
        var draftJsonText = Text(draft, "draftJson");
        var draftJson = JsonDocument.Parse(draftJsonText).RootElement;
        Assert.Equal(1, draftJson.GetProperty("schema").GetInt32());
        Assert.Equal("ai-diagnosis", Text(draftJson, "source"));
        Assert.Equal("shift-downtime", Text(draftJson, "diagnosis"));
        Assert.False(draftJson.GetProperty("complete").GetBoolean()); // 草稿不完整，必须人工确认
        Assert.True(draftJson.GetProperty("missing").GetArrayLength() > 0);
        Assert.Contains("交班产线-" + t, Text(draftJson, "summary"));
        Assert.Equal(shift.Id, draftJson.GetProperty("timeRange").GetProperty("shiftId").GetInt32());
        Assert.Equal("complete", Text(draftJson.GetProperty("quality"), "status")); // 与只读诊断的 quality 一致
        Assert.Empty(draftJson.GetProperty("gaps").EnumerateArray());
        Assert.Contains(draftJson.GetProperty("verifiedSequence").EnumerateArray(), v => Text(v, "kind") == "downtime_start" && Text(v, "recordId") == ev.Id.ToString(CultureInfo.InvariantCulture));
        Assert.NotEmpty(draftJson.GetProperty("checkCandidates").EnumerateArray());
        Assert.Equal("/api/handover/drafts/from-diagnosis", Text(draftJson.GetProperty("links").GetProperty("handoverDraft"), "path"));
        var items = draftJson.GetProperty("items").EnumerateArray().ToArray();
        Assert.NotEmpty(items);
        Assert.All(items, i =>
        {
            Assert.Equal("aiDiagnosis", Text(i, "section"));
            Assert.StartsWith("ai-diagnosis-", Text(i, "key"));
            Assert.False(string.IsNullOrWhiteSpace(Text(i, "label")));
            Assert.False(string.IsNullOrWhiteSpace(Text(i, "link")));
        });
        Assert.Contains(items, i => Text(i, "link") == $"/oee?from={sd.GetProperty("timeRange").GetProperty("from").GetInt64()}&to={at}&lineId={line.Id}&shiftId={shift.Id}&areaId={area}");

        // 交接页状态能取到刚生成的草稿
        var state = await Json(await admin.GetAsync("/api/handover/state"));
        Assert.Equal(draftId, state.GetProperty("draft").GetProperty("id").GetInt32());
        Assert.Equal("Draft", Text(state.GetProperty("draft"), "status"));

        // 把 AI 草稿原样当完整快照提交 → 被拒（必须人工补齐核实后才能正式提交）
        var submit = await admin.PostAsJsonAsync($"/api/handover/{draftId}/submit", new
        {
            version = 1, shiftName = "夜班-" + t, areaName = "交班区-" + t, handoverBy = "甲班李四", cutoffTs = now, snapshotJson = draftJsonText
        });
        var submitBody = await BodyAsync(submit, HttpStatusCode.BadRequest);
        Assert.Contains("关键分区未核实", submitBody);

        // 审计：生成草稿有记录
        var audit = await _site.LastLogAsync(l => l.Action == "生成 AI 诊断交班草稿" && l.TargetId == draftId.ToString(CultureInfo.InvariantCulture));
        Assert.NotNull(audit);
        Assert.Equal("ShiftHandover", audit!.TargetType);
        Assert.Contains("shift-downtime", audit.Result);

        // 2) alarm-context → 交班草稿（按诊断设备解析区域）
        var alarmDraft = await Json(await admin.PostAsJsonAsync("/api/handover/drafts/from-diagnosis", new
        {
            source = "alarm-context", alarmId = alarm.Id, windowMinutes = 5
        }));
        Assert.Equal("Draft", Text(alarmDraft, "status"));
        Assert.Equal(_site.AreaA, alarmDraft.GetProperty("areaId").GetInt32());
        var alarmDraftJson = JsonDocument.Parse(Text(alarmDraft, "draftJson")).RootElement;
        Assert.Equal("alarm-context", Text(alarmDraftJson, "diagnosis"));
        Assert.False(alarmDraftJson.GetProperty("complete").GetBoolean());
        Assert.Contains(alarmDraftJson.GetProperty("items").EnumerateArray(), i => Text(i, "link") == $"/alarms?focus={alarm.Id}");
        Assert.Contains("交班报警-" + t, Text(alarmDraftJson, "summary"));

        // 3) sn-ng → 交班草稿
        var snDraft = await Json(await admin.PostAsJsonAsync("/api/handover/drafts/from-diagnosis", new { source = "sn-ng", sn }));
        Assert.Equal("Draft", Text(snDraft, "status"));
        Assert.Equal(_site.AreaA, snDraft.GetProperty("areaId").GetInt32());
        var snDraftJson = JsonDocument.Parse(Text(snDraft, "draftJson")).RootElement;
        Assert.Equal("sn-ng", Text(snDraftJson, "diagnosis"));
        Assert.False(snDraftJson.GetProperty("complete").GetBoolean());
        Assert.Contains(sn, Text(snDraftJson, "summary"));
        Assert.Contains(snDraftJson.GetProperty("items").EnumerateArray(), i => Text(i, "link").StartsWith("/trends?tagId=", StringComparison.Ordinal));

        // 4) 越权：opA（仅 A 区）为 B 区报警 / B 区 SN 生成草稿 → 403，且不写任何草稿；未知来源 → 400
        var beforeDenied = await SideEffectCountsAsync();
        var deniedAlarm = await BodyAsync(await opA.PostAsJsonAsync("/api/handover/drafts/from-diagnosis", new { source = "alarm-context", alarmId = _site.AlarmB }), HttpStatusCode.Forbidden);
        Assert.DoesNotContain("B高温", deniedAlarm);
        Assert.Equal(HttpStatusCode.Forbidden, (await opA.PostAsJsonAsync("/api/handover/drafts/from-diagnosis", new { source = "shift-downtime", areaId = _site.AreaB, at })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await opA.PostAsJsonAsync("/api/handover/drafts/from-diagnosis", new { source = "unknown-source" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _site.Server.CreateClient().PostAsJsonAsync("/api/handover/drafts/from-diagnosis", new { source = "sn-ng", sn })).StatusCode);
        var afterDenied = await SideEffectCountsAsync();
        Assert.Equal(beforeDenied, afterDenied); // 被拒请求不产生草稿，也不触发控制

        // 5) 全程只新增 3 条草稿，控制通道相关表始终为 0 变化
        Assert.Equal(before.Handovers + 3, afterDenied.Handovers);
        Assert.Equal(before.Requests, afterDenied.Requests);
        Assert.Equal(before.Local, afterDenied.Local);
        Assert.Equal(before.Gateway, afterDenied.Gateway);
    }
}