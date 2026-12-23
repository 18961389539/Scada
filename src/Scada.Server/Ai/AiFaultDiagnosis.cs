using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Engine.Oee;
using Scada.Server.Endpoints;

namespace Scada.Server.Ai;

/// <summary>
/// 设备故障诊断引擎（评审项 23）。纯只读：只查询配置库、运行库、历史库与采集器状态快照，
/// 不调用任何控制/写入接口，也不作为后台服务注册，AI 不可用时不影响采集与设备运行。
/// 每个诊断都返回固定六段结构；数据不足时显式输出“无法判断”，不编造原因。
/// </summary>
public static partial class AiFaultDiagnosis
{
    public const long MinuteMs = 60_000L, HourMs = 3_600_000L, DayMs = 86_400_000L;
    public const int MaxRangeDays = 62;
    public const int MaxParameterDays = 31;
    public const int MaxEvidenceRecords = 200;
    public const int MinPairedBuckets = 6;

    public static async Task<AiFaultDiagnosisResult> RunAsync(
        AiFaultDiagnosisRequest request, AccessContext access, IServiceProvider services, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Kind))
            return AiFaultDiagnosisResult.Fail(400, $"缺少诊断类型（可选：{string.Join(" / ", AiFaultDiagnosisKinds.All)}）");
        var kind = AiFaultDiagnosisKinds.Normalize(request.Kind);
        if (!AiFaultDiagnosisKinds.IsKnown(kind))
            return AiFaultDiagnosisResult.Fail(400, $"未知的诊断类型：{request.Kind}（可选：{string.Join(" / ", AiFaultDiagnosisKinds.All)}）");

        var question = string.IsNullOrWhiteSpace(request.Question) ? AiFaultDiagnosisKinds.Title(kind) : request.Question.Trim();
        var req = request with { Kind = kind, Question = question };
        var result = kind switch
        {
            AiFaultDiagnosisKinds.Downtime => await DowntimeAsync(req, access, services, ct),
            AiFaultDiagnosisKinds.Output => await OutputAsync(req, access, services, ct),
            AiFaultDiagnosisKinds.Alarm => await AlarmAsync(req, access, services, ct),
            AiFaultDiagnosisKinds.Device => await DeviceAsync(req, access, services, ct),
            AiFaultDiagnosisKinds.Parameter => await ParameterAsync(req, access, services, ct),
            AiFaultDiagnosisKinds.Maintenance => await MaintenanceAsync(req, access, services, ct),
            AiFaultDiagnosisKinds.DailyReport => await DailyReportAsync(req, access, services, ct),
            _ => AiFaultDiagnosisResult.Fail(400, $"未知的诊断类型：{request.Kind}")
        };
        return AttachHistoricalCases(result, services);
    }

    // 经验回流：诊断完成后附带人工确认过的同类历史故障（独立评测集不参与检索）。
    private static AiFaultDiagnosisResult AttachHistoricalCases(AiFaultDiagnosisResult result, IServiceProvider services)
    {
        if (result.Report is not { } report) return result;
        var store = services.GetService<AiDiagnosisCaseService>();
        if (store is null) return result;
        var similar = store.FindSimilar(report);
        return similar.Count == 0 ? result : result with { Report = report with { HistoricalCases = similar } };
    }

    /// <summary>自然语言入口：把“为什么今天3号工站频繁停机？”等固定问法映射为对应诊断请求（确定性规则，不调用外部模型）。</summary>
    public static async Task<AiFaultDiagnosisResult> AskAsync(string? question, AccessContext access, IServiceProvider services, CancellationToken ct)
    {
        var zone = services.GetService<OeeService>()?.Zone ?? TimeZoneInfo.Local;
        var routed = RouteQuestion(question, zone, ScadaTime.NowMs());
        if (routed.Error is not null) return AiFaultDiagnosisResult.Fail(400, routed.Error);
        return await RunAsync(routed.Request!, access, services, ct);
    }

    public static (AiFaultDiagnosisRequest? Request, string? Error) RouteQuestion(string? question, TimeZoneInfo zone, long now)
    {
        var q = (question ?? string.Empty).Trim();
        if (q.Length == 0)
            return (null, $"请提供 question，或直接调用 /api/ai/diagnose/{{kind}}（{string.Join(" / ", AiFaultDiagnosisKinds.All)}）");
        if (q.Length > 300) return (null, "question 长度不能超过 300 个字符");

        var today = LocalDate(now, zone);
        var hasExplicitDate = TryParseQuestionDate(q, today, out var explicitDate);

        static bool HasAny(string text, params string[] words) => words.Any(text.Contains);

        string? DateFor(bool defaultYesterday)
        {
            if (hasExplicitDate) return explicitDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (q.Contains("今天") || q.Contains("今日")) return today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (q.Contains("昨天") || q.Contains("昨日")) return today.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return defaultYesterday ? today.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
        }

        (string? From, string? To) RangeFromQuestion(int defaultDays)
        {
            if (q.Contains("今天") || q.Contains("今日"))
                return (LocalDateStart(today, zone).ToString(CultureInfo.InvariantCulture), now.ToString(CultureInfo.InvariantCulture));
            if (q.Contains("昨天") || q.Contains("昨日"))
            {
                var d = today.AddDays(-1);
                return (LocalDateStart(d, zone).ToString(CultureInfo.InvariantCulture),
                    LocalDateStart(today, zone).ToString(CultureInfo.InvariantCulture));
            }
            if (hasExplicitDate)
            {
                var start = LocalDateStart(explicitDate, zone);
                var end = LocalDateStart(explicitDate.AddDays(1), zone);
                return (start.ToString(CultureInfo.InvariantCulture), Math.Min(end, now).ToString(CultureInfo.InvariantCulture));
            }
            var days = ParseRecentDays(q) ?? defaultDays;
            return ((now - days * DayMs).ToString(CultureInfo.InvariantCulture), now.ToString(CultureInfo.InvariantCulture));
        }

        var lineKeyword = MatchLineKeyword(q);

        // 1) 自动日报
        if (q.Contains("日报") || (q.Contains("报告") && HasAny(q, "生产", "异常")))
        {
            return (new AiFaultDiagnosisRequest(AiFaultDiagnosisKinds.DailyReport, q, Date: DateFor(defaultYesterday: true)), null);
        }

        // 2) 维护建议：故障频率是否上升
        if (q.Contains("维护") || HasAny(q, "故障频率", "故障次数", "故障率") && HasAny(q, "上升", "升高", "增加", "趋势", "下降"))
        {
            var (from, to) = RangeFromQuestion(7);
            return (new AiFaultDiagnosisRequest(AiFaultDiagnosisKinds.Maintenance, q, From: from, To: to, LineKeyword: lineKeyword), null);
        }

        // 3) 设备通信质量
        if (q.Contains("通信") || q.Contains("通讯"))
        {
            return (new AiFaultDiagnosisRequest(AiFaultDiagnosisKinds.Device, q), null);
        }

        // 4) 参数分析：不良率与哪些参数有关
        if (q.Contains("不良率") || (q.Contains("参数") && HasAny(q, "有关", "相关", "影响")))
        {
            var (from, to) = RangeFromQuestion(7);
            return (new AiFaultDiagnosisRequest(AiFaultDiagnosisKinds.Parameter, q, From: from, To: to), null);
        }

        // 5) 停机分析
        if (q.Contains("停机"))
        {
            var (from, to) = RangeFromQuestion(0);
            return (new AiFaultDiagnosisRequest(AiFaultDiagnosisKinds.Downtime, q,
                From: from, To: to, LineKeyword: lineKeyword), null);
        }

        // 6) 报警分析：出现最多的故障
        if (q.Contains("报警") || (q.Contains("故障") && HasAny(q, "最多", "常见", "频繁", "排名", "排行")))
        {
            var (from, to) = RangeFromQuestion(7);
            return (new AiFaultDiagnosisRequest(AiFaultDiagnosisKinds.Alarm, q, From: from, To: to), null);
        }

        // 7) 产量分析：班次对比
        if (q.Contains("产量") || HasAny(q, "少生产", "多生产") || (q.Contains("班") && q.Contains("比")))
        {
            var shifts = ParseShiftPair(q);
            return (new AiFaultDiagnosisRequest(AiFaultDiagnosisKinds.Output, q,
                Date: DateFor(defaultYesterday: false), Shift: shifts.Shift, CompareShift: shifts.CompareShift,
                LineKeyword: lineKeyword), null);
        }

        return (null, $"无法识别问题类型：“{q}”。支持：停机分析、产量分析、报警分析、设备通信质量、参数相关性、维护建议、自动日报；" +
                      $"也可直接调用 /api/ai/diagnose/{{kind}}（{string.Join(" / ", AiFaultDiagnosisKinds.All)}）。");
    }

    // ── 时间解析 ────────────────────────────────────────────────────────────────

    private static DateOnly LocalDate(long ts, TimeZoneInfo zone) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(ts), zone).DateTime);

    private static long LocalDateStart(DateOnly date, TimeZoneInfo zone)
    {
        var local = DateTime.SpecifyKind(date.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone)).ToUnixTimeMilliseconds();
    }

    private static string LocalTime(long ts, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(ts), zone)
            .ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    private static string Num(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
    private static string Num2(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
    private static string Pct(double value) => value.ToString("0.##", CultureInfo.InvariantCulture) + "%";

    private static bool TryParseTimeText(string? text, out long value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        text = text.Trim();
        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ms))
        {
            if (ms <= 0 || ms > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds()) return false;
            value = ms;
            return true;
        }
        if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dto)) return false;
        value = dto.ToUnixTimeMilliseconds();
        return value > 0;
    }

    private enum TimeArgState { Missing, Valid, Invalid }

    private static (TimeArgState State, long Value) ReadTimeArg(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return (TimeArgState.Missing, 0);
        return TryParseTimeText(text, out var ms) ? (TimeArgState.Valid, ms) : (TimeArgState.Invalid, 0);
    }

    private static (long From, long To, string? Error) ResolveRange(
        string? fromText, string? toText, string? dateText, long defaultFrom, long defaultTo, TimeZoneInfo zone, string? basis = null, int maxDays = MaxRangeDays)
    {
        long from, to;
        if (!string.IsNullOrWhiteSpace(dateText))
        {
            if (!DateOnly.TryParseExact(dateText.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                return (0, 0, $"date 须为 yyyy-MM-dd 格式：{dateText}");
            from = LocalDateStart(d, zone);
            to = LocalDateStart(d.AddDays(1), zone);
            if (ReadTimeArg(fromText) is (TimeArgState.Valid, var f)) from = f;
            if (ReadTimeArg(toText) is (TimeArgState.Valid, var t)) to = t;
            else if (to > defaultTo) to = Math.Min(to, defaultTo);
        }
        else
        {
            var f = ReadTimeArg(fromText);
            var t = ReadTimeArg(toText);
            if (f.State == TimeArgState.Invalid) return (0, 0, $"from 时间格式无效：{fromText}");
            if (t.State == TimeArgState.Invalid) return (0, 0, $"to 时间格式无效：{toText}");
            from = f.State == TimeArgState.Valid ? f.Value : defaultFrom;
            to = t.State == TimeArgState.Valid ? t.Value : defaultTo;
        }
        if (to <= from) return (0, 0, "结束时间须晚于开始时间");
        if (to - from > maxDays * DayMs) return (0, 0, $"查询跨度不能超过 {maxDays} 天");
        return (from, to, null);
    }

    private static bool TryParseQuestionDate(string q, DateOnly today, out DateOnly date)
    {
        var m = Regex.Match(q, @"(\d{4})-(\d{1,2})-(\d{1,2})");
        if (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var y)
            && int.TryParse(m.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var mo)
            && int.TryParse(m.Groups[3].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var d)
            && mo is >= 1 and <= 12 && d >= 1 && d <= DateTime.DaysInMonth(y, mo))
        {
            date = new DateOnly(y, mo, d);
            return true;
        }
        m = Regex.Match(q, @"(\d{1,2})月(\d{1,2})[日号]");
        if (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out mo)
            && int.TryParse(m.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out d)
            && mo is >= 1 and <= 12 && d >= 1 && d <= DateTime.DaysInMonth(today.Year, mo))
        {
            date = new DateOnly(today.Year, mo, d);
            return true;
        }
        date = default;
        return false;
    }

    private static int? ParseRecentDays(string q)
    {
        if (Regex.IsMatch(q, @"(最近|近|过去)\s*(一|1)\s*(周|星期)")) return 7;
        if (Regex.IsMatch(q, @"(最近|近|过去)\s*(两|二|2)\s*(周|星期)")) return 14;
        var m = Regex.Match(q, @"(?:最近|近|过去)\s*([0-9一二两三四五六七八九十]+)\s*(天|日|周|星期)");
        if (!m.Success) return null;
        var n = ParseSmallNumber(m.Groups[1].Value);
        if (n is null or <= 0) return null;
        return m.Groups[2].Value is "周" or "星期" ? n * 7 : n;
    }

    private static int? ParseSmallNumber(string text)
    {
        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) return n;
        var digits = new Dictionary<char, int> { ['零'] = 0, ['一'] = 1, ['二'] = 2, ['两'] = 2, ['三'] = 3, ['四'] = 4, ['五'] = 5, ['六'] = 6, ['七'] = 7, ['八'] = 8, ['九'] = 9 };
        if (text == "十") return 10;
        if (text.Length == 1) return digits.TryGetValue(text[0], out var d) ? d : null;
        if (text.Length == 2 && text[0] == '十') return digits.TryGetValue(text[1], out var d2) ? 10 + d2 : null;
        if (text.Length == 2 && text[1] == '十') return digits.TryGetValue(text[0], out var d3) ? d3 * 10 : null;
        if (text.Length == 3 && text[1] == '十') return digits.TryGetValue(text[0], out var a) && digits.TryGetValue(text[2], out var b) ? a * 10 + b : null;
        return null;
    }

    private static string? MatchLineKeyword(string q)
    {
        var m = Regex.Match(q, @"(?:[A-Za-z][A-Za-z0-9\-]*)?[0-9一二三四五六七八九十]+号(?:工站|产线|线|设备|机台|工位)");
        return m.Success ? m.Value : null;
    }

    private static (string? Shift, string? CompareShift) ParseShiftPair(string q)
    {
        var matches = Regex.Matches(q, "白班|夜班|早班|中班|晚班").Select(m => m.Value).Distinct().ToList();
        var idx = q.IndexOf('比');
        if (idx > 0)
        {
            var left = Regex.Matches(q[..idx], "白班|夜班|早班|中班|晚班").Select(m => m.Value).LastOrDefault();
            var right = Regex.Matches(q[idx..], "白班|夜班|早班|中班|晚班").Select(m => m.Value).FirstOrDefault();
            if (left is not null && right is not null && left != right) return (left, right);
        }
        if (matches.Count >= 2)
        {
            var night = matches.FirstOrDefault(x => x is "夜班" or "晚班");
            var day = matches.FirstOrDefault(x => x is "白班" or "早班");
            if (night is not null && day is not null) return (night, day);
            return (matches[0], matches[1]);
        }
        return (matches.FirstOrDefault(), null);
    }

    private static string[] Ids(params string?[] ids) =>
        ids.Where(x => !string.IsNullOrEmpty(x)).Select(x => x!).Distinct(StringComparer.Ordinal).ToArray();

    private static string[] IdsOf(IEnumerable<string> ids) => ids.Distinct(StringComparer.Ordinal).ToArray();

    // ── 统一报告构造器 ──────────────────────────────────────────────────────────

    private sealed class ReportBuilder(string kind, string question, long from, long to, TimeZoneInfo zone, long now)
    {
        private readonly List<AiFaultDiagnosisEvidence> _evidence = [];
        private readonly List<AiFaultDiagnosisFinding> _findings = [];
        private readonly List<AiFaultDiagnosisCause> _causes = [];
        private readonly List<AiFaultDiagnosisConfirmation> _confirmations = [];
        private readonly List<AiFaultDiagnosisCheckStep> _steps = [];
        private readonly List<AiFaultDiagnosisSource> _sources = [];
        private readonly List<AiDiagnosisGap> _gaps = [];
        private readonly List<AiDiagnosisDevice> _devices = [];
        private readonly List<AiDiagnosisEvent> _events = [];
        private readonly List<AiDiagnosisReportLink> _links = [];
        private int _nextId;

        public string Kind => kind;
        public IReadOnlyList<AiDiagnosisGap> Gaps => _gaps;
        public IReadOnlyList<AiFaultDiagnosisConfirmation> Confirmations => _confirmations;
        public string Question => question;
        public long From => from;
        public long To => to;
        public TimeZoneInfo Zone => zone;
        public long Now => now;

        public string Evidence(string statement, string? metric, double? value, string? unit,
            string? recordType = null, string? recordId = null, long? ts = null,
            string? uiPath = null, string? apiPath = null,
            IReadOnlyDictionary<string, double>? metrics = null,
            IReadOnlyList<AiFaultDiagnosisRecordRef>? records = null, string? note = null)
        {
            var id = "E" + (++_nextId).ToString(CultureInfo.InvariantCulture);
            _evidence.Add(new AiFaultDiagnosisEvidence(id, statement, metric, value, unit, recordType, recordId, ts,
                uiPath, apiPath, metrics, records, note));
            return id;
        }

        public string Finding(string code, string severity, string title, string detail, params string[] evidenceIds)
        {
            var id = "F" + (_findings.Count + 1).ToString(CultureInfo.InvariantCulture);
            _findings.Add(new AiFaultDiagnosisFinding(code, severity, title, detail, IdsOf(evidenceIds)));
            return id;
        }

        public void Cause(string cause, string basis, string confidence, string[] evidenceIds, string? caveat = null, string? code = null) =>
            _causes.Add(new AiFaultDiagnosisCause(_causes.Count + 1, cause, basis, confidence, IdsOf(evidenceIds), caveat,
                string.IsNullOrWhiteSpace(code) ? null : code.Trim()));

        public void Confirm(string item, string reason, string[] evidenceIds, string? uiPath = null) =>
            _confirmations.Add(new AiFaultDiagnosisConfirmation(item, reason, IdsOf(evidenceIds), uiPath));

        public void Step(string action, string purpose, string[] evidenceIds, string? target = null) =>
            _steps.Add(new AiFaultDiagnosisCheckStep(_steps.Count + 1, action, purpose, IdsOf(evidenceIds), target));

        public void Source(string name, string kindOfSource, int recordCount, string? table = null, string? apiPath = null,
            string? note = null, long? fromTs = null, long? toTs = null) =>
            _sources.Add(new AiFaultDiagnosisSource(name, kindOfSource, fromTs ?? from, toTs ?? to, recordCount, table, apiPath, note));

        public void Gap(string kindOfGap, string detail, long? fromTs = null, long? toTs = null, int? tagId = null,
            int? lineId = null, long? eventId = null) =>
            _gaps.Add(new AiDiagnosisGap(kindOfGap, detail, fromTs ?? from, toTs ?? to, tagId, lineId, eventId));

        public void Device(AiDiagnosisDevice device) => _devices.Add(device);
        public void Event(AiDiagnosisEvent evt) => _events.Add(evt);
        public void Link(string label, string uiPath, string? apiPath = null) => _links.Add(new AiDiagnosisReportLink(label, uiPath, apiPath));

        public AiFaultDiagnosisReport Build(string verdict, bool canDetermine, string summary, string basis,
            int? shiftId = null, string? shiftName = null, long? anchorTs = null, long? shiftEndTs = null)
        {
            // 原始记录入口：从证据顶层记录及其明细记录中自动汇总、去重。
            var raw = new List<AiDiagnosisRawLink>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            void AddRaw(AiDiagnosisRawLink link)
            {
                if (!seen.Add(link.Kind + ":" + link.Id)) return;
                raw.Add(link);
            }
            foreach (var e in _evidence)
            {
                if (!string.IsNullOrEmpty(e.RecordType) && !string.IsNullOrEmpty(e.RecordId) && (!string.IsNullOrEmpty(e.UiPath) || !string.IsNullOrEmpty(e.ApiPath)))
                    AddRaw(new AiDiagnosisRawLink(e.RecordType!, e.RecordId!, e.Statement, e.UiPath ?? "", e.ApiPath));
                if (e.Records is null) continue;
                foreach (var r in e.Records)
                {
                    if (!string.IsNullOrEmpty(r.UiPath) || !string.IsNullOrEmpty(r.ApiPath))
                        AddRaw(new AiDiagnosisRawLink(r.RecordType, r.RecordId, r.Label ?? r.RecordType, r.UiPath ?? "", r.ApiPath));
                }
            }
            return new AiFaultDiagnosisReport(
                kind, AiFaultDiagnosisKinds.Title(kind), question, verdict, canDetermine, summary, now,
                new AiDiagnosisTimeRange(from, to, anchorTs, shiftEndTs, shiftId, shiftName, null, basis),
                AiFaultDiagnosisKinds.SectionOrder,
                _findings, _evidence, _causes, _confirmations, _steps, _sources, _gaps, _devices, _events, raw, _links);
        }
    }

    private static AiFaultDiagnosisResult Insufficient(ReportBuilder b, string summary, string gapKind, string gapDetail, string basis, string? gapExtra = null)
    {
        b.Gap(gapKind, gapExtra ?? summary);
        b.Finding("insufficient_data", "insufficient", "数据不足，无法判断", summary);
        b.Confirm("补充数据后再判断", summary, []);
        var text = summary.StartsWith("数据不足", StringComparison.Ordinal) ? summary : "数据不足，无法判断：" + summary;
        return AiFaultDiagnosisResult.Ok(b.Build("insufficient_data", false, text, basis));
    }

    // ── 固定结构文本渲染（format=text 时使用）────────────────────────────────────

    public static string RenderMarkdown(AiFaultDiagnosisReport report)
    {
        static string T(long ts) => DateTimeOffset.FromUnixTimeMilliseconds(ts).UtcDateTime
            .ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " UTC";
        var sb = new StringBuilder();
        sb.Append("# ").Append(report.Title).AppendLine();
        sb.AppendLine();
        sb.Append("**问题**：").AppendLine(report.Question);
        sb.Append("**结论**：").AppendLine(report.Summary);
        sb.Append("**可判定**：").Append(report.CanDetermine ? "是" : "否").Append("（").Append(report.Verdict).AppendLine("）");
        sb.Append("**查询时间范围**：").Append(T(report.TimeRange.From)).Append(" – ").Append(T(report.TimeRange.To));
        if (!string.IsNullOrWhiteSpace(report.TimeRange.Basis)) sb.Append("（").Append(report.TimeRange.Basis).Append('）');
        sb.AppendLine();
        sb.AppendLine();

        sb.AppendLine("## 一、发现的问题");
        if (report.Findings.Count == 0) sb.AppendLine("- 无");
        foreach (var f in report.Findings)
            sb.Append("- [").Append(f.Severity).Append("] ").Append(f.Title).Append("：").Append(f.Detail)
                .Append(f.EvidenceIds.Count > 0 ? $"（证据：{string.Join(",", f.EvidenceIds)}）" : "").AppendLine();
        sb.AppendLine();

        sb.AppendLine("## 二、相关数据证据");
        if (report.Evidence.Count == 0) sb.AppendLine("- 无可引用证据");
        foreach (var e in report.Evidence)
        {
            sb.Append("- [").Append(e.Id).Append("] ").Append(e.Statement);
            if (!string.IsNullOrEmpty(e.RecordType) && !string.IsNullOrEmpty(e.RecordId))
                sb.Append("（原始记录：").Append(e.RecordType).Append('#').Append(e.RecordId);
            else sb.Append("（");
            if (!string.IsNullOrEmpty(e.ApiPath)) sb.Append("，复算：").Append(e.ApiPath);
            sb.AppendLine("）");
        }
        sb.AppendLine();

        sb.AppendLine("## 三、可能原因及排序");
        if (report.PossibleCauses.Count == 0) sb.AppendLine("- 暂无可排序的原因（见发现的问题与需确认事项）");
        foreach (var c in report.PossibleCauses)
        {
            sb.Append(c.Rank.ToString(CultureInfo.InvariantCulture)).Append(". ").Append(c.Cause)
                .Append(" —— 依据：").Append(c.Basis)
                .Append("（证据强度：").Append(c.Confidence);
            if (c.EvidenceIds.Count > 0) sb.Append("；证据：").Append(string.Join(",", c.EvidenceIds));
            sb.Append('）');
            if (!string.IsNullOrEmpty(c.Caveat)) sb.Append(" 注意：").Append(c.Caveat);
            sb.AppendLine();
        }
        sb.AppendLine();

        sb.AppendLine("## 四、需要进一步确认的事项");
        if (report.Confirmations.Count == 0) sb.AppendLine("- 无");
        foreach (var c in report.Confirmations)
            sb.Append("- ").Append(c.Item).Append("：").Append(c.Reason)
                .Append(c.EvidenceIds.Count > 0 ? $"（证据：{string.Join(",", c.EvidenceIds)}）" : "").AppendLine();
        sb.AppendLine();

        sb.AppendLine("## 五、建议检查步骤");
        if (report.CheckSteps.Count == 0) sb.AppendLine("- 无");
        foreach (var s in report.CheckSteps)
        {
            sb.Append(s.Order.ToString(CultureInfo.InvariantCulture)).Append(". ").Append(s.Action);
            if (!string.IsNullOrEmpty(s.Target)) sb.Append("（对象：").Append(s.Target).Append('）');
            sb.Append(" —— 目的：").Append(s.Purpose);
            if (s.EvidenceIds.Count > 0) sb.Append("；证据：").Append(string.Join(",", s.EvidenceIds));
            sb.AppendLine();
        }
        sb.AppendLine();

        sb.AppendLine("## 六、数据来源与查询时间范围");
        sb.Append("- 查询时间范围：").Append(report.TimeRange.From.ToString(CultureInfo.InvariantCulture)).Append(" – ")
            .Append(report.TimeRange.To.ToString(CultureInfo.InvariantCulture))
            .Append("（").Append(T(report.TimeRange.From)).Append(" – ").Append(T(report.TimeRange.To)).Append("）");
        if (!string.IsNullOrWhiteSpace(report.TimeRange.Basis)) sb.Append("；").Append(report.TimeRange.Basis);
        sb.Append("；数据截至 ").Append(report.DataAsOf.ToString(CultureInfo.InvariantCulture)).Append("（")
            .Append(T(report.DataAsOf)).AppendLine("）");
        foreach (var s in report.DataSources)
        {
            sb.Append("- ").Append(s.Name).Append("（").Append(s.Kind).Append("）：")
                .Append(T(s.From)).Append(" – ").Append(T(s.To)).Append("，").Append(s.RecordCount.ToString(CultureInfo.InvariantCulture)).Append(" 条");
            if (!string.IsNullOrEmpty(s.Table)) sb.Append("；表：").Append(s.Table);
            if (!string.IsNullOrEmpty(s.ApiPath)) sb.Append("；接口：").Append(s.ApiPath);
            if (!string.IsNullOrEmpty(s.Note)) sb.Append("；").Append(s.Note);
            sb.AppendLine();
        }
        if (report.HistoricalCases is { Count: > 0 } historical)
        {
            sb.AppendLine();
            sb.AppendLine("## 七、历史相似故障（人工确认）");
            foreach (var item in historical)
            {
                sb.Append("- ").Append(item.ActualRootCauseCode).Append("：").Append(item.ActualRootCause)
                    .Append("；处理：").Append(item.Solution)
                    .Append("（耗时 ").Append(item.RepairMinutes.ToString(CultureInfo.InvariantCulture)).Append(" 分钟，历史发生 ")
                    .Append(item.RecurrenceCount.ToString(CultureInfo.InvariantCulture)).Append(" 次，案例 ")
                    .Append(item.CaseId).AppendLine("）");
            }
        }
        return sb.ToString();
    }
}