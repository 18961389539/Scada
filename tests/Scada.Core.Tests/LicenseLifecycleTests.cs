using Scada.Core.Licensing;

namespace Scada.Core.Tests;

public class LicenseLifecycleTests
{
    private static LicensePayload Payload(string licenseId = "SC-1", string machineId = "ABCDE-FGHIJ", long expiresAt = 2_000_000_000) =>
        new() { LicenseId = licenseId, MachineId = machineId, ExpiresAt = expiresAt };

    [Theory]
    [InlineData(LicenseStatus.Expired)]
    [InlineData(LicenseStatus.Invalid)]
    [InlineData(LicenseStatus.Tampered)]
    public void BlockedStatuses_DenyAllFiveCapabilities_ByDefault(LicenseStatus status)
    {
        Assert.True(LicensePolicy.IsBlocked(status));
        var impact = LicensePolicy.Impact(status);
        Assert.Equal(5, impact.Length);
        Assert.All(impact, item =>
        {
            Assert.Equal(LicenseDisposition.Denied, item.Current);
            Assert.Equal(LicenseDisposition.Denied, item.AfterExpiry);
        });
        foreach (var capability in LicenseLifecycleTests.AllCapabilities)
        {
            Assert.False(LicensePolicy.Allows(status, capability));
        }
    }

    private static LicenseCapability[] AllCapabilities => Enum.GetValues<LicenseCapability>();

    [Fact]
    public void ExpiringSoon_WarnsEveryCapability_ButStillAllows()
    {
        var impact = LicensePolicy.Impact(LicenseStatus.ExpiringSoon);

        Assert.All(impact, item =>
        {
            Assert.Equal(LicenseDisposition.Warned, item.Current);
            Assert.Equal(LicenseDisposition.Denied, item.AfterExpiry);
            Assert.True(LicensePolicy.Allows(LicenseStatus.ExpiringSoon, item.Capability));
        });
    }

    [Theory]
    [InlineData(LicenseStatus.Active)]
    [InlineData(LicenseStatus.Trial)]
    public void ActiveAndTrial_AllowEveryCapability(LicenseStatus status)
    {
        var impact = LicensePolicy.Impact(status);

        Assert.All(impact, item => Assert.Equal(LicenseDisposition.Allowed, item.Current));
        Assert.All(AllCapabilities, capability => Assert.True(LicensePolicy.Allows(status, capability)));
    }

    [Fact]
    public void ContractAllowedWhenBlocked_ReleasesOnlyListedCapabilities()
    {
        LicenseCapability[] contract = [LicenseCapability.Monitoring, LicenseCapability.Alarms];

        Assert.True(LicensePolicy.Allows(LicenseStatus.Expired, LicenseCapability.Monitoring, contract));
        Assert.True(LicensePolicy.Allows(LicenseStatus.Expired, LicenseCapability.Alarms, contract));
        Assert.False(LicensePolicy.Allows(LicenseStatus.Expired, LicenseCapability.Export, contract));
        Assert.False(LicensePolicy.Allows(LicenseStatus.Expired, LicenseCapability.Maintenance, contract));
        Assert.False(LicensePolicy.Allows(LicenseStatus.Expired, LicenseCapability.WriteControl, contract));

        var impact = LicensePolicy.Impact(LicenseStatus.Expired, contract).ToDictionary(x => x.Capability);
        Assert.Equal(LicenseDisposition.Allowed, impact[LicenseCapability.Monitoring].Current);
        Assert.Equal(LicenseDisposition.Allowed, impact[LicenseCapability.Alarms].Current);
        Assert.Equal(LicenseDisposition.Denied, impact[LicenseCapability.Export].Current);
        Assert.Equal(LicenseDisposition.Denied, impact[LicenseCapability.WriteControl].Current);
        // 合同放行只影响当前处置，不影响后台继续项，也不改变"到期后"的基线处置。
        foreach (var item in impact.Values)
        {
            var expectedAfterExpiry = contract.Contains(item.Capability) ? LicenseDisposition.Allowed : LicenseDisposition.Denied;
            Assert.Equal(expectedAfterExpiry, item.AfterExpiry);
        }
        Assert.True(impact[LicenseCapability.Monitoring].BackgroundContinues);
        Assert.False(impact[LicenseCapability.Maintenance].BackgroundContinues);
    }

    [Fact]
    public void BackgroundContinues_OnlyForMonitoringAndAlarms()
    {
        Assert.True(LicensePolicy.BackgroundContinues(LicenseCapability.Monitoring));
        Assert.True(LicensePolicy.BackgroundContinues(LicenseCapability.Alarms));
        Assert.False(LicensePolicy.BackgroundContinues(LicenseCapability.Export));
        Assert.False(LicensePolicy.BackgroundContinues(LicenseCapability.Maintenance));
        Assert.False(LicensePolicy.BackgroundContinues(LicenseCapability.WriteControl));
    }

    [Fact]
    public void NormalizeReminderDays_DropsInvalidAndSortsDescending()
    {
        Assert.Equal([30, 15, 3], LicenseLifecycle.NormalizeReminderDays([3, 0, 15, 3, -2, 30]));
        Assert.Empty(LicenseLifecycle.NormalizeReminderDays(null));
        Assert.Empty(LicenseLifecycle.NormalizeReminderDays([0, -1]));
    }

    [Fact]
    public void Reminders_FollowScheduleAndExposeCurrentAndNext()
    {
        long now = 1_000_000_000;
        long expires = now + 10 * 86_400L;

        var schedule = LicenseLifecycle.Reminders(expires, now, [30, 15, 7, 3, 1]);

        Assert.Equal([30, 15, 7, 3, 1], schedule.Stages.Select(s => s.DaysBefore));
        Assert.Equal([true, true, false, false, false], schedule.Stages.Select(s => s.Reached));
        Assert.Equal(30, schedule.Stages[0].DaysBefore);
        Assert.Equal(expires - 30 * 86_400L, schedule.Stages[0].DueAt.ToUnixTimeSeconds());
        Assert.Equal(15, schedule.Current!.DaysBefore);
        Assert.Equal(expires - 7 * 86_400L, schedule.NextDueAt!.Value.ToUnixTimeSeconds());
    }

    [Fact]
    public void Reminders_WithinOneDay_CurrentIsOneDayStageAndNoNext()
    {
        long now = 1_000_000_000;
        long expires = now + 20 * 3_600L; // 还剩不到 1 天（向上取整为 1 天）

        var schedule = LicenseLifecycle.Reminders(expires, now, [30, 15, 7, 3, 1]);

        Assert.Equal(1, schedule.Current!.DaysBefore);
        Assert.Null(schedule.NextDueAt);
        Assert.Equal(expires - 86_400L, schedule.Current.DueAt.ToUnixTimeSeconds());
    }

    [Fact]
    public void Reminders_BeforeFirstStage_CurrentIsNullAndNextIsLongestLead()
    {
        long now = 1_000_000_000;
        long expires = now + 60 * 86_400L;

        var schedule = LicenseLifecycle.Reminders(expires, now, [30, 15, 7, 3, 1]);

        Assert.All(schedule.Stages, stage => Assert.False(stage.Reached));
        Assert.Null(schedule.Current);
        Assert.Equal(expires - 30 * 86_400L, schedule.NextDueAt!.Value.ToUnixTimeSeconds());
    }

    [Fact]
    public void Reminders_AfterExpiry_AllStagesReachedAndNoNext()
    {
        long now = 1_000_000_000;
        long expires = now - 10 * 86_400L;

        var schedule = LicenseLifecycle.Reminders(expires, now, [30, 15, 7, 3, 1]);

        Assert.All(schedule.Stages, stage => Assert.True(stage.Reached));
        Assert.Equal(1, schedule.Current!.DaysBefore);
        Assert.Null(schedule.NextDueAt);
    }

    [Fact]
    public void Reminders_WithoutConfiguredDays_ProduceEmptySchedule()
    {
        var schedule = LicenseLifecycle.Reminders(2_000_000_000, 1_000_000_000, []);

        Assert.Empty(schedule.Stages);
        Assert.Null(schedule.Current);
        Assert.Null(schedule.NextDueAt);
    }

    [Fact]
    public void ClassifyChange_DistinguishesNewRenewalReplacementShortenedReissue()
    {
        const string machine = "ABCDE-FGHIJ";
        var previous = Payload("SC-1", machine, 2_000_000_000);
        var next = Payload("SC-2", machine, 2_100_000_000);

        Assert.Equal(LicenseChangeKind.New, LicenseLifecycle.ClassifyChange(null, next, machine));
        Assert.Equal(LicenseChangeKind.Renewal, LicenseLifecycle.ClassifyChange(previous, next, machine));
        Assert.Equal(LicenseChangeKind.Shortened, LicenseLifecycle.ClassifyChange(next, previous, machine));
        Assert.Equal(LicenseChangeKind.Reissue, LicenseLifecycle.ClassifyChange(previous, previous with { LicenseId = "SC-9" }, machine));
        Assert.Equal(LicenseChangeKind.Reissue, LicenseLifecycle.ClassifyChange(previous, previous, machine));
    }

    [Fact]
    public void ClassifyChange_DetectsMachineReplacementEitherWay()
    {
        const string newMachine = "NEWPC-12345";
        var oldOnOldMachine = Payload("SC-1", "OLDPC-12345", 2_000_000_000);
        var newOnNewMachine = Payload("SC-1", newMachine, 2_100_000_000);

        // 在旧机上预览新机授权：仍算换机（绑定机器变化）。
        Assert.Equal(LicenseChangeKind.MachineReplacement, LicenseLifecycle.ClassifyChange(oldOnOldMachine, newOnNewMachine, "OLDPC-12345"));

        // 在新机上遇到旧机留下的激活码（不匹配本机）：新的本机授权也算换机。
        Assert.Equal(LicenseChangeKind.MachineReplacement, LicenseLifecycle.ClassifyChange(oldOnOldMachine, newOnNewMachine, newMachine));

        // 绑定机器的分隔符/大小写差异不算换机。
        Assert.Equal(LicenseChangeKind.Renewal, LicenseLifecycle.ClassifyChange(
            Payload("SC-1", "abcde-fghij", 2_000_000_000),
            Payload("SC-1", "ABCDE FGHIJ", 2_100_000_000),
            "ABCDE-FGHIJ"));
    }

    [Fact]
    public void RenewalRequest_SignRoundTripsAndDetectsTampering()
    {
        var request = new LicenseRenewalRequest
        {
            RequestId = "LR-0001",
            Purpose = LicenseRenewalPurpose.MachineReplacement,
            SiteName = "一号污水厂",
            MachineId = "newpc-12345",
            PreviousMachineId = "oldpc-12345",
            LicenseId = "SC-1",
            Customer = "某某客户",
            CurrentExpiresAt = DateTimeOffset.FromUnixTimeSeconds(2_000_000_000),
            Note = "更换工控机",
            RequestedAt = DateTimeOffset.FromUnixTimeSeconds(1_900_000_000)
        };

        var signed = LicenseRenewalRequest.Sign(request);

        Assert.Equal(16, signed.Checksum.Length);
        Assert.True(signed.VerifyChecksum());
        Assert.Equal(signed.Checksum, LicenseRenewalRequest.ComputeChecksum(signed));

        // 机器码大小写/分隔符归一化后校验码不变。
        Assert.Equal(signed.Checksum, LicenseRenewalRequest.ComputeChecksum(signed with { MachineId = "NEWPC 12345", PreviousMachineId = "OLDPC 12345" }));

        // 任一关键字段被改动都会让校验码失效。
        Assert.False((signed with { MachineId = "OTHERPC-99999" }).VerifyChecksum());
        Assert.False((signed with { PreviousMachineId = "OTHERPC-99999" }).VerifyChecksum());
        Assert.False((signed with { Purpose = LicenseRenewalPurpose.Renewal }).VerifyChecksum());
        Assert.False((signed with { Note = "改过的备注" }).VerifyChecksum());
        Assert.False((signed with { CurrentExpiresAt = DateTimeOffset.FromUnixTimeSeconds(2_000_000_001) }).VerifyChecksum());
    }

    [Fact]
    public void RenewalRequest_TextContainsKeyFieldsAndPurposeLabel()
    {
        var signed = LicenseRenewalRequest.Sign(new LicenseRenewalRequest
        {
            RequestId = "LR-ABCD",
            Purpose = LicenseRenewalPurpose.RecoveryDrill,
            SiteName = "演练站",
            MachineId = "MACHINE-1",
            PreviousMachineId = "OLDMACHINE-0",
            LicenseId = "SC-TEST",
            Customer = "测试客户",
            CurrentExpiresAt = DateTimeOffset.FromUnixTimeSeconds(2_000_000_000),
            Note = "季度演练",
            RequestedAt = DateTimeOffset.FromUnixTimeSeconds(1_900_000_000)
        });

        var text = signed.Text;

        Assert.Contains("LR-ABCD", text);
        Assert.Contains("恢复演练", text);
        Assert.Contains("演练站", text);
        Assert.Contains("MACHINE-1", text);
        Assert.Contains("OLDMACHINE-0", text);
        Assert.Contains("季度演练", text);
        Assert.Contains(signed.Checksum, text);
        Assert.DoesNotContain("PRIVATE KEY", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PurposeText_DistinguishesAllPurposes()
    {
        Assert.Equal("续期", LicenseRenewalRequest.PurposeText(LicenseRenewalPurpose.Renewal));
        Assert.Equal("换机（工控机更换）", LicenseRenewalRequest.PurposeText(LicenseRenewalPurpose.MachineReplacement));
        Assert.Equal("恢复演练", LicenseRenewalRequest.PurposeText(LicenseRenewalPurpose.RecoveryDrill));
    }
}