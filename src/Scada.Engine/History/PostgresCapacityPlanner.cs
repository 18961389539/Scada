using System.Globalization;

namespace Scada.Engine.History;

/// <summary>
/// PostgreSQL 历史库容量推荐输入。默认每行字节数是"含主键/索引/TOAST/分区开销"的有效字节假设（来自 P1-5 实测的
/// 50,000 行微基准与 1000 万行分区测试量级），必须用 tools/Scada.HistoryBenchmark --mode benchmark --evidence-dir
/// 在目标机型/目标 PostgreSQL 版本上实测并用 capacity-calibration 证据校准后再用于采购承诺。
/// </summary>
public sealed record PostgresCapacityInput(
    string Scenario,
    int Tags,
    double SampleIntervalSeconds,
    double RawRetentionMonths,
    double Agg5RetentionDays,
    double AggHourRetentionDays,
    double BytesPerRawRow = 130d,
    double BytesPerAgg5MinRow = 140d,
    double BytesPerAggHourRow = 140d,
    double WalBytesPerRawByte = 0.35d,
    double BackupCompressionRatio = 0.25d,
    int BackupCopies = 2,
    int StandbyNodes = 1,
    int WalArchiveRetentionDays = 14,
    double SafetyFactor = 1.25d);

public sealed record PostgresCapacityEstimate(
    string Scenario,
    int Tags,
    double SampleIntervalSeconds,
    double RawRowsPerSecond,
    double RawRowsPerDay,
    double RawRowsPerMonth,
    double RawOnlineBytes,
    double Agg5OnlineBytes,
    double AggHourOnlineBytes,
    double OnlineBytes,
    double PerNodeOnlineVolumeGiB,
    double WalBytesPerDay,
    double WalArchiveVolumeGiB,
    double CompressedBackupGiBPerCopy,
    double RecommendedBackupVolumeGiB,
    double RecommendedTotalDiskGiB,
    int RecommendedCpuCores,
    int RecommendedMemoryGb,
    int RecommendedMaxConnections,
    int RecommendedQueryConcurrency,
    string Assumptions);

/// <summary>
/// 生产容量推荐表计算器：按测点数、有效采样间隔、保留期与每行有效字节估算原始/聚合在线容量、WAL、备份与总磁盘，
/// 并给出起步 CPU/RAM/连接数建议。它是规划模型，不是硬件承诺；结果经 HistoryBenchmark 输出 JSON 与文档表格对照。
/// </summary>
public static class PostgresCapacityPlanner
{
    public const double DaysPerMonth = 30.44d;
    private const double GiB = 1024d * 1024 * 1024;

    public static readonly IReadOnlyList<PostgresCapacityInput> RecommendedScenarios =
    [
        new("小型：1,000 测点 @5s，原始 12 个月，5 分钟聚合 180 天，小时聚合 12 个月", 1_000, 5d, 12d, 180d, 365d),
        new("中型：5,000 测点 @2s，原始 12 个月，5 分钟聚合 365 天，小时聚合 24 个月", 5_000, 2d, 12d, 365d, 730d),
        new("大型：20,000 测点 @1s，原始 24 个月，5 分钟聚合 365 天，小时聚合 36 个月", 20_000, 1d, 24d, 365d, 1_095d),
    ];

    public static PostgresCapacityEstimate Estimate(PostgresCapacityInput input)
    {
        if (input.Tags <= 0) throw new ArgumentOutOfRangeException(nameof(input), "Tags 必须大于 0");
        if (input.SampleIntervalSeconds <= 0) throw new ArgumentOutOfRangeException(nameof(input), "SampleIntervalSeconds 必须大于 0");
        if (input.RawRetentionMonths <= 0) throw new ArgumentOutOfRangeException(nameof(input), "RawRetentionMonths 必须大于 0");
        if (input.BytesPerRawRow <= 0 || input.BytesPerAgg5MinRow <= 0 || input.BytesPerAggHourRow <= 0)
            throw new ArgumentOutOfRangeException(nameof(input), "每行字节假设必须大于 0");
        if (input.SafetyFactor < 1d) throw new ArgumentOutOfRangeException(nameof(input), "SafetyFactor 必须 ≥ 1");
        if (input.StandbyNodes < 0 || input.BackupCopies < 0 || input.WalArchiveRetentionDays < 0)
            throw new ArgumentOutOfRangeException(nameof(input), "备库数/备份份数/WAL 保留天数不能为负");

        var rowsPerSecond = input.Tags / input.SampleIntervalSeconds;
        var rowsPerDay = rowsPerSecond * 86_400d;
        var rowsPerMonth = rowsPerDay * DaysPerMonth;
        // 保留期按"多算一个截止整月"规划（与 SQLite 容量情景的口径一致），并加安全余量；避免分区边界月被低估。
        var rawMonths = input.RawRetentionMonths + 1d;
        var rawBytes = rowsPerMonth * rawMonths * input.BytesPerRawRow;
        var rawRetentionDays = rawMonths * DaysPerMonth;
        var agg5Days = input.Agg5RetentionDays <= 0 ? rawRetentionDays : input.Agg5RetentionDays;
        var aggHourDays = input.AggHourRetentionDays <= 0 ? rawRetentionDays : input.AggHourRetentionDays;
        // 聚合桶数量只与测点数×时间桶数有关（每个 5 分钟/小时桶最多一行），与原始采样间隔无关。
        var agg5Bytes = input.Tags * (86_400d / 300d) * agg5Days * input.BytesPerAgg5MinRow;
        var aggHourBytes = input.Tags * (86_400d / 3_600d) * aggHourDays * input.BytesPerAggHourRow;
        var onlineBytes = rawBytes + agg5Bytes + aggHourBytes;
        var perNodeOnlineGiB = onlineBytes * input.SafetyFactor / GiB;
        var walBytesPerDay = (rowsPerDay * input.BytesPerRawRow + input.Tags * (86_400d / 300d) * input.BytesPerAgg5MinRow
            + input.Tags * (86_400d / 3_600d) * input.BytesPerAggHourRow) * input.WalBytesPerRawByte;
        var walArchiveGiB = walBytesPerDay * input.WalArchiveRetentionDays * input.SafetyFactor / GiB;
        var backupPerCopyGiB = onlineBytes * input.BackupCompressionRatio * input.SafetyFactor / GiB;
        var backupGiB = backupPerCopyGiB * input.BackupCopies;
        var totalDiskGiB = perNodeOnlineGiB * (1 + input.StandbyNodes) + walArchiveGiB + backupGiB;

        var cpu = rowsPerSecond switch { <= 500 => 4, <= 5_000 => 8, <= 20_000 => 16, _ => 32 };
        var memory = rowsPerSecond switch { <= 500 => 8, <= 5_000 => 16, <= 20_000 => 32, _ => 64 };
        var maxConnections = input.Tags switch { <= 1_000 => 100, <= 5_000 => 150, <= 20_000 => 250, _ => 400 };
        var queryConcurrency = rowsPerSecond switch { <= 500 => 4, <= 5_000 => 8, _ => 16 };
        var assumptions = string.Create(CultureInfo.InvariantCulture,
            $"有效每行 {input.BytesPerRawRow:0.#}B 原始 / {input.BytesPerAgg5MinRow:0.#}B 聚合；WAL={input.WalBytesPerRawByte:0.##}×；压缩备份={input.BackupCompressionRatio:0.##}×共 {input.BackupCopies} 份；" +
            $"备库 {input.StandbyNodes} 个；WAL 归档保留 {input.WalArchiveRetentionDays} 天；安全系数 {input.SafetyFactor:0.##}；原始保留加 1 个截止整月；按 UTC 月/秒均匀采样估算");
        return new PostgresCapacityEstimate(
            input.Scenario,
            input.Tags,
            input.SampleIntervalSeconds,
            Math.Round(rowsPerSecond, 2),
            Math.Round(rowsPerDay),
            Math.Round(rowsPerMonth),
            Math.Round(rawBytes),
            Math.Round(agg5Bytes),
            Math.Round(aggHourBytes),
            Math.Round(onlineBytes),
            Math.Round(perNodeOnlineGiB, 2),
            Math.Round(walBytesPerDay),
            Math.Round(walArchiveGiB, 2),
            Math.Round(backupPerCopyGiB, 2),
            Math.Round(backupGiB, 2),
            Math.Round(totalDiskGiB, 2),
            cpu,
            memory,
            maxConnections,
            queryConcurrency,
            assumptions);
    }

    public static IReadOnlyList<PostgresCapacityEstimate> EstimateRecommended() =>
        RecommendedScenarios.Select(Estimate).ToList();
}
