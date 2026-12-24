using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Data;
using Scada.Engine.History;
using Scada.Engine.Oee;
using Scada.Server.Ai;
using HistoryValue = Scada.Core.Models.HistoryValue;

namespace Scada.Server.Tests;

/// <summary>评审项 23 设备故障诊断助手：测试站点（在标准授权站点基础上注入假采集器与固定诊断数据）。</summary>
public sealed class DiagnosisSite : AuthorizationTests.Site
{
    public FakeCollector Collector { get; } = new();

    public int AreaNoShift, AreaEmpty;
    public int LineA, LineA2, LineB, LineC;
    public int ShiftDayA, ShiftNightA, ShiftDayB, ShiftNightB;
    public int ReasonMech, ReasonSensor, ReasonElecB;
    public int DevA1, DevA2, DevB1;
    public int TagParam1, TagParam2, TagParam3;
    public int RuleHeat, RuleVib, RuleHeatB;

    public TimeZoneInfo Zone = null!;
    public DateOnly AnchorDate, PrevDate, QuietDate, SimOnlyDate;
    public string AnchorDateText = "", PrevDateText = "", QuietDateText = "", SimOnlyDateText = "";
    public long AnchorDayStart, AnchorDayEnd, PrevDayStart, PrevDayEnd;
    public long QuietDayStart, QuietDayEnd, SimOnlyDayStart, SimOnlyDayEnd;

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<ICollectorControl>(Collector);
    }

    public long At(DateOnly date, int hour, int minute = 0)
    {
        var local = DateTime.SpecifyKind(date.ToDateTime(new TimeOnly(hour, minute)), DateTimeKind.Unspecified);
        return new DateTimeOffset(local, Zone.GetUtcOffset(local)).ToUnixTimeMilliseconds();
    }

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await SeedAsync();
    }

    private IDbContextFactory<ConfigDbContext> ConfigFactory => Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
    private IDbContextFactory<RuntimeDbContext> RuntimeFactory => Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();

    private async Task SeedAsync()
    {
        Zone = Services.GetRequiredService<OeeService>().Zone;
        var localNow = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(ScadaTime.NowMs()), Zone);
        var today = DateOnly.FromDateTime(localNow.DateTime);
        AnchorDate = today.AddDays(-1);
        PrevDate = today.AddDays(-2);
        QuietDate = today.AddDays(-3);
        SimOnlyDate = today.AddDays(-6);
        AnchorDateText = AnchorDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        PrevDateText = PrevDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        QuietDateText = QuietDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        SimOnlyDateText = SimOnlyDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        long DayStart(DateOnly d) { var dt = DateTime.SpecifyKind(d.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified); return new DateTimeOffset(dt, Zone.GetUtcOffset(dt)).ToUnixTimeMilliseconds(); }
        AnchorDayStart = DayStart(AnchorDate); AnchorDayEnd = DayStart(AnchorDate.AddDays(1));
        PrevDayStart = DayStart(PrevDate); PrevDayEnd = DayStart(PrevDate.AddDays(1));
        QuietDayStart = DayStart(QuietDate); QuietDayEnd = DayStart(QuietDate.AddDays(1));
        SimOnlyDayStart = DayStart(SimOnlyDate); SimOnlyDayEnd = DayStart(SimOnlyDate.AddDays(1));

        // ── 配置库种子 ───────────────────────────────────────────────────────────
        await using (var cfg = await ConfigFactory.CreateDbContextAsync())
        {
            var areaNoShift = new Area { Name = "C区无排班" };
            var areaEmpty = new Area { Name = "D区空区域" };
            cfg.Areas.AddRange(areaNoShift, areaEmpty);
            await cfg.SaveChangesAsync();
            AreaNoShift = areaNoShift.Id;
            AreaEmpty = areaEmpty.Id;

            var lineA = new ProductionLine { Name = "3号工站", AreaId = AreaA, IdealCycleSec = 60, Enabled = true };
            var lineA2 = new ProductionLine { Name = "2号工站", AreaId = AreaA, IdealCycleSec = 60, Enabled = true };
            var lineB = new ProductionLine { Name = "4号工站", AreaId = AreaB, IdealCycleSec = 60, Enabled = true };
            var lineC = new ProductionLine { Name = "C区试产线", AreaId = areaNoShift.Id, IdealCycleSec = 60, Enabled = true };
            cfg.ProductionLines.AddRange(lineA, lineA2, lineB, lineC);
            await cfg.SaveChangesAsync();
            LineA = lineA.Id; LineA2 = lineA2.Id; LineB = lineB.Id; LineC = lineC.Id;

            var shifts = new[]
            {
                new ProductionShift { Name = "白班", AreaId = AreaA, StartMinute = 8 * 60, EndMinute = 20 * 60, Days = 127, Enabled = true },
                new ProductionShift { Name = "夜班", AreaId = AreaA, StartMinute = 20 * 60, EndMinute = 8 * 60, Days = 127, Enabled = true },
                new ProductionShift { Name = "白班", AreaId = AreaB, StartMinute = 8 * 60, EndMinute = 20 * 60, Days = 127, Enabled = true },
                new ProductionShift { Name = "夜班", AreaId = AreaB, StartMinute = 20 * 60, EndMinute = 8 * 60, Days = 127, Enabled = true },
            };
            cfg.ProductionShifts.AddRange(shifts);
            var reasons = new[]
            {
                new DowntimeReason { Code = "MECH", Name = "机械故障", AreaId = AreaA, Enabled = true },
                new DowntimeReason { Code = "SENSOR", Name = "传感器异常", AreaId = AreaA, Enabled = true },
                new DowntimeReason { Code = "ELEC", Name = "电气故障", AreaId = AreaB, Enabled = true },
            };
            cfg.DowntimeReasons.AddRange(reasons);
            await cfg.SaveChangesAsync();
            ShiftDayA = shifts[0].Id; ShiftNightA = shifts[1].Id; ShiftDayB = shifts[2].Id; ShiftNightB = shifts[3].Id;
            ReasonMech = reasons[0].Id; ReasonSensor = reasons[1].Id; ReasonElecB = reasons[2].Id;

            var devA1 = new Device { Name = "A区通信差设备", AreaId = AreaA, Enabled = true, PollIntervalMs = 1000, Protocol = ProtocolType.ModbusTcp, Host = "127.0.0.1", Port = 1502 };
            var devA2 = new Device { Name = "A区正常设备", AreaId = AreaA, Enabled = true, PollIntervalMs = 1000, Protocol = ProtocolType.ModbusTcp, Host = "127.0.0.1", Port = 1502 };
            var devB1 = new Device { Name = "B区通信设备", AreaId = AreaB, Enabled = true, PollIntervalMs = 1000, Protocol = ProtocolType.ModbusTcp, Host = "127.0.0.1", Port = 1502 };
            cfg.Devices.AddRange(devA1, devA2, devB1);
            await cfg.SaveChangesAsync();
            DevA1 = devA1.Id; DevA2 = devA2.Id; DevB1 = devB1.Id;

            var p1 = new Tag { Name = "参数A", DeviceId = devA1.Id, DataType = TagDataType.Float, Unit = "℃", ArchiveMode = ArchiveMode.OnChange };
            var p2 = new Tag { Name = "参数B", DeviceId = devA1.Id, DataType = TagDataType.Float, Unit = "kPa", ArchiveMode = ArchiveMode.OnChange };
            var p3 = new Tag { Name = "参数恒值", DeviceId = devA1.Id, DataType = TagDataType.Float, Unit = "mm", ArchiveMode = ArchiveMode.OnChange };
            cfg.Tags.AddRange(p1, p2, p3);
            await cfg.SaveChangesAsync();
            TagParam1 = p1.Id; TagParam2 = p2.Id; TagParam3 = p3.Id;

            var ruleHeat = new AlarmRule { Key = "diag-a-heat", TagId = TagA, Type = AlarmRuleType.High, Threshold = 80, Level = AlarmLevel.Critical, Message = "A高温报警", Cause = "冷却水不足", Action = "检查冷却水", Enabled = true };
            var ruleVib = new AlarmRule { Key = "diag-a-vib", TagId = TagA, Type = AlarmRuleType.High, Threshold = 10, Level = AlarmLevel.Warning, Message = "A振动超限", Enabled = true };
            var ruleB = new AlarmRule { Key = "diag-b-heat", TagId = TagB, Type = AlarmRuleType.High, Threshold = 80, Level = AlarmLevel.Warning, Message = "B高温报警", Cause = "B区环境温度高", Action = "检查空调", Enabled = true };
            cfg.AlarmRules.AddRange(ruleHeat, ruleVib, ruleB);
            await cfg.SaveChangesAsync();
            RuleHeat = ruleHeat.Id; RuleVib = ruleVib.Id; RuleHeatB = ruleB.Id;

            // ── 运行库种子 ─────────────────────────────────────────────────────────
            await using var rt = await RuntimeFactory.CreateDbContextAsync();
            rt.DowntimeEvents.AddRange(
                // 3号工站 anchor day：已确认 5 条（80 分钟，Fault 3 次），未确认 1 条
                new DowntimeEvent { LineId = LineA, StartTs = At(AnchorDate, 10), EndTs = At(AnchorDate, 10, 30), ReasonId = ReasonMech, State = LineState.Fault, Confirmed = true, Source = "manual", CreatedBy = "test", CreatedTs = AnchorDayStart },
                new DowntimeEvent { LineId = LineA, StartTs = At(AnchorDate, 11), EndTs = At(AnchorDate, 11, 20), ReasonId = ReasonMech, State = LineState.Stopped, Confirmed = true, Source = "manual", CreatedBy = "test", CreatedTs = AnchorDayStart },
                new DowntimeEvent { LineId = LineA, StartTs = At(AnchorDate, 13), EndTs = At(AnchorDate, 13, 10), ReasonId = ReasonMech, State = LineState.Fault, Confirmed = true, Source = "manual", CreatedBy = "test", CreatedTs = AnchorDayStart },
                new DowntimeEvent { LineId = LineA, StartTs = At(AnchorDate, 15), EndTs = At(AnchorDate, 15, 15), ReasonId = ReasonSensor, State = LineState.Fault, Confirmed = true, Source = "manual", CreatedBy = "test", CreatedTs = AnchorDayStart },
                new DowntimeEvent { LineId = LineA, StartTs = At(AnchorDate, 16), EndTs = At(AnchorDate, 16, 5), ReasonId = null, State = LineState.Stopped, Confirmed = true, Source = "manual", CreatedBy = "test", CreatedTs = AnchorDayStart },
                new DowntimeEvent { LineId = LineA, StartTs = At(AnchorDate, 17), EndTs = At(AnchorDate, 17, 10), ReasonId = ReasonMech, State = LineState.Stopped, Confirmed = false, Source = "alarm", CreatedBy = "test", CreatedTs = AnchorDayStart },
                // 4号工站 anchor day：已确认 2 条（15 分钟，Fault 2 次）
                new DowntimeEvent { LineId = LineB, StartTs = At(AnchorDate, 10), EndTs = At(AnchorDate, 10, 5), ReasonId = ReasonElecB, State = LineState.Fault, Confirmed = true, Source = "manual", CreatedBy = "test", CreatedTs = AnchorDayStart },
                new DowntimeEvent { LineId = LineB, StartTs = At(AnchorDate, 14), EndTs = At(AnchorDate, 14, 10), ReasonId = ReasonElecB, State = LineState.Fault, Confirmed = true, Source = "manual", CreatedBy = "test", CreatedTs = AnchorDayStart },
                // 前一天 3号工站：Fault 1 条（10 分钟）
                new DowntimeEvent { LineId = LineA, StartTs = At(PrevDate, 9), EndTs = At(PrevDate, 9, 10), ReasonId = ReasonMech, State = LineState.Fault, Confirmed = true, Source = "manual", CreatedBy = "test", CreatedTs = PrevDayStart },
                // QuietDate：只有一条未确认事件（用于“仅有未确认 -> 数据不足”）
                new DowntimeEvent { LineId = LineB, StartTs = At(QuietDate, 10), EndTs = At(QuietDate, 10, 10), ReasonId = ReasonElecB, State = LineState.Fault, Confirmed = false, Source = "alarm", CreatedBy = "test", CreatedTs = QuietDayStart }
            );

            static AlarmEvent Alarm(int? ruleId, int tagId, int deviceId, string msg, long ts, bool shelved = false, bool simulated = false) => new()
            {
                RuleId = ruleId, TagId = tagId, DeviceId = deviceId, Message = msg, StartTs = ts, Level = AlarmLevel.Warning,
                Value = 90, Shelved = shelved, Simulated = simulated
            };
            rt.AlarmEvents.AddRange(
                Alarm(RuleHeat, TagA, DeviceA, "A高温报警", At(AnchorDate, 9)),
                Alarm(RuleHeat, TagA, DeviceA, "A高温报警", At(AnchorDate, 11, 30)),
                Alarm(RuleHeat, TagA, DeviceA, "A高温报警", At(AnchorDate, 14), shelved: true),
                Alarm(RuleVib, TagA, DeviceA, "A振动超限", At(AnchorDate, 12)),
                Alarm(RuleHeat, TagA, DeviceA, "A高温报警", At(AnchorDate, 13), simulated: true),
                Alarm(null, TagA, DeviceA, "A急停", At(AnchorDate, 15, 30)),
                Alarm(RuleHeatB, TagB, DeviceB, "B高温报警", At(AnchorDate, 10)),
                Alarm(RuleHeatB, TagB, DeviceB, "B高温报警", At(AnchorDate, 16)),
                Alarm(RuleHeat, TagA, DeviceA, "A高温报警", At(PrevDate, 9)),   // 前一日 DeviceA 1 条
                Alarm(RuleHeatB, TagB, DeviceB, "B高温报警", At(PrevDate, 10)),  // 前一日 DeviceB 2 条
                Alarm(RuleHeatB, TagB, DeviceB, "B高温报警", At(PrevDate, 11)),
                Alarm(RuleHeat, TagA, DeviceA, "A高温报警", At(SimOnlyDate, 10), simulated: true) // 仅仿真报警日
            );

            // 产量修正：白班 300 良品 / 夜班 100 良品（3号工站），差 200；4号工站白 50 / 夜 30。
            rt.ProductionCountCorrections.AddRange(
                new ProductionCountCorrection { LineId = LineA, PeriodFrom = At(AnchorDate, 9), PeriodTo = At(AnchorDate, 10), GoodDelta = 100, RejectDelta = 5, ScrapDelta = 1, Reason = "白班产量", CreatedBy = "test", CreatedTs = AnchorDayStart },
                new ProductionCountCorrection { LineId = LineA, PeriodFrom = At(AnchorDate, 11), PeriodTo = At(AnchorDate, 12), GoodDelta = 120, RejectDelta = 2, ScrapDelta = 0, Reason = "白班产量", CreatedBy = "test", CreatedTs = AnchorDayStart },
                new ProductionCountCorrection { LineId = LineA, PeriodFrom = At(AnchorDate, 14), PeriodTo = At(AnchorDate, 15), GoodDelta = 80, RejectDelta = 3, ScrapDelta = 0, Reason = "白班产量", CreatedBy = "test", CreatedTs = AnchorDayStart },
                new ProductionCountCorrection { LineId = LineA, PeriodFrom = At(AnchorDate, 21), PeriodTo = At(AnchorDate, 22), GoodDelta = 60, RejectDelta = 4, ScrapDelta = 0, Reason = "夜班产量", CreatedBy = "test", CreatedTs = AnchorDayStart },
                new ProductionCountCorrection { LineId = LineA, PeriodFrom = At(AnchorDate, 23), PeriodTo = At(AnchorDate, 23, 30), GoodDelta = 40, RejectDelta = 0, ScrapDelta = 0, Reason = "夜班产量", CreatedBy = "test", CreatedTs = AnchorDayStart },
                new ProductionCountCorrection { LineId = LineB, PeriodFrom = At(AnchorDate, 9, 30), PeriodTo = At(AnchorDate, 10, 30), GoodDelta = 30, RejectDelta = 1, ScrapDelta = 0, Reason = "白班产量", CreatedBy = "test", CreatedTs = AnchorDayStart },
                new ProductionCountCorrection { LineId = LineB, PeriodFrom = At(AnchorDate, 22), PeriodTo = At(AnchorDate, 23), GoodDelta = 30, RejectDelta = 1, ScrapDelta = 0, Reason = "夜班产量", CreatedBy = "test", CreatedTs = AnchorDayStart }
            );

            // 质检：anchor day 08:00-15:59 共 8 个 60 分钟桶，每桶 4 件，不良数 [0,1,1,2,2,3,3,4]（合计 16/32 = 50%）。
            int[] ngCounts = [0, 1, 1, 2, 2, 3, 3, 4];
            var inspections = new List<QualityInspection>();
            var sn = 0;
            for (var i = 0; i < ngCounts.Length; i++)
            {
                var ts = At(AnchorDate, 8 + i, 30);
                for (var j = 0; j < 4; j++)
                {
                    inspections.Add(new QualityInspection
                    {
                        Sn = "DIAG-SN-" + (++sn).ToString("D4", CultureInfo.InvariantCulture),
                        BatchNo = "B-" + AnchorDateText,
                        Product = "产品X",
                        AreaId = AreaA,
                        DeviceId = DevA1,
                        Result = j < ngCounts[i] ? QualityResult.Failed : QualityResult.Passed,
                        Ts = ts,
                        Inspector = "test",
                        CreatedTs = ts,
                        UpdatedTs = ts,
                        CreatedBy = "test",
                        UpdatedBy = "test"
                    });
                }
            }
            rt.QualityInspections.AddRange(inspections);
            await rt.SaveChangesAsync();
        }

        // ── 历史库种子：参数均值与不良率完全线性相关（P1 r=+1，P2 r=-1，P3 恒定） ────
        var history = new List<HistoryValue>();
        int[] ngForHistory = [0, 1, 1, 2, 2, 3, 3, 4];
        for (var i = 0; i < 8; i++)
        {
            var bucketStart = AnchorDayStart + (8 + i) * 3_600_000L;
            void Add(int tagId, double value)
            {
                history.Add(new HistoryValue(tagId, bucketStart + 5 * 60_000L, value, TagQuality.Good));
                history.Add(new HistoryValue(tagId, bucketStart + 6 * 60_000L, 999, TagQuality.Bad));
                history.Add(new HistoryValue(tagId, bucketStart + 7 * 60_000L, -999, TagQuality.Good, null, true));
            }
            Add(TagParam1, 10 + 5 * ngForHistory[i]);   // +相关，r = +1
            Add(TagParam2, 40 - 5 * ngForHistory[i]);   // 负相关，r = -1
            Add(TagParam3, 5);                          // 恒定序列
        }
        await Services.GetRequiredService<IHistoryStore>().WriteRawAsync(history.OrderBy(x => x.TagId).ThenBy(x => x.Ts).ToList(), default);

        // ── 采集器状态快照（假采集器）：A区通信差设备最差（10096 分），B区通信设备 12 分，A区正常设备 10 分 ──
        var now = ScadaTime.NowMs();
        Collector.Statuses.Add(new CollectorDeviceStatus(DevA1, "A区通信差设备", false, "connect timeout", now - 500, 2500, 3, 3, 5, now - 500, DeviceErrorCause.Communication, 2500, 4, 1));
        Collector.Statuses.Add(new CollectorDeviceStatus(DevA2, "A区正常设备", true, null, now - 500, 1000, 2, 0, 1, now - 500, DeviceErrorCause.None, 1000, 0, 1));
        Collector.Statuses.Add(new CollectorDeviceStatus(DevB1, "B区通信设备", true, null, now - 500, 500, 1, 1, 0, now - 500, DeviceErrorCause.None, 500, 2, 1));
    }
}

public sealed class FakeCollector : ICollectorControl
{
    public List<CollectorDeviceStatus> Statuses { get; } = [];
    private int _writeCalls;
    public int WriteCalls => Volatile.Read(ref _writeCalls);
    // 假采集器在用例执行期间反复被读取；每次取快照时刷新时间戳，避免慢 CI 中类初始化早于用例执行超过 60s 被判 stale。
    public IReadOnlyList<CollectorDeviceStatus> GetStatuses()
    {
        var now = ScadaTime.NowMs();
        return Statuses.Select(s => s with { LastPollTs = now - 500, StatusTs = now - 500 }).ToList();
    }
    public Task<CommandExecutionResult> WriteAsync(int deviceId, Tag tag, double value, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _writeCalls);
        return Task.FromResult(new CommandExecutionResult(false, "诊断测试：禁止写入"));
    }
    public void RequestReload() { }
}

/// <summary>
/// 评审项 23「AI 助手升级为设备故障诊断助手」验收测试：
/// 50 个预设诊断案例回归（7 类诊断 + 自然语言路由 + 权限 + 数据不足）、固定六段结构、
/// 证据可追溯原始记录、只读/无 PLC 写入能力、MCP 工具只读属性、确定性统计 100% 准确（精确相等于种子数据）。
/// </summary>
public sealed class AiFaultDiagnosisTests : IClassFixture<DiagnosisSite>
{
    private readonly DiagnosisSite _site;
    public AiFaultDiagnosisTests(DiagnosisSite site) => _site = site;

    private IServiceProvider Services => _site.Services;
    private HttpClient Admin => _site.ClientAsync("admin").GetAwaiter().GetResult();

    private static string P(object? v) => Convert.ToString(v, CultureInfo.InvariantCulture) ?? "";
    private static string Q(string s) => Uri.EscapeDataString(s);

    private async Task<HttpClient> AdminAsync() => await _site.ClientAsync("admin");

    private async Task<HttpClient> KeyAsync(int[]? areaIds = null, params string[] scopes)
    {
        var admin = await AdminAsync();
        var created = await Json(await admin.PostAsJsonAsync("/api/external/keys", new
        {
            name = "diag-key-" + Guid.NewGuid().ToString("N")[..8],
            scopes = scopes.Length == 0 ? new[] { "ReadTags", "ReadHistory", "ReadAlarms" } : scopes,
            areaIds,
            rateLimitPerMinute = 2000,
            notes = "fault diagnosis test"
        }));
        var secret = created.GetProperty("secret").GetString()!;
        var client = _site.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", secret);
        return client;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        var body = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {body}");
        return JsonDocument.Parse(body).RootElement;
    }

    private static async Task<HttpResponseMessage> GetAsync(HttpClient client, string url) => await client.GetAsync(url);

    private async Task<JsonElement> Report(HttpClient client, string kind, string query = "")
    {
        var url = $"/api/ai/diagnose/{kind}" + (string.IsNullOrEmpty(query) ? "" : "?" + query);
        var response = await GetAsync(client, url);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{kind} 失败：{(int)response.StatusCode} {body}");
        return JsonDocument.Parse(body).RootElement;
    }

    private static JsonElement Ev(JsonElement report, string metric, double? value = null) =>
        report.GetProperty("evidence").EnumerateArray().First(e =>
            e.GetProperty("metric").ValueKind == JsonValueKind.String && e.GetProperty("metric").GetString() == metric
            && (value is null || (e.GetProperty("value").ValueKind == JsonValueKind.Number && Math.Abs(e.GetProperty("value").GetDouble() - value.Value) < 0.01)));

    private static double EvValue(JsonElement report, string metric) => Ev(report, metric).GetProperty("value").GetDouble();

    private static double Metric(JsonElement ev, string key) => ev.GetProperty("metrics").GetProperty(key).GetDouble();

    private static bool HasFinding(JsonElement report, string code) =>
        report.GetProperty("findings").EnumerateArray().Any(f => f.GetProperty("code").GetString() == code);

    private static string Text(JsonElement el, string prop) => el.GetProperty(prop).GetString() ?? "";

    private static void AssertSixSections(JsonElement report)
    {
        var order = report.GetProperty("sectionOrder").EnumerateArray().Select(x => x.GetString()).ToArray();
        Assert.Equal(new[] { "findings", "evidence", "possibleCauses", "confirmations", "checkSteps", "dataSourcesAndTimeRange" }, order);
        Assert.Equal("findings", order[0]);
        Assert.True(report.GetProperty("evidence").GetArrayLength() > 0, "诊断报告至少应有数据证据");
        Assert.True(report.GetProperty("dataSources").GetArrayLength() > 0, "诊断报告应列出数据来源");
        Assert.True(report.TryGetProperty("timeRange", out _));
    }

    // ── 测试辅助 URL ────────────────────────────────────────────────────────────
    private string AnchorRange => $"from={_site.AnchorDayStart}&to={_site.AnchorDayEnd}";
    private string PrevRange => $"from={_site.PrevDayStart}&to={_site.PrevDayEnd}";

    // ── 50 个预设诊断案例 ───────────────────────────────────────────────────────
    public static IEnumerable<object[]> PresetCases()
    {
        var names = new[]
        {
            "停机-管理员-单线锚定日", "停机-管理员-按日期全厂汇总", "停机-按关键词匹配3号工站", "停机-无事件返回0次",
            "停机-仅未确认事件数据不足", "停机-操作员A本区可见/跨区403", "停机-非法时间范围400",
            "产量-白班对比夜班+200", "产量-夜班对比白班少200", "产量-自然语言夜班比白班少200", "产量-自定义时段对比",
            "产量-区域汇总双产线", "产量-无班次产线数据不足", "产量-非法日期400",
            "报警-锚定日前三名与仿真排除", "报警-top=1限制原因排序", "报警-B区密钥只见B区", "报警-操作员A只见A区/跨设备403",
            "报警-无报警记录数据不足", "报警-仅有仿真报警数据不足", "报警-非法areaId 400",
            "设备-管理员最差设备评分10096", "设备-排名第二B区12分", "设备-A区密钥只见A区设备", "设备-停用设备数据不足",
            "设备-不存在设备404", "设备-操作员A查B区403",
            "参数-相关系数精确+1/-1", "参数-无质检记录数据不足", "参数-非空质检桶不足数据不足", "参数-恒定参数序列无法计算",
            "参数-操作员A本区可算/跨区测点403", "参数-非法bucketMinutes 400", "参数-按设备过滤质检记录",
            "参数-默认近7天窗口可算", "维护-锚定日对比前日上升排名", "维护-默认近7天窗口", "维护-操作员A本区视角",
            "维护-B区密钥视角", "维护-无历史事件数据不足", "维护-非法对比区间400",
            "日报-管理员昨日全量", "日报-A区密钥范围", "日报-B区密钥范围", "日报-文本格式六段",
            "日报-空区域密钥数据不足", "日报-无排班区域数据不足", "日报-非法日期400",
            "自然语言-七类示例问法路由", "自然语言-无法识别问题400"
        };
        Assert.Equal(50, names.Length);
        return names.Select((name, i) => new object[] { i + 1, name });
    }

    [Theory]
    [MemberData(nameof(PresetCases))]
    public async Task PresetCase(int caseId, string name)
    {
        _ = name;
        var admin = await AdminAsync();
        switch (caseId)
        {
            case 1:
            {
                var r = await Report(admin, "downtime", $"lineId={_site.LineA}&{AnchorRange}");
                AssertSixSections(r);
                Assert.Equal("downtime", Text(r, "diagnosis"));
                Assert.Equal("partial", Text(r, "verdict"));
                Assert.True(r.GetProperty("canDetermine").GetBoolean());
                Assert.Contains("5 次", Text(r, "summary"));
                Assert.Contains("80 分钟", Text(r, "summary"));
                var lineEv = Ev(r, "downtime_count", 5);
                Assert.Equal(5, Metric(lineEv, "eventCount"));
                Assert.Equal(80, Metric(lineEv, "durationMinutes"));
                Assert.Equal(3, Metric(lineEv, "faultCount"));
                Assert.Equal(30, Metric(lineEv, "longestMinutes"));
                // 每条确认停机事件都有独立证据与原始记录引用，ID 可在 DowntimeEvents 中回查到。
                var eventEvs = r.GetProperty("evidence").EnumerateArray().Where(e => Text(e, "metric") == "downtime_event_minutes").ToList();
                Assert.Equal(5, eventEvs.Count);
                await using var rt = await Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>().CreateDbContextAsync();
                var rawIds = r.GetProperty("rawRecords").EnumerateArray().Where(x => Text(x, "kind") == "DowntimeEvent")
                    .Select(x => long.Parse(Text(x, "id"), CultureInfo.InvariantCulture)).ToHashSet();
                var dbIds = await rt.DowntimeEvents.Where(x => x.LineId == _site.LineA && x.StartTs >= _site.AnchorDayStart && x.StartTs < _site.AnchorDayEnd).Select(x => x.Id).ToListAsync();
                Assert.All(dbIds, id => Assert.Contains(id, rawIds));
                Assert.True(HasFinding(r, "downtime_reason_ranking"));
                Assert.Contains("机械故障", Text(r.GetProperty("possibleCauses").EnumerateArray().First(), "cause"));
                Assert.Equal(1, r.GetProperty("possibleCauses").EnumerateArray().First().GetProperty("evidenceIds").GetArrayLength());
                var gaps = r.GetProperty("gaps").EnumerateArray().Select(g => Text(g, "kind")).ToList();
                Assert.Contains("unconfirmed_downtime", gaps);
                Assert.Contains("missing_downtime_reason", gaps);
                break;
            }
            case 2:
            {
                var r = await Report(admin, "downtime", $"date={_site.AnchorDateText}");
                Assert.Equal("partial", Text(r, "verdict"));
                Assert.Contains(r.GetProperty("evidence").EnumerateArray(), e => Text(e, "metric") == "downtime_count" && Math.Abs(e.GetProperty("value").GetDouble() - 5) < 0.01 && Text(e, "statement").Contains("3号工站"));
                Assert.Contains(r.GetProperty("evidence").EnumerateArray(), e => Text(e, "metric") == "downtime_count" && Math.Abs(e.GetProperty("value").GetDouble() - 2) < 0.01 && Text(e, "statement").Contains("4号工站"));
                Assert.Contains("5 次", Text(r, "summary"));
                Assert.Contains("80 分钟", Text(r, "summary"));
                // 所有 7 条确认事件都被引用
                var eventCount = r.GetProperty("evidence").EnumerateArray().Count(e => Text(e, "metric") == "downtime_event_minutes");
                Assert.Equal(7, eventCount);
                break;
            }
            case 3:
            {
                var r = await Report(admin, "downtime", $"line=3号工站&{AnchorRange}");
                Assert.Contains("3号工站", Text(r, "summary"));
                Assert.Equal(5, EvValue(r, "downtime_count"));
                Assert.Equal(80, Metric(Ev(r, "downtime_count", 5), "durationMinutes"));
                break;
            }
            case 4:
            {
                var r = await Report(admin, "downtime", $"lineId={_site.LineB}&date=2025-01-05");
                Assert.Equal("answered", Text(r, "verdict"));
                Assert.True(r.GetProperty("canDetermine").GetBoolean());
                Assert.Contains("0 次", Text(r, "summary"));
                Assert.Equal(0, EvValue(r, "downtime_count"));
                Assert.Equal(0, r.GetProperty("possibleCauses").GetArrayLength());
                Assert.True(HasFinding(r, "no_downtime"));
                break;
            }
            case 5:
            {
                var r = await Report(admin, "downtime", $"lineId={_site.LineB}&date={_site.QuietDateText}");
                Assert.Equal("insufficient_data", Text(r, "verdict"));
                Assert.False(r.GetProperty("canDetermine").GetBoolean());
                Assert.Contains("数据不足", Text(r, "summary"));
                Assert.True(HasFinding(r, "insufficient_data"));
                Assert.Contains(r.GetProperty("gaps").EnumerateArray(), g => Text(g, "kind") == "unconfirmed_only" || Text(g, "kind") == "unconfirmed_downtime");
                Assert.Equal(0, r.GetProperty("possibleCauses").GetArrayLength());
                break;
            }
            case 6:
            {
                var opA = await _site.ClientAsync("opA");
                var ok = await Report(opA, "downtime", $"lineId={_site.LineA}&{AnchorRange}");
                Assert.Equal(5, EvValue(ok, "downtime_count"));
                var denied = await GetAsync(opA, $"/api/ai/diagnose/downtime?lineId={_site.LineB}&{AnchorRange}");
                Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
                var deniedArea = await GetAsync(opA, $"/api/ai/diagnose/downtime?areaId={_site.AreaB}&{AnchorRange}");
                Assert.Equal(HttpStatusCode.Forbidden, deniedArea.StatusCode);
                break;
            }
            case 7:
            {
                var bad = await GetAsync(admin, $"/api/ai/diagnose/downtime?lineId={_site.LineA}&from={_site.AnchorDayEnd}&to={_site.AnchorDayStart}");
                Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
                break;
            }
            case 8:
            {
                var r = await Report(admin, "output", $"lineId={_site.LineA}&date={_site.AnchorDateText}&shift=白班&compareShift=夜班");
                AssertSixSections(r);
                Assert.Equal("output", Text(r, "diagnosis"));
                var bAgg = Ev(r, "good_count", 300);
                var aAgg = r.GetProperty("evidence").EnumerateArray().First(e => Text(e, "metric") == "good_count" && Math.Abs(e.GetProperty("value").GetDouble() - 100) < 0.01);
                Assert.Equal(300, bAgg.GetProperty("value").GetDouble());
                Assert.Equal(100, aAgg.GetProperty("value").GetDouble());
                var bRecordId = "B:" + _site.At(_site.AnchorDate, 8).ToString(CultureInfo.InvariantCulture) + "-" + _site.At(_site.AnchorDate, 20).ToString(CultureInfo.InvariantCulture);
                var bRecordEv = r.GetProperty("evidence").EnumerateArray().First(e => Text(e, "recordType") == "OeeKpi" && Text(e, "recordId") == bRecordId);
                Assert.Equal(10, Metric(bRecordEv, "reject"));
                Assert.Equal(1, Metric(bRecordEv, "scrap"));
                var delta = Ev(r, "good_delta", 200);
                Assert.Equal(200, Metric(delta, "goodB") - Metric(delta, "goodA"));
                Assert.Contains("多 200 件", Text(r, "summary"));
                var raw = r.GetProperty("rawRecords").EnumerateArray().ToList();
                Assert.Contains(raw, x => Text(x, "kind") == "ProductionCountCorrection");
                Assert.True(r.GetProperty("possibleCauses").GetArrayLength() > 0);
                break;
            }
            case 9:
            {
                var r = await Report(admin, "output", $"lineId={_site.LineA}&date={_site.AnchorDateText}&shift=夜班&compareShift=白班");
                var delta = Ev(r, "good_delta", -200);
                Assert.Equal(-200, Metric(delta, "goodDelta"));
                Assert.Equal(100, Metric(delta, "goodB"));
                Assert.Equal(300, Metric(delta, "goodA"));
                Assert.Contains("少 200 件", Text(r, "summary"));
                break;
            }
            case 10:
            {
                var r = await Json(await admin.GetAsync($"/api/ai/diagnose?question={Q("为什么昨天夜班比白班少生产200件？")}"));
                Assert.Equal("output", Text(r, "diagnosis"));
                Assert.Contains("少 200 件", Text(r, "summary"));
                break;
            }
            case 11:
            {
                var from = _site.At(_site.AnchorDate, 8); var to = _site.At(_site.AnchorDate, 20);
                var nightEnd = _site.At(_site.AnchorDate.AddDays(1), 8);
                var r = await Report(admin, "output", $"lineId={_site.LineA}&from={from}&to={to}&compareFrom={to}&compareTo={nightEnd}");
                Assert.Equal(200, Metric(Ev(r, "good_delta", 200), "goodDelta"));
                break;
            }
            case 12:
            {
                var r = await Report(admin, "output", $"areaId={_site.AreaA}&date={_site.AnchorDateText}&shift=白班&compareShift=夜班");
                var delta = Ev(r, "good_delta", 200);
                Assert.Equal(300, Metric(delta, "goodB"));
                Assert.Equal(100, Metric(delta, "goodA"));
                // 2号工站无产量但仍在可见产线中，不产生额外产量。
                Assert.Contains(r.GetProperty("devices").EnumerateArray(), d => Text(d, "name") == "2号工站");
                break;
            }
            case 13:
            {
                var from = _site.At(_site.AnchorDate, 8); var to = _site.At(_site.AnchorDate, 20);
                var r = await Report(admin, "output", $"lineId={_site.LineC}&from={from}&to={to}&compareFrom={_site.PrevDayStart}&compareTo={_site.PrevDayEnd}");
                Assert.Equal("insufficient_data", Text(r, "verdict"));
                Assert.False(r.GetProperty("canDetermine").GetBoolean());
                Assert.Contains("数据不足", Text(r, "summary"));
                break;
            }
            case 14:
            {
                var bad = await GetAsync(admin, $"/api/ai/diagnose/output?lineId={_site.LineA}&date=2026-99-99&shift=白班&compareShift=夜班");
                Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
                break;
            }
            case 15:
            {
                var r = await Report(admin, "alarm", AnchorRange);
                AssertSixSections(r);
                Assert.Equal("alarm", Text(r, "diagnosis"));
                Assert.Equal("partial", Text(r, "verdict"));
                Assert.Contains("7 条", Text(r, "summary"));
                Assert.Contains("A高温报警", Text(r, "summary"));
                Assert.Contains("3 条", Text(r, "summary"));
                Assert.Equal(7d, EvValue(r, "alarm_count"));
                var groupEv = Ev(r, "alarm_group_count", 3);
                Assert.Equal(3, Metric(groupEv, "count"));
                Assert.Equal(2, Metric(groupEv, "annunciatedCount"));
                var causes = r.GetProperty("possibleCauses").EnumerateArray().ToList();
                Assert.Contains("A高温报警", Text(causes[0], "cause"));
                Assert.Contains("冷却水不足", Text(causes[0], "cause"));
                Assert.Equal("low", Text(causes[0], "confidence"));
                Assert.Contains("未验证", Text(causes[0], "cause"));
                Assert.Contains("未验证", Text(causes[0], "caveat"));
                Assert.Contains(r.GetProperty("confirmations").EnumerateArray(), c => Text(c, "item").Contains("仿真报警未纳入统计"));
                break;
            }
            case 16:
            {
                var r = await Report(admin, "alarm", $"top=1&{AnchorRange}");
                var causes = r.GetProperty("possibleCauses").EnumerateArray().ToList();
                Assert.Single(causes);
                Assert.Contains("A高温报警", Text(causes[0], "cause"));
                break;
            }
            case 17:
            {
                var client = await KeyAsync([_site.AreaB]);
                var r = await Report(client, "alarm", AnchorRange);
                Assert.Contains("2 条", Text(r, "summary"));
                Assert.Contains("B高温报警", Text(r, "summary"));
                Assert.DoesNotContain(r.GetProperty("evidence").EnumerateArray(), e => Text(e, "statement").Contains("A高温报警"));
                Assert.DoesNotContain(r.GetProperty("verifiedSequence").EnumerateArray(), e => Text(e, "title").Contains("A高温报警") || Text(e, "detail").Contains("A高温报警"));
                Assert.Equal(1, r.GetProperty("possibleCauses").EnumerateArray().First().GetProperty("evidenceIds").GetArrayLength());
                break;
            }
            case 18:
            {
                var opA = await _site.ClientAsync("opA");
                var r = await Report(opA, "alarm", AnchorRange);
                Assert.Contains("5 条", Text(r, "summary"));
                Assert.Contains("A高温报警", Text(r, "summary"));
                Assert.DoesNotContain(r.GetProperty("evidence").EnumerateArray(), e => Text(e, "statement").Contains("B高温报警"));
                var denied = await GetAsync(opA, $"/api/ai/diagnose/alarm?deviceId={_site.DeviceB}&{AnchorRange}");
                Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
                break;
            }
            case 19:
            {
                var r = await Report(admin, "alarm", $"date={_site.QuietDateText}");
                Assert.Equal("insufficient_data", Text(r, "verdict"));
                Assert.False(r.GetProperty("canDetermine").GetBoolean());
                Assert.Contains("数据不足", Text(r, "summary"));
                Assert.True(HasFinding(r, "insufficient_data"));
                break;
            }
            case 20:
            {
                var r = await Report(admin, "alarm", $"date={_site.SimOnlyDateText}");
                Assert.Equal("insufficient_data", Text(r, "verdict"));
                Assert.False(r.GetProperty("canDetermine").GetBoolean());
                Assert.Contains(r.GetProperty("gaps").EnumerateArray(), g => Text(g, "kind") == "simulated_alarms_only");
                Assert.Equal(0, r.GetProperty("possibleCauses").GetArrayLength());
                break;
            }
            case 21:
            {
                var bad = await GetAsync(admin, $"/api/ai/diagnose/alarm?areaId=0&{AnchorRange}");
                Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
                break;
            }
            case 22:
            {
                var r = await Report(admin, "device", "");
                AssertSixSections(r);
                Assert.Equal("device", Text(r, "diagnosis"));
                Assert.Equal("answered", Text(r, "verdict"));
                var worstEv = Ev(r, "comm_quality_score", 10096);
                Assert.Equal(10096, Metric(worstEv, "score"));
                Assert.Equal(0d, Metric(worstEv, "online"));
                Assert.Contains("A区通信差设备", Text(r, "summary"));
                Assert.Contains("10096", Text(r, "summary"));
                Assert.Contains("10096 分", Text(worstEv, "statement"));
                Assert.Contains("设备离线", Text(r.GetProperty("possibleCauses").EnumerateArray().First(), "cause"));
                Assert.Contains("10000", Text(r.GetProperty("possibleCauses").EnumerateArray().First(), "basis"));
                break;
            }
            case 23:
            {
                var r = await Report(admin, "device", "top=2");
                Assert.Contains(r.GetProperty("evidence").EnumerateArray(), e => Text(e, "metric") == "comm_quality_score" && Math.Abs(e.GetProperty("value").GetDouble() - 12) < 0.01 && Metric(e, "timeoutCount") == 2 && Metric(e, "reconnectAttempts") == 1);
                Assert.Contains(r.GetProperty("evidence").EnumerateArray(), e => Text(e, "metric") == "comm_quality_score" && Math.Abs(e.GetProperty("value").GetDouble() - 10) < 0.01 && Metric(e, "commFailures") == 1);
                var rank = r.GetProperty("findings").EnumerateArray().First(f => Text(f, "code") == "comm_ranking");
                Assert.Contains("B区通信设备 12 分", Text(rank, "detail"));
                break;
            }
            case 24:
            {
                var client = await KeyAsync([_site.AreaA]);
                var r = await Report(client, "device", "");
                Assert.Contains("A区通信差设备", Text(r, "summary"));
                Assert.DoesNotContain(r.GetProperty("devices").EnumerateArray(), d => Text(d, "name") == "B区通信设备");
                Assert.DoesNotContain(r.GetProperty("evidence").EnumerateArray(), e => Text(e, "statement").Contains("B区通信设备"));
                break;
            }
            case 25:
            {
                var r = await Report(admin, "device", $"deviceId={_site.DeviceB}");
                Assert.Equal("insufficient_data", Text(r, "verdict"));
                Assert.False(r.GetProperty("canDetermine").GetBoolean());
                Assert.Contains("已停用", Text(r, "summary"));
                break;
            }
            case 26:
            {
                var nf = await GetAsync(admin, "/api/ai/diagnose/device?deviceId=999999");
                Assert.Equal(HttpStatusCode.NotFound, nf.StatusCode);
                break;
            }
            case 27:
            {
                var opA = await _site.ClientAsync("opA");
                var denied = await GetAsync(opA, $"/api/ai/diagnose/device?areaId={_site.AreaB}");
                Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
                break;
            }
            case 28:
            {
                var r = await Report(admin, "parameter", $"tagIds={_site.TagParam1},{_site.TagParam2}&{AnchorRange}&bucketMinutes=60");
                AssertSixSections(r);
                Assert.Equal("parameter", Text(r, "diagnosis"));
                Assert.Equal("partial", Text(r, "verdict"));
                var rEvs = r.GetProperty("evidence").EnumerateArray().Where(e => Text(e, "metric") == "pearson_r").ToList();
                Assert.Equal(2, rEvs.Count);
                var p1Ev = rEvs.First(e => Text(e, "recordId") == _site.TagParam1.ToString(CultureInfo.InvariantCulture));
                var p2Ev = rEvs.First(e => Text(e, "recordId") == _site.TagParam2.ToString(CultureInfo.InvariantCulture));
                Assert.Equal(1.0, p1Ev.GetProperty("value").GetDouble(), 3);
                Assert.Equal(-1.0, p2Ev.GetProperty("value").GetDouble(), 3);
                Assert.Equal(8, Metric(p1Ev, "pairedBuckets"));
                Assert.Equal(8, Metric(p1Ev, "goodSamples"));
                Assert.Equal(16, Metric(p1Ev, "excludedSamples"));
                Assert.Equal(50, Metric(p1Ev, "overallNgRate"));
                var overallEv = r.GetProperty("evidence").EnumerateArray().First(e => Text(e, "metric") == "ng_rate" && Text(e, "recordType") == "QualityInspection");
                Assert.Equal(32, Metric(overallEv, "total"));
                Assert.Equal(16, Metric(overallEv, "ng"));
                var causes = r.GetProperty("possibleCauses").EnumerateArray().ToList();
                Assert.Equal(2, causes.Count);
                Assert.Contains("参数A", Text(causes[0], "cause"));
                Assert.Contains("1.0000", Text(causes[0], "basis"));
                Assert.Contains("不代表因果", Text(causes[0], "caveat") ?? "");
                Assert.Contains("参数B", Text(causes[1], "cause"));
                Assert.Contains("-1.0000", Text(causes[1], "basis"));
                Assert.Contains(r.GetProperty("rawRecords").EnumerateArray(), x => Text(x, "kind") == "QualityInspection");
                Assert.True(HasFinding(r, "parameter_correlation"));
                break;
            }
            case 29:
            {
                var r = await Report(admin, "parameter", $"tagIds={_site.TagParam1}&date=2025-01-05&bucketMinutes=60");
                Assert.Equal("insufficient_data", Text(r, "verdict"));
                Assert.False(r.GetProperty("canDetermine").GetBoolean());
                Assert.Contains("数据不足", Text(r, "summary"));
                break;
            }
            case 30:
            {
                var from = _site.At(_site.AnchorDate, 8); var to = _site.At(_site.AnchorDate, 10);
                var r = await Report(admin, "parameter", $"tagIds={_site.TagParam1}&from={from}&to={to}&bucketMinutes=60");
                Assert.Equal("insufficient_data", Text(r, "verdict"));
                Assert.Contains("2 个", Text(r, "summary"));
                Assert.False(r.GetProperty("canDetermine").GetBoolean());
                break;
            }
            case 31:
            {
                var r = await Report(admin, "parameter", $"tagIds={_site.TagParam3}&{AnchorRange}&bucketMinutes=60");
                Assert.Equal("insufficient_data", Text(r, "verdict"));
                Assert.False(r.GetProperty("canDetermine").GetBoolean());
                Assert.Contains(r.GetProperty("gaps").EnumerateArray(), g => Text(g, "kind") == "constant_series");
                Assert.Equal(0, r.GetProperty("possibleCauses").GetArrayLength());
                break;
            }
            case 32:
            {
                var opA = await _site.ClientAsync("opA");
                var r = await Report(opA, "parameter", $"tagIds={_site.TagParam1},{_site.TagParam2}&{AnchorRange}&bucketMinutes=60");
                Assert.Equal(1.0, r.GetProperty("evidence").EnumerateArray().First(e => Text(e, "metric") == "pearson_r" && Text(e, "recordId") == _site.TagParam1.ToString(CultureInfo.InvariantCulture)).GetProperty("value").GetDouble(), 3);
                var denied = await GetAsync(opA, $"/api/ai/diagnose/parameter?tagIds={_site.TagB}&{AnchorRange}");
                Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
                break;
            }
            case 33:
            {
                var bad = await GetAsync(admin, $"/api/ai/diagnose/parameter?tagIds={_site.TagParam1}&{AnchorRange}&bucketMinutes=1");
                Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
                break;
            }
            case 34:
            {
                var r = await Report(admin, "parameter", $"tagIds={_site.TagParam1},{_site.TagParam2}&deviceId={_site.DevA1}&{AnchorRange}&bucketMinutes=60");
                Assert.Equal(1.0, r.GetProperty("evidence").EnumerateArray().First(e => Text(e, "metric") == "pearson_r" && Text(e, "recordId") == _site.TagParam1.ToString(CultureInfo.InvariantCulture)).GetProperty("value").GetDouble(), 3);
                var bad = await GetAsync(admin, $"/api/ai/diagnose/parameter?tagIds={_site.TagParam1}&deviceId={_site.DevA2}&{AnchorRange}");
                Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
                break;
            }
            case 35:
            {
                var r = await Report(admin, "parameter", $"tagIds={_site.TagParam1},{_site.TagParam2}&bucketMinutes=60");
                Assert.NotEqual("insufficient_data", Text(r, "verdict"));
                var rEvs = r.GetProperty("evidence").EnumerateArray().Where(e => Text(e, "metric") == "pearson_r").ToList();
                break;
            }
            case 36:
            {
                var r = await Report(admin, "maintenance", $"{AnchorRange}&compareFrom={_site.PrevDayStart}&compareTo={_site.PrevDayEnd}");
                AssertSixSections(r);
                Assert.Equal("maintenance", Text(r, "diagnosis"));
                Assert.True(HasFinding(r, "fault_frequency_rising"));
                var totals = Ev(r, "fault_frequency_totals", 5);
                Assert.Equal(5, Metric(totals, "recentLineFaults"));
                Assert.Equal(1, Metric(totals, "previousLineFaults"));
                Assert.Equal(7, Metric(totals, "recentAllStops"));
                Assert.Equal(1, Metric(totals, "previousAllStops"));
                Assert.Equal(7, Metric(totals, "recentAlarms"));
                Assert.Equal(3, Metric(totals, "previousAlarms"));
                var top = r.GetProperty("findings").EnumerateArray().First(f => Text(f, "code") == "fault_frequency_rising");
                Assert.Contains("A区设备", Text(top, "title"));
                Assert.Contains("+4 次", Text(top, "title"));
                Assert.Contains(r.GetProperty("rawRecords").EnumerateArray(), x => Text(x, "kind") == "DowntimeEvent");
                Assert.Contains(r.GetProperty("rawRecords").EnumerateArray(), x => Text(x, "kind") == "AlarmEvent");
                break;
            }
            case 37:
            {
                var r = await Report(admin, "maintenance", "");
                Assert.True(HasFinding(r, "fault_frequency_rising"));
                var top = r.GetProperty("findings").EnumerateArray().First(f => Text(f, "code") == "fault_frequency_rising");
                Assert.Contains("A区设备", Text(top, "title"));
                break;
            }
            case 38:
            {
                var opA = await _site.ClientAsync("opA");
                var r = await Report(opA, "maintenance", $"{AnchorRange}&compareFrom={_site.PrevDayStart}&compareTo={_site.PrevDayEnd}");
                Assert.True(HasFinding(r, "fault_frequency_rising"));
                var top = r.GetProperty("findings").EnumerateArray().First(f => Text(f, "code") == "fault_frequency_rising");
                Assert.Contains("A区设备", Text(top, "title"));
                Assert.DoesNotContain(r.GetProperty("devices").EnumerateArray(), d => Text(d, "name") == "4号工站");
                Assert.DoesNotContain(r.GetProperty("findings").EnumerateArray(), f => Text(f, "code") == "fault_frequency_ranking" && Text(f, "detail").Contains("4号工站"));
                break;
            }
            case 39:
            {
                var client = await KeyAsync([_site.AreaB]);
                var r = await Report(client, "maintenance", $"{AnchorRange}&compareFrom={_site.PrevDayStart}&compareTo={_site.PrevDayEnd}");
                var top = r.GetProperty("findings").EnumerateArray().First(f => Text(f, "code") == "fault_frequency_rising");
                Assert.Contains("4号工站", Text(top, "title"));
                Assert.Contains("+2 次", Text(top, "title"));
                Assert.DoesNotContain(r.GetProperty("devices").EnumerateArray(), d => Text(d, "name") == "3号工站");
                break;
            }
            case 40:
            {
                var dayStart = _site.AnchorDayStart - 30 * 86_400_000L;
                var r = await Report(admin, "maintenance", $"from={dayStart}&to={dayStart + 86_400_000L}");
                Assert.Equal("insufficient_data", Text(r, "verdict"));
                Assert.False(r.GetProperty("canDetermine").GetBoolean());
                Assert.Contains("数据不足", Text(r, "summary"));
                Assert.True(HasFinding(r, "insufficient_data"));
                break;
            }
            case 41:
            {
                var bad = await GetAsync(admin, $"/api/ai/diagnose/maintenance?{AnchorRange}&compareFrom={_site.PrevDayEnd}&compareTo={_site.PrevDayStart}");
                Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
                break;
            }
            case 42:
            {
                var r = await Report(admin, "daily-report", $"date={_site.AnchorDateText}");
                AssertSixSections(r);
                Assert.Equal("daily-report", Text(r, "diagnosis"));
                var ev = Ev(r, "good_count", 460);
                Assert.Equal(460, Metric(ev, "good"));
                Assert.Equal(16, Metric(ev, "reject"));
                Assert.Equal(1, Metric(ev, "scrap"));
                Assert.Equal(477, Metric(ev, "total"));
                Assert.Equal(95, Metric(ev, "downMinutes"));
                Assert.Equal(70, Metric(ev, "faultMinutes"));
                Assert.Equal(16, Metric(r.GetProperty("evidence").EnumerateArray().First(e => Text(e, "metric") == "ng_rate"), "ng"));
                Assert.Equal(32, Metric(r.GetProperty("evidence").EnumerateArray().First(e => Text(e, "metric") == "ng_rate"), "total"));
                Assert.Contains("良品 460 件", Text(r, "summary"));
                Assert.Contains("总产量 477 件", Text(r, "summary"));
                Assert.Contains("非仿真报警 7 条", Text(r, "summary"));
                Assert.Contains("已确认停机 7 次", Text(r, "summary"));
                Assert.Contains("质检 32 条（不良 16 条，50%）", Text(r, "summary"));
                Assert.Contains(r.GetProperty("rawRecords").EnumerateArray(), x => Text(x, "kind") == "ProductionCountCorrection");
                Assert.Contains(r.GetProperty("rawRecords").EnumerateArray(), x => Text(x, "kind") == "QualityInspection");
                Assert.True(HasFinding(r, "production_overview"));
                Assert.True(HasFinding(r, "exception_overview"));
                break;
            }
            case 43:
            {
                var client = await KeyAsync([_site.AreaA]);
                var r = await Report(client, "daily-report", $"date={_site.AnchorDateText}");
                Assert.Equal(400, Metric(Ev(r, "good_count", 400), "good"));
                Assert.Equal(415, Metric(Ev(r, "good_count", 400), "total"));
                Assert.Contains("非仿真报警 5 条", Text(r, "summary"));
                Assert.Contains("已确认停机 5 次", Text(r, "summary"));
                Assert.DoesNotContain(r.GetProperty("devices").EnumerateArray(), d => Text(d, "name") == "4号工站");
                break;
            }
            case 44:
            {
                var client = await KeyAsync([_site.AreaB]);
                var r = await Report(client, "daily-report", $"date={_site.AnchorDateText}");
                Assert.Equal(60, Metric(Ev(r, "good_count", 60), "good"));
                Assert.Equal(62, Metric(Ev(r, "good_count", 60), "total"));
                Assert.Contains("非仿真报警 2 条", Text(r, "summary"));
                Assert.Contains("已确认停机 2 次", Text(r, "summary"));
                Assert.Contains(r.GetProperty("confirmations").EnumerateArray(), c => Text(c, "item").Contains("质量数据缺失"));
                break;
            }
            case 45:
            {
                var resp = await GetAsync(admin, $"/api/ai/diagnose/daily-report?date={_site.AnchorDateText}&format=text");
                Assert.True(resp.IsSuccessStatusCode);
                Assert.Equal("text/plain", resp.Content.Headers.ContentType?.MediaType);
                var text = await resp.Content.ReadAsStringAsync();
                var headings = new[] { "一、发现的问题", "二、相关数据证据", "三、可能原因及排序", "四、需要进一步确认的事项", "五、建议检查步骤", "六、数据来源与查询时间范围" };
                var idx = -1;
                foreach (var h in headings)
                {
                    var at = text.IndexOf(h, StringComparison.Ordinal);
                    Assert.True(at > idx, $"缺少或顺序错误：{h}\n{text}");
                    idx = at;
                }
                Assert.Contains("良品 460 件", text);
                Assert.Contains("数据来源与查询时间范围", text);
                break;
            }
            case 46:
            {
                var client = await KeyAsync([_site.AreaEmpty]);
                var r = await Report(client, "daily-report", $"date={_site.AnchorDateText}");
                Assert.Equal("insufficient_data", Text(r, "verdict"));
                Assert.False(r.GetProperty("canDetermine").GetBoolean());
                Assert.Contains("数据不足", Text(r, "summary"));
                Assert.True(HasFinding(r, "insufficient_data"));
                break;
            }
            case 47:
            {
                var client = await KeyAsync([_site.AreaNoShift]);
                var r = await Report(client, "daily-report", $"date={_site.AnchorDateText}");
                Assert.Equal("insufficient_data", Text(r, "verdict"));
                Assert.False(r.GetProperty("canDetermine").GetBoolean());
                Assert.Contains("数据不足", Text(r, "summary"));
                break;
            }
            case 48:
            {
                var bad = await GetAsync(admin, "/api/ai/diagnose/daily-report?date=2026-13-40");
                Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
                break;
            }
            case 49:
            {
                var zone = _site.Zone;
                var now = ScadaTime.NowMs();
                var routes = new (string Q, string Kind)[]
                {
                    ("为什么今天3号工站频繁停机？", "downtime"),
                    ("为什么夜班比白班少生产200件？", "output"),
                    ("最近一周出现最多的故障是什么？", "alarm"),
                    ("哪台设备通信质量最差？", "device"),
                    ("不良率变化与哪些参数有关？", "parameter"),
                    ("哪些设备的故障频率正在上升？", "maintenance"),
                    ("生成昨天的生产和异常报告？", "daily-report")
                };
                foreach (var (q, kind) in routes)
                {
                    var (req, err) = AiFaultDiagnosis.RouteQuestion(q, zone, now);
                    Assert.Null(err);
                    Assert.Equal(kind, req!.Kind);
                }
                var (downtime, _) = AiFaultDiagnosis.RouteQuestion("为什么今天3号工站频繁停机？", zone, now);
                Assert.Equal("3号工站", downtime!.LineKeyword);
                var (output, _) = AiFaultDiagnosis.RouteQuestion("为什么夜班比白班少生产200件？", zone, now);
                Assert.Equal("夜班", output!.Shift);
                Assert.Equal("白班", output.CompareShift);
                var (alarm, _) = AiFaultDiagnosis.RouteQuestion("最近一周出现最多的故障是什么？", zone, now);
                Assert.Equal(7, (alarm!.To is not null ? long.Parse(alarm.To, CultureInfo.InvariantCulture) - long.Parse(alarm.From!, CultureInfo.InvariantCulture) : 0) / 86_400_000L);
                var (daily, _) = AiFaultDiagnosis.RouteQuestion("生成昨天的生产和异常报告？", zone, now);
                Assert.NotNull(daily!.Date);
                var resp = await Json(await admin.GetAsync($"/api/ai/diagnose?question={Q("为什么昨天夜班比白班少生产200件？")}"));
                Assert.Equal("output", Text(resp, "diagnosis"));
                break;
            }
            case 50:
            {
                var bad = await GetAsync(admin, $"/api/ai/diagnose?question={Q("今天午饭吃什么？")}");
                Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
                break;
            }
        }
    }

    // ── 验收标准专项测试 ────────────────────────────────────────────────────────

    [Fact]
    public async Task FixedStructure_IsPresentForAllSevenScenarios()
    {
        var admin = await AdminAsync();
        var urls = new[]
        {
            $"/api/ai/diagnose/downtime?date={_site.AnchorDateText}",
            $"/api/ai/diagnose/output?lineId={_site.LineA}&date={_site.AnchorDateText}&shift=白班&compareShift=夜班",
            $"/api/ai/diagnose/alarm?{AnchorRange}",
            "/api/ai/diagnose/device",
            $"/api/ai/diagnose/parameter?tagIds={_site.TagParam1},{_site.TagParam2}&{AnchorRange}&bucketMinutes=60",
            $"/api/ai/diagnose/maintenance?{AnchorRange}&compareFrom={_site.PrevDayStart}&compareTo={_site.PrevDayEnd}",
            $"/api/ai/diagnose/daily-report?date={_site.AnchorDateText}"
        };
        foreach (var url in urls)
        {
            var report = await Json(await admin.GetAsync(url));
            AssertSixSections(report);
            Assert.True(report.TryGetProperty("findings", out _));
            Assert.True(report.TryGetProperty("possibleCauses", out _));
            Assert.True(report.TryGetProperty("confirmations", out _));
            Assert.True(report.TryGetProperty("checkSteps", out _));
            // 每条发现与原因引用的证据 ID 必须存在于证据列表；每个来源带时间范围与记录数。
            var evidenceIds = report.GetProperty("evidence").EnumerateArray().Select(e => Text(e, "id")).ToHashSet();
            foreach (var f in report.GetProperty("findings").EnumerateArray())
                foreach (var id in f.GetProperty("evidenceIds").EnumerateArray())
                    Assert.True(id.GetString() is { } sid && evidenceIds.Contains(sid), $"finding 引用了不存在的证据 {id}");
            foreach (var c in report.GetProperty("possibleCauses").EnumerateArray())
                foreach (var id in c.GetProperty("evidenceIds").EnumerateArray())
                    Assert.True(id.GetString() is { } sid && evidenceIds.Contains(sid), $"cause 引用了不存在的证据 {id}");
            foreach (var s in report.GetProperty("dataSources").EnumerateArray())
            {
                Assert.True(s.GetProperty("from").GetInt64() <= s.GetProperty("to").GetInt64());
                Assert.True(s.GetProperty("recordCount").GetInt32() >= 0);
            }
            // JSON 固定字段顺序契约：sectionOrder 显式声明六个章节。
            Assert.Equal(6, report.GetProperty("sectionOrder").GetArrayLength());
        }
    }

    [Fact]
    public async Task ReadOnlyGuarantees_DiagnoseRoutesAreGetOnly_AndNeverWritePlc()
    {
        var admin = await AdminAsync();
        var beforeWrites = _site.Collector.WriteCalls;
        // 所有诊断入口只接受 GET；POST 必须被拒绝（405）。
        foreach (var path in new[]
        {
            "/api/ai/diagnose?question=哪台设备通信质量最差",
            $"/api/ai/diagnose/downtime?date={_site.AnchorDateText}",
            $"/api/ai/diagnose/device",
            $"/api/ai/diagnose/daily-report?date={_site.AnchorDateText}"
        })
        {
            var post = await admin.PostAsync(path, null);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, post.StatusCode);
        }
        // 跑完全部七类诊断与自然语言入口后，采集器写入调用仍为 0。
        foreach (var url in new[]
        {
            "/api/ai/diagnose?question=" + Q("最近一周出现最多的故障是什么？"),
            $"/api/ai/diagnose/downtime?date={_site.AnchorDateText}",
            $"/api/ai/diagnose/output?lineId={_site.LineA}&date={_site.AnchorDateText}&shift=白班&compareShift=夜班",
            $"/api/ai/diagnose/alarm?{AnchorRange}",
            "/api/ai/diagnose/device",
            $"/api/ai/diagnose/parameter?tagIds={_site.TagParam1},{_site.TagParam2}&{AnchorRange}&bucketMinutes=60",
            $"/api/ai/diagnose/maintenance?{AnchorRange}&compareFrom={_site.PrevDayStart}&compareTo={_site.PrevDayEnd}",
            $"/api/ai/diagnose/daily-report?date={_site.AnchorDateText}"
        })
        {
            var r = await admin.GetAsync(url);
            Assert.True(r.IsSuccessStatusCode, $"{url}: {(int)r.StatusCode}");
        }
        Assert.Equal(beforeWrites, _site.Collector.WriteCalls);
        // 诊断引擎为静态只读实现：除只读任务队列 AiDiagnosisJobService 外不注册其他诊断后台服务，也不依赖任何 AI/LLM 在线服务。
        var hostedTypes = Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().Select(x => x.GetType().Name).ToList();
        Assert.DoesNotContain(hostedTypes, n => n.Contains("Diagnos", StringComparison.OrdinalIgnoreCase)
            && n != nameof(AiDiagnosisJobService));
        var backendTypes = typeof(AiFaultDiagnosis).Assembly.GetTypes().Where(t => t.Name.Contains("FaultDiagnosis")).ToList();
        Assert.NotEmpty(backendTypes);
        Assert.All(backendTypes, t => Assert.Null(Array.Find(t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static),
            m => m.Name is "WriteAsync" or "WriteIdentifiedAsync" or "WriteTextAsync")));
        // MCP 的 8 个诊断工具全部标记 ReadOnly=true、Destructive=false。
        var mcpType = typeof(AiFaultDiagnosis).Assembly.GetType("Scada.Server.Mcp.McpFaultDiagnosisTools");
        Assert.NotNull(mcpType);
        var tools = mcpType!.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
            .Select(m => (Method: m, Attr: m.GetCustomAttribute<ModelContextProtocol.Server.McpServerToolAttribute>(false)))
            .Where(x => x.Attr is not null).ToList();
        Assert.Equal(8, tools.Count);
        Assert.All(tools, x =>
        {
            Assert.True(x.Attr!.ReadOnly);
            Assert.False(x.Attr.Destructive);
            Assert.False(x.Attr.OpenWorld);
            Assert.True(x.Attr.UseStructuredContent);
        });
        Assert.Equal(8, tools.Select(x => x.Attr!.Name).Distinct().Count());
    }

    [Fact]
    public async Task Permissions_AreEnforced_ForJwtAndApiKey_AndMcpCallerIdentityRespectsScope()
    {
        var admin = await AdminAsync();
        // 区域受限 API 密钥：始终不能跨区查看产线/报警/设备，显式跨区返回 403。
        var keyA = await KeyAsync([_site.AreaA]);
        var ok = await Report(keyA, "downtime", $"lineId={_site.LineA}&{AnchorRange}");
        Assert.Equal(5, EvValue(ok, "downtime_count"));
        Assert.Equal(HttpStatusCode.Forbidden, (await keyA.GetAsync($"/api/ai/diagnose/downtime?lineId={_site.LineB}&{AnchorRange}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await keyA.GetAsync($"/api/ai/diagnose/downtime?areaId={_site.AreaB}&{AnchorRange}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await keyA.GetAsync($"/api/ai/diagnose/alarm?areaId={_site.AreaB}&{AnchorRange}")).StatusCode);

        // 仅有只读历史范围、缺少报警/标签范围时：报警与设备诊断被 403（不绕过原有 API 密钥 Scope 校验）。
        var historyOnly = await KeyAsync(null, "ReadHistory");
        Assert.Equal(HttpStatusCode.OK, (await historyOnly.GetAsync($"/api/ai/diagnose/downtime?lineId={_site.LineA}&{AnchorRange}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await historyOnly.GetAsync($"/api/ai/diagnose/alarm?{AnchorRange}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await historyOnly.GetAsync("/api/ai/diagnose/device")).StatusCode);

        // 运维操作员（A区 JWT）：跨区报警/设备/参数测点一律 403，且响应不包含 B 区数据。
        var opA = await _site.ClientAsync("opA");
        foreach (var url in new[]
        {
            $"/api/ai/diagnose/alarm?deviceId={_site.DeviceB}&{AnchorRange}",
            $"/api/ai/diagnose/device?deviceId={_site.DeviceB}",
            $"/api/ai/diagnose/parameter?tagIds={_site.TagB}&{AnchorRange}",
            $"/api/ai/diagnose/daily-report?areaId={_site.AreaB}&date={_site.AnchorDateText}",
            $"/api/ai/diagnose/maintenance?lineId={_site.LineB}&{AnchorRange}"
        })
        {
            var denied = await opA.GetAsync(url);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        }
        // MCP 身份解析：受限区域密钥生成调用者身份时保留外部 Scopes/AreaIds（通过反射验证既有 Authorization 组件）。
        var identType = typeof(AiFaultDiagnosis).Assembly.GetType("Scada.Server.Mcp.McpCallerIdentity");
        Assert.NotNull(identType);
        Assert.NotNull(identType!.GetProperty("ExternalScopes"));
        Assert.NotNull(identType.GetProperty("AreaIds"));
        Assert.NotNull(identType.GetMethod("ForKey", BindingFlags.Public | BindingFlags.Static));
    }
}