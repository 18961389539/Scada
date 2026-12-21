using Scada.Data.Auditing;
using Scada.Server.Health;

namespace Scada.Server.Tests;

/// <summary>
/// 发件箱投递失败的可见性：单次抖动不报，连续两轮投不出去才出现在 /health，
/// 投递恢复后告警立即消失（健康快照的缓存键包含告警集合，不会被旧缓存挡住）。
/// </summary>
public sealed class AuditOutboxHealthTests
{
    [Fact]
    public void WarnsOnlyAfterTwoConsecutiveFailuresAndClearsOnSuccess()
    {
        var state = new AuditOutboxHealthState();
        var health = new AuditOutboxHealth(state);
        Assert.Empty(health.HealthWarnings());

        state.RecordFailure(1_000, "database is locked");
        // 单次失败多是瞬时锁竞争，后台下一轮就会补上：此时不该刷告警。
        Assert.Empty(health.HealthWarnings());

        state.RecordFailure(2_000, "database is locked");
        var warning = Assert.Single(health.HealthWarnings());
        Assert.Equal("audit_outbox_failed", warning.Code);
        Assert.Contains("连续失败 2 次", warning.Message);
        Assert.Contains("database is locked", warning.Message);
        // 一次都没成功过：告警要说清“启动以来尚未成功”，而不是编一个时间。
        Assert.Contains("尚未成功投递", warning.Message);

        state.RecordSuccess(3_000);
        Assert.Empty(health.HealthWarnings());
        Assert.Equal(0, state.Snapshot().ConsecutiveFailures);
    }

    [Fact]
    public void WarningCarriesHowLongAuditHasBeenStale()
    {
        var state = new AuditOutboxHealthState();
        state.RecordSuccess(Scada.Core.Models.ScadaTime.NowMs() - 5 * 60_000);
        state.RecordFailure(Scada.Core.Models.ScadaTime.NowMs(), "database is locked");
        state.RecordFailure(Scada.Core.Models.ScadaTime.NowMs(), "database is locked");

        var warning = Assert.Single(new AuditOutboxHealth(state).HealthWarnings());
        Assert.Contains("分钟前", warning.Message);
    }

    [Fact]
    public void WarningCarriesOldestPendingBacklogAgeAndCount()
    {
        var now = Scada.Core.Models.ScadaTime.NowMs();
        var state = new AuditOutboxHealthState();
        state.RecordBacklog(now - 12 * 60_000, 7);
        state.RecordFailure(now, "database is locked");
        state.RecordFailure(now, "database is locked");

        var warning = Assert.Single(new AuditOutboxHealth(state).HealthWarnings());
        Assert.Contains("积压 7 条", warning.Message);
        Assert.Contains("最老一条写入于 12 分钟前", warning.Message);

        state.RecordBacklog(0, 0);
        var cleared = state.Snapshot();
        Assert.Equal(0, cleared.PendingCount);
        Assert.Equal(0, cleared.OldestPendingTs);
    }

    [Fact]
    public void WarnsWhileUnresolvedCorruptRecordsRemainInQuarantine()
    {
        var now = Scada.Core.Models.ScadaTime.NowMs();
        var state = new AuditOutboxHealthState();
        var health = new AuditOutboxHealth(state);
        state.RecordSuccess(now);
        Assert.Empty(health.HealthWarnings());

        state.RecordDeadLetters(3, now - 7 * 60_000);
        var warning = Assert.Single(health.HealthWarnings());
        Assert.Equal(AuditOutboxHealth.DeadLetterWarningCode, warning.Code);
        Assert.Contains("3 条", warning.Message);
        Assert.Contains("隔离区", warning.Message);
        Assert.Contains("7 分钟前", warning.Message);

        // 投递恢复正常、连续失败清零后，隔离区里的损坏记录仍未处理，告警不能随之消失。
        state.RecordSuccess(now + 1_000);
        Assert.Single(health.HealthWarnings());

        state.RecordDeadLetters(0, 0);
        Assert.Empty(health.HealthWarnings());
        Assert.Equal(0, state.Snapshot().DeadLetterCount);
        Assert.Equal(0, state.Snapshot().OldestDeadLetterTs);
    }

    [Fact]
    public void DeliveryFailureAndUnresolvedDeadLettersAreReportedSeparately()
    {
        var now = Scada.Core.Models.ScadaTime.NowMs();
        var state = new AuditOutboxHealthState();
        state.RecordFailure(now, "database is locked");
        state.RecordFailure(now, "database is locked");
        state.RecordDeadLetters(1, now);

        var warnings = new AuditOutboxHealth(state).HealthWarnings().ToArray();
        Assert.Equal(2, warnings.Length);
        Assert.Contains(warnings, x => x.Code == AuditOutboxHealth.FailedWarningCode);
        Assert.Contains(warnings, x => x.Code == AuditOutboxHealth.DeadLetterWarningCode);
    }

    [Fact]
    public void TruncatesLongErrorsSoTheWarningStaysReadable()
    {
        var state = new AuditOutboxHealthState();
        state.RecordFailure(1_000, new string('x', 1_000));
        state.RecordFailure(2_000, new string('x', 1_000));

        var warning = Assert.Single(new AuditOutboxHealth(state).HealthWarnings());
        Assert.True(warning.Message.Length < 500, $"告警文案过长：{warning.Message.Length} 字符");
    }
}
