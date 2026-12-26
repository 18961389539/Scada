using Scada.Engine.Calculations;

namespace Scada.Engine.Tests;

/// <summary>
/// P1-23 时区契约：固定使用自建夏令时规则，避免依赖运行机器的 tzdata；
/// 校验春季 23 小时日、秋季 25 小时日、重复小时分桶与不存在的本地时刻。
/// </summary>
public sealed class ZoneTimeDstTests
{
    private static TimeZoneInfo TestDstZone()
    {
        var spring = TimeZoneInfo.TransitionTime.CreateFloatingDateRule(
            new DateTime(1, 1, 1, 2, 0, 0), 3, 2, DayOfWeek.Sunday);
        var fall = TimeZoneInfo.TransitionTime.CreateFloatingDateRule(
            new DateTime(1, 1, 1, 2, 0, 0), 11, 1, DayOfWeek.Sunday);
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            new DateTime(2020, 1, 1), new DateTime(2030, 12, 31), TimeSpan.FromHours(1), spring, fall);
        return TimeZoneInfo.CreateCustomTimeZone(
            "Scada-Test-DST", TimeSpan.FromHours(-5), "Test DST", "Test Standard", "Test Daylight", [rule]);
    }

    private static long Utc(int year, int month, int day, int hour, int minute = 0) =>
        new DateTimeOffset(year, month, day, hour, minute, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();

    [Fact]
    public void SpringForwardDayIsTwentyThreeHoursAndFloorHourKeepsLocalWallClock()
    {
        var zone = TestDstZone();
        var invalid = new DateTime(2026, 3, 8, 2, 30, 0, DateTimeKind.Unspecified);
        Assert.True(zone.IsInvalidTime(invalid));

        // 2026-03-08 00:00 EST = 05:00 UTC；次日 00:00 EDT = 04:00 UTC，整天只有 23 小时。
        var dayStart = Utc(2026, 3, 8, 5);
        var nextDay = Utc(2026, 3, 9, 4);
        Assert.Equal(dayStart, ZoneTime.DayStart(Utc(2026, 3, 8, 12), zone));
        Assert.Equal(nextDay, ZoneTime.NextDay(dayStart, zone));
        Assert.Equal(TimeSpan.FromHours(23), TimeSpan.FromMilliseconds(nextDay - dayStart));

        // 01:30 EST 与 03:30 EDT 分别落在各自本地整点，跨过不存在的 02:xx。
        Assert.Equal(Utc(2026, 3, 8, 6), ZoneTime.FloorHour(Utc(2026, 3, 8, 6, 30), zone));
        Assert.Equal(Utc(2026, 3, 8, 7), ZoneTime.FloorHour(Utc(2026, 3, 8, 7, 30), zone));
        Assert.Equal(TimeSpan.FromHours(1),
            TimeSpan.FromMilliseconds(ZoneTime.FloorHour(Utc(2026, 3, 8, 7, 30), zone)
                - ZoneTime.FloorHour(Utc(2026, 3, 8, 6, 30), zone)));
    }

    [Fact]
    public void FallBackDayIsTwentyFiveHoursAndRepeatedHourProducesTwoDistinctBuckets()
    {
        var zone = TestDstZone();
        var ambiguous = new DateTime(2026, 11, 1, 1, 30, 0, DateTimeKind.Unspecified);
        Assert.True(zone.IsAmbiguousTime(ambiguous));
        Assert.Equal(new[] { TimeSpan.FromHours(-4), TimeSpan.FromHours(-5) },
            zone.GetAmbiguousTimeOffsets(ambiguous).OrderByDescending(x => x).ToArray());

        // 2026-11-01 00:00 EDT = 04:00 UTC；次日 00:00 EST = 05:00 UTC，整天有 25 小时。
        var dayStart = Utc(2026, 11, 1, 4);
        var nextDay = Utc(2026, 11, 2, 5);
        Assert.Equal(dayStart, ZoneTime.DayStart(Utc(2026, 11, 1, 16), zone));
        Assert.Equal(nextDay, ZoneTime.NextDay(dayStart, zone));
        Assert.Equal(TimeSpan.FromHours(25), TimeSpan.FromMilliseconds(nextDay - dayStart));

        // 01:30 出现两次：第一次为 EDT（-04:00），第二次为 EST（-05:00），不能被压成同一个小时桶。
        var firstOneThirty = Utc(2026, 11, 1, 5, 30);
        var secondOneThirty = Utc(2026, 11, 1, 6, 30);
        var firstBucket = ZoneTime.FloorHour(firstOneThirty, zone);
        var secondBucket = ZoneTime.FloorHour(secondOneThirty, zone);
        Assert.Equal(Utc(2026, 11, 1, 5), firstBucket);
        Assert.Equal(Utc(2026, 11, 1, 6), secondBucket);
        Assert.NotEqual(firstBucket, secondBucket);
        Assert.Equal(TimeSpan.FromHours(1), TimeSpan.FromMilliseconds(secondBucket - firstBucket));
        Assert.Equal(dayStart, ZoneTime.DayStart(secondOneThirty, zone));
    }

    [Fact]
    public void OrdinaryDayRemainsTwentyFourHours()
    {
        var zone = TestDstZone();
        var dayStart = ZoneTime.DayStart(Utc(2026, 6, 15, 12), zone);
        Assert.Equal(Utc(2026, 6, 15, 4), dayStart);
        Assert.Equal(Utc(2026, 6, 16, 4), ZoneTime.NextDay(dayStart, zone));
        Assert.Equal(TimeSpan.FromHours(24), TimeSpan.FromMilliseconds(ZoneTime.NextDay(dayStart, zone) - dayStart));
    }
}
