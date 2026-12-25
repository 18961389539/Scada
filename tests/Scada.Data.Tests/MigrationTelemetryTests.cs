using Scada.Data;

namespace Scada.Data.Tests;

/// <summary>/metrics 暴露的迁移快照：只记录本次启动，重启后重新记，不累加。</summary>
public sealed class MigrationTelemetryTests
{
    [Fact]
    public void UninitializedHostReportsNoMigrationData()
    {
        var telemetry = new MigrationTelemetry();
        Assert.False(telemetry.Recorded);
        Assert.Equal(0, telemetry.Applied);
        Assert.Equal(0, telemetry.Total);
    }

    [Fact]
    public void RecordPublishesAllFieldsAndOverwritesOnTheNextStart()
    {
        var telemetry = new MigrationTelemetry();
        telemetry.Record(12, 12, 63, 4.25);
        Assert.True(telemetry.Recorded);
        Assert.Equal(12, telemetry.Pending);
        Assert.Equal(12, telemetry.Applied);
        Assert.Equal(63, telemetry.Total);
        Assert.Equal(4.25, telemetry.DurationSeconds, 2);
        Assert.True(telemetry.RecordedAt > DateTimeOffset.UtcNow.AddMinutes(-1));

        // 下一次启动必须覆盖，不能把两次启动的条数累加成 counter。
        telemetry.Record(0, 0, 63, 0.02);
        Assert.Equal(0, telemetry.Applied);
        Assert.Equal(63, telemetry.Total);
    }

    [Fact]
    public void RecordRunKeepsPerDatabaseAndPerMigrationTimings()
    {
        var telemetry = new MigrationTelemetry();
        var now = DateTimeOffset.UtcNow;
        telemetry.RecordRun(new MigrationRunTiming(
            "runtime", 2, 2, 30, 0.25,
            [
                new MigrationStepTiming("m1", 100, now),
                new MigrationStepTiming("m2", 150, now)
            ], now));
        telemetry.RecordRun(new MigrationRunTiming(
            "config", 1, 1, 34, 0.5,
            [new MigrationStepTiming("c1", 500, now)], now));
        telemetry.RecordRun(new MigrationRunTiming(
            "history:raw_202612.db", 1, 1, 1, 0.02,
            [new MigrationStepTiming("h1", 20, now)], now));

        Assert.True(telemetry.Recorded);
        Assert.Equal(34, telemetry.Total);
        Assert.Equal(1, telemetry.Applied);
        Assert.Equal(0.5, telemetry.DurationSeconds, 3);
        Assert.Equal(3, telemetry.Runs.Count);
        var config = Assert.Single(telemetry.Runs, x => x.Database == "config");
        Assert.Single(config.Steps);
        Assert.Equal(500, config.Steps[0].DurationMs);
        Assert.Contains(telemetry.Runs, x => x.Database == "history:raw_202612.db" && x.Steps.Count == 1);

        // 同一库再次初始化覆盖该库的本轮快照，不累加；其它库/历史年月不受影响。
        var later = DateTimeOffset.UtcNow.AddSeconds(1);
        telemetry.RecordRun(new MigrationRunTiming("config", 0, 0, 34, 0.01, [], later));
        Assert.Equal(0, telemetry.Applied);
        Assert.Equal(0.01, telemetry.DurationSeconds, 3);
        Assert.Equal(3, telemetry.Runs.Count);
        Assert.Empty(Assert.Single(telemetry.Runs, x => x.Database == "config").Steps);
    }
}
