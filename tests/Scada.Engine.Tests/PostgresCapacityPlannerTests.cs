using Scada.Engine.History;

namespace Scada.Engine.Tests;

public sealed class PostgresCapacityPlannerTests
{
    [Fact]
    public void RecommendedScenariosReturnPositiveCalibratableEstimates()
    {
        var estimates = PostgresCapacityPlanner.EstimateRecommended();
        Assert.Equal(3, estimates.Count);
        Assert.Equal(new[] { 1000, 5000, 20000 }, estimates.Select(e => e.Tags).ToArray());
        foreach (var e in estimates)
        {
            Assert.True(e.RawRowsPerSecond > 0);
            Assert.True(e.RawRowsPerDay > e.RawRowsPerSecond);
            Assert.True(e.RawOnlineBytes > 0);
            Assert.True(e.Agg5OnlineBytes > 0);
            Assert.True(e.AggHourOnlineBytes > 0);
            Assert.True(e.OnlineBytes >= e.RawOnlineBytes);
            Assert.True(e.PerNodeOnlineVolumeGiB > 0);
            Assert.True(e.WalBytesPerDay > 0);
            Assert.True(e.WalArchiveVolumeGiB > 0);
            Assert.True(e.RecommendedBackupVolumeGiB >= e.CompressedBackupGiBPerCopy);
            Assert.True(e.RecommendedTotalDiskGiB > e.PerNodeOnlineVolumeGiB);
            Assert.True(e.RecommendedCpuCores >= 4);
            Assert.True(e.RecommendedMemoryGb >= 8);
            Assert.Contains("安全系数", e.Assumptions);
        }
        Assert.True(estimates[1].OnlineBytes > estimates[0].OnlineBytes);
        Assert.True(estimates[2].OnlineBytes > estimates[1].OnlineBytes);
    }

    [Fact]
    public void EstimateScalesLinearlyWithTagsAndAccountsForStandbyAndBackupCopies()
    {
        var single = new PostgresCapacityInput("t", 1000, 5, 12, 180, 365);
        var doubled = single with { Tags = 2000 };
        var a = PostgresCapacityPlanner.Estimate(single);
        var b = PostgresCapacityPlanner.Estimate(doubled);
        Assert.Equal(a.RawRowsPerSecond * 2, b.RawRowsPerSecond, 6);
        Assert.Equal(a.RawOnlineBytes * 2, b.RawOnlineBytes, 0);
        Assert.Equal(a.Agg5OnlineBytes * 2, b.Agg5OnlineBytes, 0);
        Assert.Equal(a.WalBytesPerDay * 2, b.WalBytesPerDay, 0);
        Assert.InRange(Math.Abs(a.CompressedBackupGiBPerCopy * 2 - b.CompressedBackupGiBPerCopy), 0, 0.05);

        var noStandbyNoBackup = PostgresCapacityPlanner.Estimate(single with { StandbyNodes = 0, BackupCopies = 0, WalArchiveRetentionDays = 0 });
        Assert.Equal(noStandbyNoBackup.PerNodeOnlineVolumeGiB, noStandbyNoBackup.RecommendedTotalDiskGiB, 6);
        var withStandby = PostgresCapacityPlanner.Estimate(single with { BackupCopies = 0, WalArchiveRetentionDays = 0, StandbyNodes = 2 });
        Assert.InRange(Math.Abs(noStandbyNoBackup.PerNodeOnlineVolumeGiB * 3 - withStandby.RecommendedTotalDiskGiB), 0, 0.02);
    }

    [Fact]
    public void ZeroAggregateRetentionFallsBackToRawRetentionAndInvalidInputsThrow()
    {
        var baseInput = new PostgresCapacityInput("t", 100, 10, 6, 0, 0);
        var estimate = PostgresCapacityPlanner.Estimate(baseInput);
        var rawDays = (6 + 1) * PostgresCapacityPlanner.DaysPerMonth;
        var explicitDays = PostgresCapacityPlanner.Estimate(baseInput with { Agg5RetentionDays = rawDays, AggHourRetentionDays = rawDays });
        Assert.Equal(explicitDays.Agg5OnlineBytes, estimate.Agg5OnlineBytes, 0);
        Assert.Equal(explicitDays.AggHourOnlineBytes, estimate.AggHourOnlineBytes, 0);

        Assert.Throws<ArgumentOutOfRangeException>(() => PostgresCapacityPlanner.Estimate(baseInput with { Tags = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => PostgresCapacityPlanner.Estimate(baseInput with { SampleIntervalSeconds = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => PostgresCapacityPlanner.Estimate(baseInput with { RawRetentionMonths = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => PostgresCapacityPlanner.Estimate(baseInput with { BytesPerRawRow = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => PostgresCapacityPlanner.Estimate(baseInput with { SafetyFactor = 0.5 }));
    }
}
