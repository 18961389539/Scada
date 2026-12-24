using Microsoft.Extensions.Options;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;

namespace Scada.Engine.History;

/// <summary>
/// 由 ScadaSettings 驱动的保留策略：原始月库按 UTC 月、5 分钟聚合按小时对齐、小时聚合按天、归档库按月。
/// 预演、清理、自动归档与容量报告都从这里取截止点，保证“预演看到什么，清理就做什么”。
/// </summary>
public sealed class ConfigurableHistoryRetentionPolicy : IHistoryRetentionPolicy
{
    private readonly ScadaSettings _settings;

    public ConfigurableHistoryRetentionPolicy(IOptions<ScadaSettings> settings) : this(settings.Value)
    {
    }

    public ConfigurableHistoryRetentionPolicy(ScadaSettings settings)
    {
        _settings = settings;
    }

    public int RawRetentionMonths => Math.Max(1, _settings.HistoryRetentionMonths);
    public int FiveMinuteRetentionDays => Math.Max(1, _settings.Agg5MinRetentionDays);
    public int HourRetentionDays => Math.Max(0, _settings.AggHourRetentionDays);
    public int ArchiveRetentionMonths => Math.Max(0, _settings.HistoryArchiveRetentionMonths);

    public (int Year, int Month) RawCutoff(DateTimeOffset now)
    {
        var cutoff = now.UtcDateTime.AddMonths(-RawRetentionMonths);
        return (cutoff.Year, cutoff.Month);
    }

    public string RawCutoffMonth(DateTimeOffset now)
    {
        var cutoff = RawCutoff(now);
        return $"{cutoff.Year:0000}-{cutoff.Month:00}";
    }

    public bool IsRawExpired(int year, int month, DateTimeOffset now)
    {
        var cutoff = RawCutoff(now);
        return year < cutoff.Year || (year == cutoff.Year && month < cutoff.Month);
    }

    public (long FiveMinuteCutoff, long? HourCutoff) AggregateCutoffs(DateTimeOffset now)
    {
        var cutoff = now.AddDays(-FiveMinuteRetentionDays).ToUnixTimeMilliseconds();
        cutoff -= cutoff % PendingAggregation.HourMs;
        var hourCutoff = HourRetentionDays > 0
            ? now.AddDays(-HourRetentionDays).ToUnixTimeMilliseconds()
            : (long?)null;
        return (cutoff, hourCutoff);
    }

    public DateTimeOffset? ArchiveCutoff(DateTimeOffset now) =>
        ArchiveRetentionMonths > 0 ? now.AddMonths(-ArchiveRetentionMonths) : null;

    public bool IsArchiveExpired(DateTimeOffset archivedAt, DateTimeOffset now) =>
        ArchiveCutoff(now) is { } cutoff && archivedAt < cutoff;

    public HistoryRetentionPolicySnapshot Describe(DateTimeOffset now)
    {
        var rawCutoff = RawCutoff(now);
        var rawCutoffAt = new DateTimeOffset(rawCutoff.Year, rawCutoff.Month, 1, 0, 0, 0, TimeSpan.Zero);
        var (fiveMinuteCutoff, hourCutoff) = AggregateCutoffs(now);
        var archiveCutoff = ArchiveCutoff(now);
        var archiveAfterDays = Math.Max(1, _settings.HistoryArchiveAfterDays);

        var rules = new List<HistoryRetentionRule>
        {
            new(
                "raw",
                "History",
                "原始历史月库",
                nameof(ScadaSettings.HistoryRetentionMonths),
                RawRetentionMonths,
                "month",
                true,
                rawCutoffAt,
                $"保留最近 {RawRetentionMonths} 个月；早于 {rawCutoff.Year:0000}-{rawCutoff.Month:00} 的完整月库进入清理范围"),
            new(
                "agg5m",
                "History",
                "5 分钟聚合",
                nameof(ScadaSettings.Agg5MinRetentionDays),
                FiveMinuteRetentionDays,
                "day",
                true,
                DateTimeOffset.FromUnixTimeMilliseconds(fiveMinuteCutoff),
                $"保留最近 {FiveMinuteRetentionDays} 天（按小时对齐删除，避免拆散小时聚合窗口）"),
            new(
                "agghour",
                "History",
                "小时聚合",
                nameof(ScadaSettings.AggHourRetentionDays),
                HourRetentionDays,
                "day",
                HourRetentionDays > 0,
                hourCutoff is { } h ? DateTimeOffset.FromUnixTimeMilliseconds(h) : null,
                HourRetentionDays > 0 ? $"保留最近 {HourRetentionDays} 天" : "0 表示永久保留"),
            new(
                "archive",
                "Archive",
                "归档库",
                nameof(ScadaSettings.HistoryArchiveRetentionMonths),
                ArchiveRetentionMonths,
                "month",
                ArchiveRetentionMonths > 0,
                archiveCutoff,
                ArchiveRetentionMonths > 0 ? $"归档包保留最近 {ArchiveRetentionMonths} 个月，到期自动清理" : "0 表示永久保留"),
            new(
                "archive_after",
                "Archive",
                "归档启动条件",
                nameof(ScadaSettings.HistoryArchiveAfterDays),
                archiveAfterDays,
                "day",
                _settings.HistoryArchiveEnabled,
                now.AddDays(-archiveAfterDays),
                _settings.HistoryArchiveEnabled
                    ? $"已结束的原始月库超过 {archiveAfterDays} 天且无待聚合窗口后归档（{_settings.HistoryArchiveGranularity} 粒度）"
                    : "归档未启用：到期原始月库经清理前快照后直接删除"),
            new(
                "archive_size_warn",
                "Archive",
                "归档库容量告警阈值",
                nameof(ScadaSettings.HistoryArchiveSizeWarnGb),
                0,
                "gb",
                _settings.HistoryArchiveSizeWarnGb > 0,
                null,
                _settings.HistoryArchiveSizeWarnGb > 0 ? $"归档库占用达到 {_settings.HistoryArchiveSizeWarnGb:0.##} GB 时告警" : "0 表示关闭归档容量阈值告警")
        };

        return new HistoryRetentionPolicySnapshot(now, RawRetentionMonths, FiveMinuteRetentionDays, HourRetentionDays,
            ArchiveRetentionMonths, $"{rawCutoff.Year:0000}-{rawCutoff.Month:00}", rules);
    }
}