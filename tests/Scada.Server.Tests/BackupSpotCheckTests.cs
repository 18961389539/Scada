using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Options;
using Scada.Core.Security;
using Scada.Data;
using Scada.Data.Infrastructure;
using Scada.Engine.History;
using Scada.Engine.Maintenance;
using Scada.Server.Reports;
using HistoryValue = Scada.Core.Models.HistoryValue;

namespace Scada.Server.Tests;

// 评审项 42：备份后抽查一张历史趋势、一份签批报告、一条完整 SN 链路，并记录恢复耗时/数据时间点/剩余部署配置。
public sealed class BackupSpotCheckTests
{
    private static readonly long BaseTs = new DateTimeOffset(2026, 10, 24, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();

    [Fact]
    public async Task DrillSpotChecksHistorySignedReportSnChainAndRecoveryState()
    {
        using var rig = new BackupServiceTests.Rig();
        await rig.PrepareAsync();
        var jobId = await SeedConfigAsync(rig);
        await SeedRuntimeAsync(rig, jobId, includeTriggeredScan: true);
        var history = new HistoryStore(new HistoryDbFactory(Options.Create(new ScadaSettings { HistoryRoot = rig.Settings.HistoryRoot })));
        await history.WriteRawAsync([new HistoryValue(1, BaseTs, 12.5, TagQuality.Good)], default);

        var summary = await rig.Backups.CreateAsync(default);
        var drill = await rig.Backups.DrillAsync(summary.FileName, default);

        Assert.True(drill.Ok, string.Join("；", drill.Problems));
        var spot = Assert.IsType<BackupSpotChecks>(drill.SpotChecks);
        var historyCheck = Assert.IsType<HistorySpotCheck>(spot.History);
        Assert.True(historyCheck.Ok);
        Assert.Equal(1, historyCheck.TagId);
        Assert.True(historyCheck.Points >= 1);

        var report = Assert.IsType<ReportSpotCheck>(spot.Report);
        Assert.True(report.Ok, report.Detail);
        Assert.Equal("approved", report.Status);
        Assert.Equal(2, report.Approvals);
        Assert.True(report.FileHashOk && report.SignatureOk && report.ApprovalsOk);

        var trace = Assert.IsType<TraceabilitySpotCheck>(spot.Traceability);
        Assert.True(trace.Ok, trace.Detail);
        Assert.Equal("SN-0001", trace.Sn);
        Assert.Equal(2, trace.ScanEvents);
        Assert.True(trace.AttemptOk && trace.RecordOk && trace.JobInConfig && trace.ScanOk);

        var recovery = Assert.IsType<RecoveryVerificationCheck>(spot.Recovery);
        Assert.True(recovery.Ok, recovery.Detail);
        Assert.Equal(1, recovery.Screens);
        Assert.Equal(1, recovery.PublishedScreens);
        Assert.Equal(1, recovery.Layouts);
        Assert.Equal(1, recovery.PublishedLayouts);
        Assert.Equal(1, recovery.Users);
        Assert.Equal(1, recovery.Roles);
        Assert.Equal(1, recovery.RoleAssignments);
        var alarm = Assert.IsType<AlarmSpotCheck>(spot.Alarm);
        Assert.True(alarm.Ok, alarm.Detail);
        Assert.True(alarm.Rules >= 1);
        Assert.True(alarm.Events >= 1);
        Assert.True(alarm.RuleLinkOk && alarm.TimeOk);
        Assert.False(string.IsNullOrWhiteSpace(alarm.LatestMessage));

        Assert.Equal(BaseTs + 5400, drill.DataThroughTs);
        Assert.NotNull(drill.DeploymentRemaining);
        Assert.Contains(drill.DeploymentRemaining!, x => x.Contains("站点配置文件"));
        Assert.Contains(drill.DeploymentRemaining!, x => x.Contains("许可"));

        var restored = Path.Combine(rig.Root, "restored-acceptance");
        var restore = await rig.Backups.RestoreAsync(summary.FileName, restored, default);
        Assert.True(restore.DurationMs >= 0);
        Assert.Equal(BaseTs + 5400, restore.DataThroughTs);
        Assert.NotNull(restore.DeploymentRemaining);
        Assert.Contains(restore.DeploymentRemaining!, x => x.Contains("站点恢复清单"));
    }

    [Fact]
    public async Task DrillFailsWhenTraceabilityChainIsMissingTriggeredScanEvent()
    {
        using var rig = new BackupServiceTests.Rig();
        await rig.PrepareAsync();
        var jobId = await SeedConfigAsync(rig);
        await SeedRuntimeAsync(rig, jobId, includeTriggeredScan: false);

        var summary = await rig.Backups.CreateAsync(default);
        var drill = await rig.Backups.DrillAsync(summary.FileName, default);

        Assert.False(drill.Ok);
        Assert.Contains(drill.Problems, x => x.Contains("SN 链路抽查失败") && x.Contains("缺少触发采集的扫码流水"));
        Assert.DoesNotContain(drill.Problems, x => x.Contains("签批报告抽查失败"));
        Assert.True(drill.SpotChecks!.Traceability is { Ok: false, ScanOk: false, JobInConfig: true });
        Assert.Null(drill.SpotChecks.History);
    }

    [Fact]
    public async Task DrillFailsWhenSignedReportSignatureIsInvalid()
    {
        using var rig = new BackupServiceTests.Rig();
        await rig.PrepareAsync();
        var jobId = await SeedConfigAsync(rig);
        await SeedRuntimeAsync(rig, jobId, includeTriggeredScan: true, corruptReportSignature: true);

        var summary = await rig.Backups.CreateAsync(default);
        var drill = await rig.Backups.DrillAsync(summary.FileName, default);

        Assert.False(drill.Ok);
        Assert.Contains(drill.Problems, x => x.Contains("签批报告抽查失败") && x.Contains("签名无效"));
        Assert.True(drill.SpotChecks!.Report is { Ok: false, SignatureOk: false, FileHashOk: true });
    }

    [Fact]
    public async Task DrillFailsWhenAlarmEventReferencesMissingRule()
    {
        using var rig = new BackupServiceTests.Rig();
        await rig.PrepareAsync();
        var jobId = await SeedConfigAsync(rig);
        await SeedRuntimeAsync(rig, jobId, includeTriggeredScan: true, alarmRuleId: 999);

        var summary = await rig.Backups.CreateAsync(default);
        var drill = await rig.Backups.DrillAsync(summary.FileName, default);

        Assert.False(drill.Ok);
        Assert.Contains(drill.Problems, x => x.Contains("报警抽查失败") && x.Contains("规则 #999"));
        Assert.True(drill.SpotChecks!.Alarm is { Ok: false, RuleLinkOk: false });
    }

    private static async Task<int> SeedConfigAsync(BackupServiceTests.Rig rig)
    {
        var options = new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite($"Data Source={rig.ConfigPath};Pooling=False").Options;
        await using var db = new ConfigDbContext(options);
        var user = new User { UserName = "admin", PasswordHash = "x", DisplayName = "管理员" };
        db.Users.Add(user);
        db.ProcessScreens.Add(new ProcessScreen { Name = "主画面", PublishedName = "主画面", PublishedJson = "{}", PublishedRevision = 1 });
        db.HmiLayouts.Add(new HmiLayout { Name = "默认布局", PublishedName = "默认布局", PublishedJson = "{}", PublishedRevision = 1 });
        var role = new AccessRole { Name = "操作员", Permissions = Permission.View };
        db.AccessRoles.Add(role);
        var job = new TraceabilityJob { Name = "总装追溯", Enabled = true, TriggerTagId = 1, SnSource = TraceabilitySnSource.WebScan };
        db.TraceabilityJobs.Add(job);
        await db.SaveChangesAsync();
        db.UserRoleAssignments.Add(new UserRoleAssignment { UserId = user.Id, RoleId = role.Id });
        await db.SaveChangesAsync();
        return job.Id;
    }

    private static async Task SeedRuntimeAsync(BackupServiceTests.Rig rig, int jobId, bool includeTriggeredScan, bool corruptReportSignature = false, int alarmRuleId = 1)
    {
        var runtimePath = Path.Combine(Path.GetDirectoryName(rig.ConfigPath)!, "runtime.db");
        var options = new DbContextOptionsBuilder<RuntimeDbContext>().UseSqlite($"Data Source={runtimePath};Pooling=False").Options;
        await using (var db = new RuntimeDbContext(options)) await db.Database.MigrateAsync();

        var reportsDir = Path.Combine(rig.Root, "reports", "1");
        Directory.CreateDirectory(reportsDir);
        var xlsx = Path.Combine(reportsDir, "run.xlsx");
        var bytes = Encoding.UTF8.GetBytes("xlsx-report-body-" + BaseTs);
        await File.WriteAllBytesAsync(xlsx, bytes);
        var sha = Convert.ToHexString(SHA256.HashData(bytes));
        var signer = new ReportSigner(Options.Create(new ScadaSettings { ConfigDbPath = rig.ConfigPath, ReportSigningEnabled = true }), NullLogger<ReportSigner>.Instance);
        var (signature, thumbprint, subject) = signer.Sign(bytes, DateTimeOffset.UtcNow);

        var cycleId = Guid.NewGuid();
        var recordTs = BaseTs + 5400;
        await using (var db = new RuntimeDbContext(options))
        {
            var run = new ReportRun
            {
                TemplateId = 1, TemplateRevision = 1, TemplateName = "班次报表", AreaId = 1, PeriodKey = "2026-10-24D",
                FromTs = BaseTs - 1000, ToTs = BaseTs, Version = 1, GeneratedTs = BaseTs, DataJson = "{}", TemplateJson = "{}",
                XlsxPath = xlsx, XlsxSha256 = sha, PdfPath = "", PdfSha256 = "",
                XlsxSignature = corruptReportSignature ? Convert.ToBase64String([1, 2, 3]) : signature,
                SignerThumbprint = thumbprint, SignerSubject = subject, SignedTs = BaseTs
            };
            db.ReportRuns.Add(run);
            await db.SaveChangesAsync();

            var review = new ReportApproval
            {
                RunId = run.Id, Step = "review", Decision = "approved", UserId = 1, UserName = "admin", DisplayName = "管理员", Reason = "核对无误", Ts = BaseTs + 10
            };
            review.ManifestJson = ReportApprovalManifest.Build(review, run);
            (review.Signature, review.SignerThumbprint, _) = signer.Sign(Encoding.UTF8.GetBytes(review.ManifestJson), DateTimeOffset.FromUnixTimeMilliseconds(review.Ts));
            var approve = new ReportApproval
            {
                RunId = run.Id, Step = "approve", Decision = "approved", UserId = 2, UserName = "boss", DisplayName = "班长", Reason = "批准", Ts = BaseTs + 20
            };
            approve.ManifestJson = ReportApprovalManifest.Build(approve, run);
            (approve.Signature, approve.SignerThumbprint, _) = signer.Sign(Encoding.UTF8.GetBytes(approve.ManifestJson), DateTimeOffset.FromUnixTimeMilliseconds(approve.Ts));
            db.ReportApprovals.AddRange(review, approve);

            db.TraceabilityScanEvents.Add(new TraceabilityScanEvent
            {
                JobId = jobId, JobName = "总装追溯", AreaId = 1, Sn = "SN-0001", Kind = TraceabilityScanEventKind.Received, Ts = BaseTs + 5000
            });
            if (includeTriggeredScan)
                db.TraceabilityScanEvents.Add(new TraceabilityScanEvent
                {
                    JobId = jobId, JobName = "总装追溯", AreaId = 1, Sn = "SN-0001", Kind = TraceabilityScanEventKind.Triggered, Ts = BaseTs + 5100
                });
            db.TraceabilityAttempts.Add(new TraceabilityAttempt
            {
                Id = cycleId, JobId = jobId, JobName = "总装追溯", AreaId = 1, DeviceId = 1, Sn = "SN-0001",
                StartedTs = BaseTs + 5100, ClosedTs = BaseTs + 5500, Reply = 2, Acknowledged = true, FailureKind = TraceabilityFailureKind.None
            });
            db.TraceabilityRecords.Add(new TraceabilityRecord
            {
                CycleId = cycleId, JobId = jobId, AreaId = 1, JobName = "总装追溯", Sn = "SN-0001", Ts = recordTs, SampledTs = BaseTs + 5300,
                ValuesJson = "[{\"name\":\"扭矩\",\"tagId\":1,\"value\":12.5}]", Outcome = TraceabilityOutcome.Passed, Acknowledged = true,
                Simulated = false, JobRevision = 1, SnSource = TraceabilitySnSource.WebScan
            });
            db.AlarmEvents.Add(new AlarmEvent
            {
                TagId = 1, RuleId = alarmRuleId, Level = AlarmLevel.Warning, Category = AlarmCategory.Process,
                StartTs = BaseTs + 5200, EndTs = BaseTs + 5300, Message = "高温", AckUser = "admin", AckTs = BaseTs + 5250
            });
            await db.SaveChangesAsync();
        }
    }
}
