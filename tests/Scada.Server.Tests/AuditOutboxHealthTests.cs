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
    public void TruncatesLongErrorsSoTheWarningStaysReadable()
    {
        var state = new AuditOutboxHealthState();
        state.RecordFailure(1_000, new string('x', 1_000));
        state.RecordFailure(2_000, new string('x', 1_000));

        var warning = Assert.Single(new AuditOutboxHealth(state).HealthWarnings());
        Assert.True(warning.Message.Length < 500, $"告警文案过长：{warning.Message.Length} 字符");
    }
}
