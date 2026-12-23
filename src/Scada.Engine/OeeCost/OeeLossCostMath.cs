using System.Globalization;
using Scada.Engine.Oee;

namespace Scada.Engine.OeeCost;

// 生产损失金额纯计算：在 OeeLossReport（已做重叠归一化、速度损失单列、计划停机剔除）之上，
// 按产线单位贡献利润/报废成本把停机、速度与质量损失折算为金额，并按归属规则归入稳定的损失类别。
//
// 不重复计算的口径保证：
// 1) 停机损失来自 report.Segments（同一时刻只属于一条归一化后的停机段），已排除计划停机；
// 2) 速度损失来自 report.SpeedSegments（仅运行时间内超出理想节拍的等效损失），与停机时间不重叠；
// 3) 质量损失只计 Reject + Scrap 产量（已生产但不合格），与“未生产出来的”停机/速度损失产量互斥；
// 4) 微停只归入 MicroStop 一类，不再重复计入其来源类型；归属规则只重贴类别标签，不复制数量；
// 5) 合计 = 各类别行之和，任何单位成本缺失只记 UncostedUnits，不臆造金额。
public static class OeeLossCostMath
{
    private const long DayMs = 86_400_000;
    private const long HourMs = 3_600_000;

    public static string NormalizeCurrency(string? currency) =>
        string.IsNullOrWhiteSpace(currency) ? "CNY" : currency.Trim().ToUpperInvariant();

    public static OeeLossCostConfig Normalize(OeeLossCostConfig? config)
    {
        if (config is null) return OeeLossCostConfig.Empty;
        return config with
        {
            Currency = NormalizeCurrency(config.Currency),
            Rates = config.Rates?.Where(r => r is not null).ToList() ?? [],
            AttributionRules = config.AttributionRules?.Where(r => r is not null)
                .Select(r => r with { ReasonCode = Blank(r.ReasonCode), ReasonKeyword = Blank(r.ReasonKeyword), Note = Blank(r.Note) })
                .ToList() ?? []
        };
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    public static IReadOnlyList<OeeLossCostConfigIssue> ValidateConfig(OeeLossCostConfig config)
    {
        var c = Normalize(config);
        var issues = new List<OeeLossCostConfigIssue>();
        var rawCurrency = config.Currency?.Trim();
        if (!string.IsNullOrEmpty(rawCurrency) && (rawCurrency.Length > 8 || rawCurrency.Any(ch => !char.IsAsciiLetter(ch))))
            issues.Add(new("currency_invalid", "currency"));
        if (c.DefaultUnitContributionMargin is < 0) issues.Add(new("margin_negative", "defaultUnitContributionMargin"));
        if (c.DefaultUnitScrapCost is < 0) issues.Add(new("scrap_cost_negative", "defaultUnitScrapCost"));
        if (c.DefaultUnitRejectCost is < 0) issues.Add(new("reject_cost_negative", "defaultUnitRejectCost"));

        var seenRateKeys = new HashSet<string>(StringComparer.Ordinal);
        var rates = c.RateRules;
        if (rates.Count > 200) issues.Add(new("rate_too_many", "rates"));
        for (var i = 0; i < rates.Count; i++)
        {
            var r = rates[i];
            if (r.LineId is null && r.ProductId is null) issues.Add(new("rate_scope_missing", "rates", i));
            if (r.UnitContributionMargin is null && r.UnitScrapCost is null && r.UnitRejectCost is null)
                issues.Add(new("rate_value_missing", "rates", i));
            if (r.UnitContributionMargin is < 0 || r.UnitScrapCost is < 0 || r.UnitRejectCost is < 0)
                issues.Add(new("rate_negative", "rates", i));
            if (r.LineId is not null || r.ProductId is not null)
            {
                var key = $"{r.LineId?.ToString(CultureInfo.InvariantCulture) ?? "*"}:{r.ProductId?.ToString(CultureInfo.InvariantCulture) ?? "*"}";
                if (!seenRateKeys.Add(key)) issues.Add(new("rate_duplicate", "rates", i));
            }
        }

        var seenCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenKeywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rules = c.Rules;
        if (rules.Count > 200) issues.Add(new("rule_too_many", "attributionRules"));
        for (var i = 0; i < rules.Count; i++)
        {
            var rule = rules[i];
            if (rule.ReasonCode is null && rule.ReasonKeyword is null) issues.Add(new("rule_match_missing", "attributionRules", i));
            if (rule.ReasonKeyword is { Length: > 100 }) issues.Add(new("rule_keyword_too_long", "attributionRules", i));
            if (!Enum.IsDefined(rule.Category)) issues.Add(new("rule_category_invalid", "attributionRules", i));
            if (rule.ReasonCode is not null && !seenCodes.Add(rule.ReasonCode))
                issues.Add(new("rule_duplicate", "attributionRules", i));
            if (rule.ReasonKeyword is not null && !seenKeywords.Add(rule.ReasonKeyword))
                issues.Add(new("rule_duplicate", "attributionRules", i));
        }
        return issues;
    }

    public static OeeLossCostResolvedRates ResolveRates(OeeLossCostConfig config, int lineId, int? productId)
    {
        var candidates = new List<(string Source, OeeLossCostRateRule Rule)>();
        if (productId is int pid)
            candidates.AddRange(config.RateRules.Where(x => x.LineId == lineId && x.ProductId == pid).Select(x => ("line-product", x)));
        candidates.AddRange(config.RateRules.Where(x => x.LineId == lineId && x.ProductId is null).Select(x => ("line", x)));
        if (productId is int pid2)
            candidates.AddRange(config.RateRules.Where(x => x.LineId is null && x.ProductId == pid2).Select(x => ("product", x)));

        static (decimal? Value, string Source) Pick(IReadOnlyList<(string Source, OeeLossCostRateRule Rule)> list,
            Func<OeeLossCostRateRule, decimal?> selector, decimal? fallback, string fallbackSource)
        {
            foreach (var (source, rule) in list)
                if (selector(rule) is decimal v) return (v, source);
            return (fallback, fallback is null ? "none" : fallbackSource);
        }

        var (margin, marginSource) = Pick(candidates, r => r.UnitContributionMargin, config.DefaultUnitContributionMargin, "default");
        var (scrap, _) = Pick(candidates, r => r.UnitScrapCost, config.DefaultUnitScrapCost, "default");
        var (reject, _) = Pick(candidates, r => r.UnitRejectCost, config.DefaultUnitRejectCost, "default");
        var scrapFallback = scrap is null && margin is not null;
        var rejectFallback = reject is null && margin is not null;
        scrap ??= margin;
        reject ??= margin;
        var source = marginSource == "none" && (scrap is not null || reject is not null) ? "default" : marginSource;
        return new OeeLossCostResolvedRates(margin, scrap, reject, scrapFallback, rejectFallback, source);
    }

    public static OeeLossCostCategory MapKind(OeeLossKind kind) => kind switch
    {
        OeeLossKind.Fault => OeeLossCostCategory.Fault,
        OeeLossKind.Starved => OeeLossCostCategory.Starved,
        OeeLossKind.Blocked => OeeLossCostCategory.Blocked,
        OeeLossKind.Changeover => OeeLossCostCategory.Changeover,
        OeeLossKind.Waiting => OeeLossCostCategory.Waiting,
        OeeLossKind.MicroStop => OeeLossCostCategory.MicroStop,
        OeeLossKind.SpeedLoss => OeeLossCostCategory.SpeedLoss,
        _ => OeeLossCostCategory.Other
    };

    // 归属规则优先于按状态/原因关键字的自动分类；规则按配置顺序先匹配者生效，只返回类别与依据，不复制数据。
    public static (OeeLossCostCategory Category, string Attribution) Attribute(OeeLossKind kind, string? reasonCode,
        string? reasonName, string? note, OeeLossCostConfig config)
    {
        var rules = config.Rules;
        if (rules.Count > 0)
        {
            var code = reasonCode?.Trim();
            var text = string.Join(' ', new[] { reasonCode, reasonName, note }.Where(s => !string.IsNullOrWhiteSpace(s)));
            foreach (var rule in rules)
            {
                if (rule.ReasonCode is not null && code is not null && string.Equals(rule.ReasonCode.Trim(), code, StringComparison.OrdinalIgnoreCase))
                    return (CategoryOrOther(rule.Category), "rule");
                if (rule.ReasonKeyword is not null && text.Length > 0 &&
                    text.Contains(rule.ReasonKeyword.Trim(), StringComparison.OrdinalIgnoreCase))
                    return (CategoryOrOther(rule.Category), "rule");
            }
        }
        return (MapKind(kind), "auto");
    }

    private static OeeLossCostCategory CategoryOrOther(OeeLossCostCategory c) => Enum.IsDefined(c) ? c : OeeLossCostCategory.Other;

    private sealed class Acc
    {
        public long Ms;
        public double Units;
        public double Uncosted;
        public decimal Amount;
        public bool HasAmount;
        public int Count;
        public int RuleCount;
        public int AutoCount;
        public bool Downtime;
        public bool Speed;
        public bool Quality;

        public void Add(long ms, double units, decimal? amount, int count, string attribution, string source)
        {
            Ms += ms;
            Units += units;
            Count += count;
            if (amount is decimal a) { Amount += a; HasAmount = true; }
            else Uncosted += units;
            if (attribution == "rule") RuleCount++;
            else AutoCount++;
            if (source == "downtime") Downtime = true;
            else if (source == "speed") Speed = true;
            else if (source == "quality") Quality = true;
        }

        public string Attribution => RuleCount > 0 && AutoCount == 0 ? "rule" : RuleCount > 0 ? "mixed" : "auto";
        public decimal? RoundedAmount => HasAmount ? Math.Round(Amount, 2, MidpointRounding.AwayFromZero) : null;
    }

    private sealed class DeviceAcc
    {
        public Acc Acc { get; } = new();
        public int? DeviceId;
        public string DeviceName = "";
        public readonly List<int> LineIds = [];
        public readonly List<string> LineNames = [];
        public readonly Dictionary<OeeLossCostCategory, long> ByCategory = [];
    }

    private sealed class ReasonAcc
    {
        public Acc Acc { get; } = new();
        public OeeLossCostCategory Category;
        public string Key = "";
        public int? ReasonId;
        public string? ReasonCode;
        public string? ReasonName;
    }

    private sealed class LineAcc
    {
        public Acc Acc { get; } = new();
        public double RejectUnits;
        public double ScrapUnits;
    }

    public static OeeLossCostReport Build(OeeLossReport loss, OeeLossCostConfig? rawConfig)
    {
        var config = Normalize(rawConfig);
        var currency = config.Currency;
        var categories = new Dictionary<OeeLossCostCategory, Acc>();
        var reasons = new Dictionary<string, ReasonAcc>(StringComparer.Ordinal);
        var devices = new Dictionary<string, DeviceAcc>(StringComparer.Ordinal);
        var lines = new Dictionary<int, LineAcc>();
        var lineRates = new Dictionary<int, OeeLossCostResolvedRates>();
        var gaps = new List<OeeLossCostGap>();

        var srcDowntime = new Acc();
        var srcSpeed = new Acc();
        var srcQuality = new Acc();

        Acc Cat(OeeLossCostCategory category)
        {
            if (!categories.TryGetValue(category, out var acc)) { acc = new Acc(); categories[category] = acc; }
            return acc;
        }

        void Reason(OeeLossCostCategory category, string key, int? reasonId, string? code, string? name, long ms, double units,
            decimal? amount, int count, string attribution, string source)
        {
            var dictKey = $"{category}|{key}";
            if (!reasons.TryGetValue(dictKey, out var ra))
            {
                ra = new ReasonAcc { Category = category, Key = dictKey, ReasonId = reasonId, ReasonCode = code, ReasonName = name };
                reasons[dictKey] = ra;
            }
            ra.Acc.Add(ms, units, amount, count, attribution, source);
        }

        void Device(OeeLossSegment s, long ms, double units, decimal? amount, int count, string attribution, string source, OeeLossCostCategory category)
        {
            var key = s.DeviceId is int id ? $"d:{id}" : $"n:{s.DeviceName ?? s.LineName}";
            if (!devices.TryGetValue(key, out var d))
            {
                d = new DeviceAcc { DeviceId = s.DeviceId, DeviceName = s.DeviceName ?? s.LineName };
                devices[key] = d;
            }
            if (!d.LineIds.Contains(s.LineId)) d.LineIds.Add(s.LineId);
            if (!d.LineNames.Contains(s.LineName)) d.LineNames.Add(s.LineName);
            d.Acc.Add(ms, units, amount, count, attribution, source);
            d.ByCategory[category] = d.ByCategory.GetValueOrDefault(category) + ms;
        }

        foreach (var line in loss.Lines)
        {
            var rates = ResolveRates(config, line.LineId, line.ProductId);
            lineRates[line.LineId] = rates;
            var la = new LineAcc();
            lines[line.LineId] = la;
            if (line.LossMs > 0 && line.IdealCycleSec <= 0) gaps.Add(new("missing_ideal_cycle", line.LineId, line.LineName));
            if (line.LostUnits > 0 && rates.UnitContributionMargin is null)
                gaps.Add(new("missing_contribution_margin", line.LineId, line.LineName));

            // 停机损失段（已归一化，计划停机不在其中）。
            foreach (var s in loss.Segments.Where(x => x.LineId == line.LineId))
            {
                if (s.DurationMs <= 0) continue;
                var (category, attribution) = Attribute(s.LossKind, s.ReasonCode, s.ReasonName, s.Note, config);
                var units = s.EstimatedLostUnits;
                decimal? amount = rates.UnitContributionMargin is decimal m ? (decimal)units * m : null;
                var reasonKey = s.LossKind == OeeLossKind.SpeedLoss
                    ? "speed"
                    : s.ReasonId is int rid ? $"id:{rid}" : !string.IsNullOrWhiteSpace(s.ReasonCode) ? $"code:{s.ReasonCode}" : $"name:{s.ReasonName ?? "-"}";
                Cat(category).Add(s.DurationMs, units, amount, 1, attribution, "downtime");
                Reason(category, reasonKey, s.ReasonId, s.ReasonCode, s.ReasonName, s.DurationMs, units, amount, 1, attribution, "downtime");
                Device(s, s.DurationMs, units, amount, 1, attribution, "downtime", category);
                la.Acc.Add(s.DurationMs, units, amount, 1, attribution, "downtime");
                srcDowntime.Add(s.DurationMs, units, amount, 1, attribution, "downtime");
            }

            // 速度损失段（每产线最多一段，只来自运行时间，不与停机重叠）。
            foreach (var s in loss.SpeedSegments.Where(x => x.LineId == line.LineId && x.DurationMs > 0))
            {
                var (category, attribution) = Attribute(OeeLossKind.SpeedLoss, null, null, null, config);
                var units = s.EstimatedLostUnits;
                decimal? amount = rates.UnitContributionMargin is decimal m ? (decimal)units * m : null;
                Cat(category).Add(s.DurationMs, units, amount, 1, attribution, "speed");
                Reason(category, "speed", null, null, null, s.DurationMs, units, amount, 1, attribution, "speed");
                Device(s, s.DurationMs, units, amount, 1, attribution, "speed", category);
                la.Acc.Add(s.DurationMs, units, amount, 1, attribution, "speed");
                srcSpeed.Add(s.DurationMs, units, amount, 1, attribution, "speed");
            }

            // 质量损失：只计不合格品（Reject 按不良损失单价、Scrap 按报废成本，缺省回退单位贡献利润），时间为 0。
            var reject = Math.Max(0, line.Reject);
            var scrap = Math.Max(0, line.Scrap);
            if (reject + scrap > 0)
            {
                decimal? rejectAmount = rates.UnitRejectCost is decimal rc ? (decimal)reject * rc : null;
                decimal? scrapAmount = rates.UnitScrapCost is decimal sc ? (decimal)scrap * sc : null;
                var uncosted = (rejectAmount is null ? reject : 0) + (scrapAmount is null ? scrap : 0);
                var qUnits = reject + scrap;
                var costedUnits = qUnits - uncosted;
                var totalQ = (rejectAmount ?? 0) + (scrapAmount ?? 0);

                void AddQuality(double units, decimal? amount)
                {
                    if (units <= 0) return;
                    Cat(OeeLossCostCategory.Quality).Add(0, units, amount, 0, "auto", "quality");
                    Reason(OeeLossCostCategory.Quality, "quality", null, null, null, 0, units, amount, 0, "auto", "quality");
                    la.Acc.Add(0, units, amount, 0, "auto", "quality");
                    srcQuality.Add(0, units, amount, 0, "auto", "quality");
                }
                AddQuality(costedUnits, costedUnits > 0 ? totalQ : null);
                AddQuality(uncosted, null);

                la.RejectUnits += reject;
                la.ScrapUnits += scrap;
                if (reject > 0 && rates.RejectCostFallbackToMargin && rates.UnitContributionMargin is not null)
                    gaps.Add(new("reject_cost_fallback_to_margin", line.LineId, line.LineName));
                if (scrap > 0 && rates.ScrapCostFallbackToMargin && rates.UnitContributionMargin is not null)
                    gaps.Add(new("scrap_cost_fallback_to_margin", line.LineId, line.LineName));
                if (rates.UnitContributionMargin is null && rates.UnitScrapCost is null && rates.UnitRejectCost is null)
                {
                    if (!gaps.Any(g => g.Code == "missing_contribution_margin" && g.LineId == line.LineId))
                        gaps.Add(new("missing_contribution_margin", line.LineId, line.LineName));
                }
            }
        }

        var totalUnitsRaw = categories.Values.Sum(a => a.Units);
        var totalAmountRaw = categories.Values.Sum(a => a.Amount);
        var totalCosted = totalUnitsRaw - categories.Values.Sum(a => a.Uncosted);

        double? AmountOf(Acc a)
        {
            if (a.Units <= 0) return 0;
            if (!a.HasAmount || a.Units - a.Uncosted <= 0) return null;
            return (double)Math.Round(a.Amount, 2, MidpointRounding.AwayFromZero);
        }

        var rows = categories.Select(kv => new
        {
            Category = kv.Key,
            Acc = kv.Value,
            Amount = kv.Value.RoundedAmount,
        }).OrderByDescending(x => x.Amount ?? decimal.MinValue)
            .ThenByDescending(x => x.Acc.Units)
            .ThenBy(x => x.Category)
            .Select((x, i) => new OeeLossCostRow(i + 1, x.Category, x.Acc.Ms, Math.Round(x.Acc.Ms / 60000.0, 2),
                Math.Round(x.Acc.Units, 2), (double?)x.Amount, Math.Round(x.Acc.Uncosted, 2),
                totalAmountRaw > 0 && x.Amount is decimal a ? Math.Round((double)(a / totalAmountRaw) * 100.0, 2) : 0,
                totalUnitsRaw > 0 ? Math.Round(x.Acc.Units / totalUnitsRaw * 100.0, 2) : 0,
                x.Acc.Count, x.Acc.Attribution, x.Category == OeeLossCostCategory.Quality,
                x.Acc.Speed && x.Acc.Downtime ? new[] { "downtime", "speed" } :
                x.Acc.Speed ? new[] { "speed" } :
                x.Acc.Quality ? new[] { "quality" } : new[] { "downtime" })).ToList();

        var reasonRows = reasons.Values.Select(ra => new
        {
            ra,
            Amount = ra.Acc.RoundedAmount
        }).OrderByDescending(x => x.Amount ?? decimal.MinValue)
            .ThenByDescending(x => x.ra.Acc.Units)
            .ThenBy(x => x.ra.Key, StringComparer.Ordinal)
            .Select((x, i) => new OeeLossCostReasonRow(i + 1, x.ra.Category, x.ra.Key, x.ra.ReasonId, x.ra.ReasonCode,
                x.ra.ReasonName, x.ra.Acc.Ms, Math.Round(x.ra.Acc.Ms / 60000.0, 2), Math.Round(x.ra.Acc.Units, 2),
                (double?)x.Amount, Math.Round(x.ra.Acc.Uncosted, 2),
                totalAmountRaw > 0 && x.Amount is decimal a ? Math.Round((double)(a / totalAmountRaw) * 100.0, 2) : 0,
                totalUnitsRaw > 0 ? Math.Round(x.ra.Acc.Units / totalUnitsRaw * 100.0, 2) : 0,
                x.ra.Acc.Count, x.ra.Acc.Attribution)).ToList();

        var totalMs = categories.Values.Sum(a => a.Ms);
        var deviceRows = devices.Values.Select(d => new
        {
            d,
            Amount = d.Acc.RoundedAmount,
            Top = d.ByCategory.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).FirstOrDefault()
        }).OrderByDescending(x => x.d.Acc.Ms)
            .ThenByDescending(x => x.Amount ?? decimal.MinValue)
            .ThenBy(x => x.d.DeviceName, StringComparer.Ordinal)
            .Select((x, i) => new OeeLossCostDeviceRow(i + 1, x.d.DeviceId, x.d.DeviceName, x.d.LineIds.ToList(), x.d.LineNames.ToList(),
                x.d.Acc.Ms, Math.Round(x.d.Acc.Ms / 60000.0, 2), Math.Round(x.d.Acc.Units, 2), (double?)x.Amount,
                Math.Round(x.d.Acc.Uncosted, 2), x.d.ByCategory.Count > 0 ? x.Top.Key : null, x.Top.Value,
                totalMs > 0 ? Math.Round(x.d.Acc.Ms * 100.0 / totalMs, 2) : 0,
                totalAmountRaw > 0 && x.Amount is decimal a ? Math.Round((double)(a / totalAmountRaw) * 100.0, 2) : 0)).ToList();

        var lineRows = loss.Lines.Select(line =>
        {
            var rates = lineRates.GetValueOrDefault(line.LineId) ?? ResolveRates(config, line.LineId, line.ProductId);
            var la = lines.GetValueOrDefault(line.LineId) ?? new LineAcc();
            return new OeeLossCostLineRow(line.LineId, line.LineName, line.ProductId, rates.UnitContributionMargin,
                rates.UnitScrapCost, rates.UnitRejectCost, rates.ScrapCostFallbackToMargin, rates.RejectCostFallbackToMargin,
                rates.Source, la.Acc.Ms, Math.Round(la.Acc.Units, 2), Math.Round(la.RejectUnits, 2), Math.Round(la.ScrapUnits, 2),
                (double?)la.Acc.RoundedAmount, Math.Round(la.Acc.Uncosted, 2));
        }).ToList();

        var summaryAmount = totalUnitsRaw <= 0 ? 0d
            : totalCosted <= 0 ? (double?)null
            : (double)Math.Round(totalAmountRaw, 2, MidpointRounding.AwayFromZero);
        var summary = new OeeLossCostSummary(currency, totalMs, Math.Round(totalMs / 60000.0, 2),
            Math.Round(totalUnitsRaw, 2), summaryAmount, Math.Round(categories.Values.Sum(a => a.Uncosted), 2),
            Math.Round(srcQuality.Units, 2), AmountOf(srcQuality), AmountOf(srcDowntime), AmountOf(srcSpeed),
            loss.Metrics.PlannedMs > 0 ? Math.Round(totalMs * 100.0 / loss.Metrics.PlannedMs, 2) : 0,
            loss.Metrics.PlannedMs, loss.Metrics.Oee);

        return new OeeLossCostReport(loss.From, loss.To, loss.AsOf, currency, summary, rows, reasonRows, deviceRows, lineRows,
            gaps, null, loss.UsedRollups, loss.DetailFrom);
    }

    public static OeeLossCostComparison Compare(OeeLossCostReport baseline, OeeLossCostReport current)
    {
        static double? Change(double? b, double? c) => b is double bv && c is double cv
            ? (Math.Abs(bv) < 1e-9 ? (Math.Abs(cv) < 1e-9 ? 0 : null) : Math.Round((cv - bv) * 100.0 / bv, 2))
            : null;

        var bs = baseline.Summary;
        var cs = current.Summary;
        double? amountDelta = bs.EstimatedLossAmount is double ba && cs.EstimatedLossAmount is double ca ? Math.Round(ca - ba, 2) : null;
        var unitsDelta = Math.Round(cs.EstimatedLostUnits - bs.EstimatedLostUnits, 2);
        double? oeeDelta = bs.Oee is double bo && cs.Oee is double co ? Math.Round(co - bo, 6) : null;
        var improved = amountDelta is double d ? d < 0
            : cs.EstimatedLostUnits < bs.EstimatedLostUnits - 1e-9
              || (Math.Abs(cs.EstimatedLostUnits - bs.EstimatedLostUnits) <= 1e-9 && oeeDelta is > 0);

        var bMap = baseline.Rows.ToDictionary(x => x.Category);
        var cMap = current.Rows.ToDictionary(x => x.Category);
        var rows = bMap.Keys.Concat(cMap.Keys).Distinct().Select(cat =>
        {
            bMap.TryGetValue(cat, out var br);
            cMap.TryGetValue(cat, out var cr);
            var bUnits = br?.EstimatedLostUnits ?? 0;
            var cUnits = cr?.EstimatedLostUnits ?? 0;
            double? bAmt = br?.EstimatedLossAmount;
            double? cAmt = cr?.EstimatedLossAmount;
            double? delta = bAmt is double b && cAmt is double c ? Math.Round(c - b, 2) : null;
            var rowImproved = delta is double dd ? dd < 0 : cUnits < bUnits - 1e-9;
            return new OeeLossCostComparisonRow(cat, br?.DurationMs ?? 0, cr?.DurationMs ?? 0, bUnits, cUnits, bAmt, cAmt,
                delta, Change(bAmt, cAmt), rowImproved);
        }).OrderByDescending(r => r.AmountDelta is null ? double.MaxValue : Math.Abs(r.AmountDelta.Value))
            .ThenByDescending(r => r.CurrentUnits).ThenBy(r => r.Category).ToList();

        return new OeeLossCostComparison(bs, cs, amountDelta, Change(bs.EstimatedLossAmount, cs.EstimatedLossAmount),
            unitsDelta, Change(bs.EstimatedLostUnits, cs.EstimatedLostUnits), oeeDelta, improved, rows);
    }

    // 项目收益评估：用基准期与改善后期间的实际损失金额日均差值年化；金额缺失时判为数据不足，不补零不猜测。
    public static OeeImprovementEvaluation Evaluate(OeeImprovementProject project, OeeLossCostSummary baseline, OeeLossCostSummary after)
    {
        var daysB = Math.Max((project.BaselineTo - project.BaselineFrom) / (double)DayMs, 1e-9);
        var daysA = Math.Max((project.AfterTo - project.AfterFrom) / (double)DayMs, 1e-9);
        static double? PerDay(double? amount, double days) => amount is null ? null : Math.Round(amount.Value / days, 2);

        var baselinePerDay = PerDay(baseline.EstimatedLossAmount, daysB);
        var afterPerDay = PerDay(after.EstimatedLossAmount, daysA);
        double? dailySaving = baselinePerDay is double b && afterPerDay is double a ? Math.Round(b - a, 2) : null;
        double? annualized = dailySaving is double ds ? Math.Round(ds * 365.0, 2) : null;
        var investment = (double)Math.Max(0m, project.InvestmentAmount);
        double? netAnnual = annualized is double an ? Math.Round(an - investment, 2) : null;
        double? payback = dailySaving is > 0
            ? (investment <= 0 ? 0 : Math.Round(investment / (dailySaving.Value * 365.0 / 12.0), 2))
            : null;
        double? roi = annualized is double an2 && investment > 0 ? Math.Round((an2 - investment) / investment, 4) : null;
        double? oeeDelta = baseline.Oee is double bo && after.Oee is double ao ? Math.Round(ao - bo, 6) : null;

        var gaps = new List<string>();
        if (baseline.UncostedUnits > 0) gaps.Add("baseline_uncosted_units");
        if (after.UncostedUnits > 0) gaps.Add("after_uncosted_units");
        if (baseline.EstimatedLossAmount is null) gaps.Add("baseline_amount_unavailable");
        if (after.EstimatedLossAmount is null) gaps.Add("after_amount_unavailable");

        var verdict = dailySaving is null ? "insufficient-data"
            : dailySaving > 0 ? "saving"
            : dailySaving < 0 ? "worse" : "no-change";
        var realized = project.Status is OeeImprovementProjectStatuses.Completed or OeeImprovementProjectStatuses.Closed;

        return new OeeImprovementEvaluation(project.Id, project.Name, project.Type, project.LineId, project.LineName,
            project.DeviceId, project.DeviceName, project.Description, project.BaselineFrom, project.BaselineTo,
            project.AfterFrom, project.AfterTo, project.InvestmentAmount, project.Status, project.CompletedTs,
            OeeLossCostMath.NormalizeCurrency(baseline.Currency), baseline, after, baselinePerDay, afterPerDay, dailySaving,
            annualized, netAnnual, payback, roi, baseline.Oee, after.Oee, oeeDelta, verdict,
            "actual-loss-cost-difference-estimated", realized, gaps);
    }

    // 最有价值的改善项目：在收益可计算且年化节省为正的项目中取年化节省最高者；没有则为 null。
    public static OeeImprovementEvaluation? PickMostValuable(IEnumerable<OeeImprovementEvaluation> evaluations) =>
        evaluations.Where(e => e.AnnualizedSaving is > 0)
            .OrderByDescending(e => e.AnnualizedSaving)
            .ThenBy(e => e.ProjectId)
            .FirstOrDefault();
}