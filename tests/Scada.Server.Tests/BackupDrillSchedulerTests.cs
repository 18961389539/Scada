using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Options;
using Scada.Data;
using Scada.Engine.Maintenance;

namespace Scada.Server.Tests;

// 第 16 项：定期备份完整性校验、月度隔离环境恢复、离线副本、加密密钥恢复、RPO/RTO 统计与失败自动问题单。
public sealed class BackupDrillSchedulerTests
{
    private sealed class MutableClock(DateTimeOffset now)
    {
        public DateTimeOffset Now { get; set; } = now;
    }

    private static async Task AddUserAsync(BackupServiceTests.Rig rig)
    {
        await using var db = new ConfigDbContext(new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite($"Data Source={rig.ConfigPath};Pooling=False").Options);
        db.Users.Add(new User { UserName = "admin", PasswordHash = "x", DisplayName = "管理员" });
        await db.SaveChangesAsync();
    }

    private static BackupDrillScheduler Scheduler(BackupServiceTests.Rig rig, MutableClock clock) =>
        new(rig.Backups, Options.Create(rig.Settings), NullLogger<BackupDrillScheduler>.Instance, null, () => clock.Now);

    [Fact]
    public async Task WeeklyVerifyChecksLocalAndOfflineCopiesAndIsDueAgainAfterInterval()
    {
        using var rig = new BackupServiceTests.Rig();
        var offline = Path.Combine(rig.Root, "offline");
        await rig.PrepareAsync(s =>
        {
            s.BackupPassword = "test-key-weekly";
            s.BackupDrillEnabled = false;
            s.BackupVerifyIntervalDays = 7;
            s.BackupIsolatedRestoreIntervalDays = 0;
            s.BackupOfflineRoot = offline;
        });
        var summary = await rig.Backups.CreateAsync(default);
        var stored = await BackupOfflineArchive.StoreAsync(rig.Settings, summary, default);
        Assert.True(stored.Ok, stored.Error);
        Assert.True(File.Exists(stored.OfflinePath));
        Assert.True(File.Exists(stored.OfflinePath + ".sha256"));
        Assert.True(File.Exists(Path.Combine(offline, BackupOfflineArchive.IndexFileName)));

        var clock = new MutableClock(DateTimeOffset.UtcNow);
        var scheduler = Scheduler(rig, clock);
        var run = Assert.Single(await scheduler.RunScheduledAsync(default));
        Assert.Equal(BackupDrillKinds.Verify, run.Kind);
        Assert.True(run.Ok, string.Join("；", run.Problems));
        Assert.True(run.Verification!.Valid);
        Assert.True(run.OfflineVerification!.Ok, string.Join("；", run.OfflineVerification.Problems));
        Assert.True(run.KeyCheck!.Ok, run.KeyCheck.Detail);
        Assert.True(run.KeyCheck.CurrentKeyWorks);
        Assert.True(File.Exists(run.ReportPath));
        Assert.Null(run.RpoSeconds);
        Assert.Null(run.RtoSeconds);
        Assert.Empty(await scheduler.RunScheduledAsync(default));

        clock.Now = clock.Now.AddDays(8);
        var second = Assert.Single(await scheduler.RunScheduledAsync(default));
        Assert.True(second.Ok, string.Join("；", second.Problems));

        // 篡改离线副本：本地备份本身有效，但周校验必须发现离线副本哈希不符并生成问题单。
        var sealedFile = Directory.GetFiles(Path.Combine(offline, BackupOfflineArchive.SealedDirectoryName), "full_*").Single(f => !f.EndsWith(".sha256", StringComparison.Ordinal));
        File.SetAttributes(sealedFile, FileAttributes.Normal);
        await File.AppendAllTextAsync(sealedFile, "tampered");
        clock.Now = clock.Now.AddDays(8);
        var third = Assert.Single(await scheduler.RunScheduledAsync(default));
        Assert.False(third.Ok);
        Assert.True(third.Verification!.Valid);
        Assert.False(third.OfflineVerification!.Ok);
        Assert.Contains(third.OfflineVerification.Problems, p => p.Contains("SHA-256") || p.Contains("哈希"));
        Assert.NotNull(third.TicketId);
        var ticket = Assert.Single(scheduler.Tickets());
        Assert.Equal(third.TicketId, ticket.Id);
        Assert.Equal(BackupIssueTicketStatuses.Open, ticket.Status);
        Assert.Contains(ticket.RecoveryPath, p => p.Contains("keycheck"));
        Assert.Contains(scheduler.Warnings(), w => w.Code == "backup_issue_tickets_open");
        Assert.NotNull(scheduler.AcknowledgeTicket(ticket.Id, "tester"));
        Assert.Empty(scheduler.Status().OpenTickets);
    }

    [Fact]
    public async Task MonthlyIsolatedRestoreRecordsRpoRtoAndIsDueOnlyAfterInterval()
    {
        using var rig = new BackupServiceTests.Rig();
        await rig.PrepareAsync(s =>
        {
            s.BackupPassword = "test-key-monthly";
            s.BackupDrillEnabled = false;
            s.BackupVerifyIntervalDays = 0;
            s.BackupIsolatedRestoreIntervalDays = 30;
        });
        await AddUserAsync(rig);
        await rig.Backups.CreateAsync(default);
        var clock = new MutableClock(DateTimeOffset.UtcNow);
        var scheduler = Scheduler(rig, clock);

        var run = Assert.Single(await scheduler.RunScheduledAsync(default));
        Assert.Equal(BackupDrillKinds.IsolatedRestore, run.Kind);
        Assert.True(run.Ok, string.Join("；", run.Problems));
        Assert.NotNull(run.Drill);
        Assert.True(run.Drill!.Ok);
        Assert.NotNull(run.Drill.SpotChecks);
        Assert.NotNull(run.RpoSeconds);
        Assert.True(run.RpoSeconds >= 0);
        Assert.NotNull(run.RtoSeconds);
        Assert.True(run.RtoSeconds >= 0);
        Assert.True(File.Exists(run.ReportPath));
        var stats = scheduler.RpoRtoSummary();
        Assert.Equal(1, stats.SampleCount);
        Assert.Equal(run.RpoSeconds, stats.RpoSecondsLast);
        Assert.Equal(run.RtoSeconds, stats.RtoSecondsLast);
        Assert.True(stats.LastWithinTargets);
        Assert.Empty(await scheduler.RunScheduledAsync(default));

        clock.Now = clock.Now.AddDays(31);
        var second = Assert.Single(await scheduler.RunScheduledAsync(default));
        Assert.True(second.Ok, string.Join("；", second.Problems));
        Assert.Equal(2, scheduler.RpoRtoSummary().SampleCount);
    }

    [Fact]
    public async Task WrongKeyVerifyCreatesTicketAndPreviousKeyRecoveryPasses()
    {
        using var rig = new BackupServiceTests.Rig();
        await rig.PrepareAsync(s =>
        {
            s.BackupPassword = "old-key";
            s.BackupDrillEnabled = false;
            s.BackupVerifyIntervalDays = 7;
            s.BackupIsolatedRestoreIntervalDays = 0;
        });
        var summary = await rig.Backups.CreateAsync(default);
        rig.Settings.BackupPassword = "wrong-key";
        rig.Settings.BackupPasswordPrevious = null;
        var clock = new MutableClock(DateTimeOffset.UtcNow);
        var scheduler = Scheduler(rig, clock);

        var failed = Assert.Single(await scheduler.RunScheduledAsync(default));
        Assert.False(failed.Ok);
        Assert.NotNull(failed.KeyCheck);
        Assert.False(failed.KeyCheck!.Ok);
        Assert.Contains("无法打开", failed.KeyCheck.Detail);
        Assert.NotNull(failed.TicketId);
        var ticket = Assert.Single(scheduler.Tickets());
        Assert.Equal(failed.TicketId, ticket.Id);
        Assert.Contains(ticket.Problems, p => p.Contains("校验") || p.Contains("口令"));
        Assert.Contains(ticket.RecoveryPath, p => p.Contains("backup-recovery.md") && p.Contains("keycheck"));
        Assert.Contains(scheduler.Warnings(), w => w.Code == "backup_issue_tickets_open");
        Assert.NotNull(scheduler.AcknowledgeTicket(ticket.Id, "tester"));
        Assert.Empty(scheduler.Status().OpenTickets);

        // 密钥恢复：设置新口令 + 旧口令（BackupPasswordPrevious），旧加密包可用旧口令恢复验证。
        rig.Settings.BackupPassword = "new-key";
        rig.Settings.BackupPasswordPrevious = "old-key";
        var keyCheck = await BackupKeyRecovery.CheckAsync(summary.Path, "new-key", "old-key", default);
        Assert.True(keyCheck.Ok);
        Assert.False(keyCheck.CurrentKeyWorks);
        Assert.True(keyCheck.PreviousKeyWorks);
        Assert.Contains("仅旧口令", keyCheck.Detail);
        var recovered = await scheduler.RunVerifyAsync("manual", default);
        Assert.True(recovered.Ok, string.Join("；", recovered.Problems));
        Assert.True(recovered.KeyCheck!.PreviousKeyWorks);
        Assert.Null(recovered.TicketId);
    }

    [Fact]
    public async Task BackupPipelineStoresOfflineCopyAndCreatesTicketWhenTargetFails()
    {
        using var rig = new BackupServiceTests.Rig();
        var offline = Path.Combine(rig.Root, "offline");
        await rig.PrepareAsync(s =>
        {
            s.BackupPassword = "test-key-pipeline";
            s.BackupOfflineRoot = offline;
        });
        await AddUserAsync(rig);
        var scheduler = new BackupScheduler(rig.Backups, Options.Create(rig.Settings), NullLogger<BackupScheduler>.Instance);
        var run = await scheduler.RunAsync("manual", default);
        Assert.True(run.Ok, run.Error);
        Assert.NotNull(run.OfflineCopy);
        Assert.True(run.OfflineCopy!.Ok, run.OfflineCopy.Error);
        Assert.True(File.Exists(Path.Combine(offline, BackupOfflineArchive.SealedDirectoryName, run.FileName!)));
        Assert.True(BackupOfflineArchive.Latest(rig.Settings)!.Ok);

        var blocked = Path.Combine(rig.Root, "blocked-target");
        await File.WriteAllTextAsync(blocked, "file");
        rig.Settings.BackupTargets = [new BackupTargetOptions { Name = "坏目标", Type = "Directory", Path = Path.Combine(blocked, "sub") }];
        var failed = await scheduler.RunAsync("manual", default);
        Assert.False(failed.Ok);
        Assert.NotNull(failed.TicketId);
        Assert.Contains(scheduler.Tickets(), t => t.Id == failed.TicketId && t.Status == BackupIssueTicketStatuses.Open);
        Assert.Contains(scheduler.Warnings(), w => w.Code == "backup_issue_ticket_open");
    }
}
