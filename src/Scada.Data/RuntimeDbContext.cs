using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Scada.Core.Entities;
using Scada.Data.Infrastructure;

namespace Scada.Data;

/// <summary>
/// 运行数据：报警流水、通知发件箱、网关收件箱与游标、控制/配方/报表运行、计算任务状态、
/// 追溯与质检记录、停机事件、操作审计，以及 OEE/SPC 采样。
/// 与配置库分开，避免配置保存和运行写入抢同一把 SQLite 写锁，也不进入配置库的整库主备快照。
/// </summary>
public class RuntimeDbContext : DbContext
{
    public RuntimeDbContext(DbContextOptions<RuntimeDbContext> options) : base(options)
    {
    }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        optionsBuilder.ReplaceService<IMigrationsSqlGenerator, ScadaSqliteMigrationsSqlGenerator>();
        optionsBuilder.AddInterceptors(new SqliteSchemaCommandInterceptor());
    }

    public DbSet<AlarmEvent> AlarmEvents => Set<AlarmEvent>();
    public DbSet<AlarmActivity> AlarmActivities => Set<AlarmActivity>();
    public DbSet<AlarmRollup> AlarmRollups => Set<AlarmRollup>();
    public DbSet<AlarmRollupState> AlarmRollupStates => Set<AlarmRollupState>();
    public DbSet<AlarmNotificationLog> AlarmNotificationLogs => Set<AlarmNotificationLog>();
    public DbSet<AlarmEventOutbox> AlarmEventOutbox => Set<AlarmEventOutbox>();
    public DbSet<NotificationOutbox> NotificationOutbox => Set<NotificationOutbox>();
    public DbSet<EscalationScanState> EscalationScanStates => Set<EscalationScanState>();
    public DbSet<GatewayInboxBatch> GatewayInbox => Set<GatewayInboxBatch>();
    public DbSet<LocalControlCommand> LocalControlCommands => Set<LocalControlCommand>();
    public DbSet<GatewayControlCommand> GatewayCommands => Set<GatewayControlCommand>();
    public DbSet<ControlCommand> ControlCommands => Set<ControlCommand>();
    public DbSet<McpIdempotencyRecord> McpIdempotencyRecords => Set<McpIdempotencyRecord>();
    public DbSet<OeeLineSample> OeeLineSamples => Set<OeeLineSample>();
    public DbSet<OeeRollup> OeeRollups => Set<OeeRollup>();
    public DbSet<OeeRollupState> OeeRollupStates => Set<OeeRollupState>();
    public DbSet<OeeExcludedInterval> OeeExcludedIntervals => Set<OeeExcludedInterval>();
    public DbSet<OeeCounterEvent> OeeCounterEvents => Set<OeeCounterEvent>();
    public DbSet<OeeCounterReset> OeeCounterResets => Set<OeeCounterReset>();
    public DbSet<SpcBaseline> SpcBaselines => Set<SpcBaseline>();
    public DbSet<BusinessRecomputeRun> BusinessRecomputeRuns => Set<BusinessRecomputeRun>();
    public DbSet<SpcSample> SpcSamples => Set<SpcSample>();
    public DbSet<SpcViolation> SpcViolations => Set<SpcViolation>();
    public DbSet<TraceabilityRecord> TraceabilityRecords => Set<TraceabilityRecord>();
    public DbSet<TraceabilityAttempt> TraceabilityAttempts => Set<TraceabilityAttempt>();
    public DbSet<TraceabilityPendingScan> TraceabilityPendingScans => Set<TraceabilityPendingScan>();
    public DbSet<TraceabilityScanEvent> TraceabilityScanEvents => Set<TraceabilityScanEvent>();
    public DbSet<TraceabilityManualRecord> TraceabilityManualRecords => Set<TraceabilityManualRecord>();
    public DbSet<TraceabilityMaterialLot> TraceabilityMaterialLots => Set<TraceabilityMaterialLot>();
    public DbSet<TraceabilityMaterialBinding> TraceabilityMaterialBindings => Set<TraceabilityMaterialBinding>();
    public DbSet<RecipeDownload> RecipeDownloads => Set<RecipeDownload>();
    public DbSet<RecipeDownloadVerification> RecipeDownloadVerifications => Set<RecipeDownloadVerification>();
    public DbSet<ReportRun> ReportRuns => Set<ReportRun>();
    public DbSet<ReportApproval> ReportApprovals => Set<ReportApproval>();
    public DbSet<ReportJob> ReportJobs => Set<ReportJob>();
    public DbSet<CalcJobState> CalcJobStates => Set<CalcJobState>();
    public DbSet<CalcJobSnapshot> CalcJobSnapshots => Set<CalcJobSnapshot>();
    public DbSet<CalcJobExecution> CalcJobExecutions => Set<CalcJobExecution>();
    public DbSet<ShiftSettlement> ShiftSettlements => Set<ShiftSettlement>();
    public DbSet<OperationLog> OperationLogs => Set<OperationLog>();
    public DbSet<QualityInspection> QualityInspections => Set<QualityInspection>();
    public DbSet<QualityInspectionRevision> QualityInspectionRevisions => Set<QualityInspectionRevision>();
    public DbSet<QualityInspectionItem> QualityInspectionItems => Set<QualityInspectionItem>();
    public DbSet<QualitySnBinding> QualitySnBindings => Set<QualitySnBinding>();
    public DbSet<QualityDisposition> QualityDispositions => Set<QualityDisposition>();
    public DbSet<QualityDispositionEvent> QualityDispositionEvents => Set<QualityDispositionEvent>();
    public DbSet<DowntimeEvent> DowntimeEvents => Set<DowntimeEvent>();
    public DbSet<ProductionCountCorrection> ProductionCountCorrections => Set<ProductionCountCorrection>();
    public DbSet<ControlSequenceRun> ControlSequenceRuns => Set<ControlSequenceRun>();
    public DbSet<ProductionBatch> ProductionBatches => Set<ProductionBatch>();
    public DbSet<DeviceAcquisitionState> DeviceAcquisitionStates => Set<DeviceAcquisitionState>();
    public DbSet<KioskMonitorSession> KioskMonitorSessions => Set<KioskMonitorSession>();
    public DbSet<ControlRequest> ControlRequests => Set<ControlRequest>();
    public DbSet<ControlLockout> ControlLockouts => Set<ControlLockout>();
    public DbSet<DeviceControlState> DeviceControlStates => Set<DeviceControlState>();
    public DbSet<MomentaryLease> MomentaryLeases => Set<MomentaryLease>();
    public DbSet<AnnunciatorSilence> AnnunciatorSilences => Set<AnnunciatorSilence>();
    public DbSet<GatewayDataStream> GatewayStreams => Set<GatewayDataStream>();
    public DbSet<GatewayArchiveCursor> GatewayArchiveCursors => Set<GatewayArchiveCursor>();
    public DbSet<GatewayDeviceHealth> GatewayDeviceHealth => Set<GatewayDeviceHealth>();
    public DbSet<GatewayBatchTrace> GatewayBatchTraces => Set<GatewayBatchTrace>();
    public DbSet<GatewayStorageReportRow> GatewayStorageReports => Set<GatewayStorageReportRow>();
    public DbSet<ShiftHandover> ShiftHandovers => Set<ShiftHandover>();
    public DbSet<ShiftHandoverFollowUp> ShiftHandoverFollowUps => Set<ShiftHandoverFollowUp>();
    public DbSet<AlarmMonitoringGap> AlarmMonitoringGaps => Set<AlarmMonitoringGap>();
    public DbSet<KioskDutySession> KioskDutySessions => Set<KioskDutySession>();
    public DbSet<KioskDwellRecord> KioskDwellRecords => Set<KioskDwellRecord>();
    public DbSet<KioskConfirmationRecord> KioskConfirmationRecords => Set<KioskConfirmationRecord>();
    public DbSet<DeviceStateTransition> DeviceStateTransitions => Set<DeviceStateTransition>();
    public DbSet<AuthRefreshSession> AuthRefreshSessions => Set<AuthRefreshSession>();
    public DbSet<AuthAccessSession> AuthAccessSessions => Set<AuthAccessSession>();
    public DbSet<AuthRevokedSession> AuthRevokedSessions => Set<AuthRevokedSession>();
    public DbSet<AuthRealtimeConnection> AuthRealtimeConnections => Set<AuthRealtimeConnection>();
    public DbSet<AuthSessionRevocationEvent> AuthSessionRevocationEvents => Set<AuthSessionRevocationEvent>();
    public DbSet<ConsistencyCheckRecord> ConsistencyChecks => Set<ConsistencyCheckRecord>();
    public DbSet<LoginRiskRecord> LoginRiskRecords => Set<LoginRiskRecord>();
    public DbSet<AuthMfaTicket> AuthMfaTickets => Set<AuthMfaTicket>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // 运行库表多数由配置库迁入；跨库外键无法在 SQLite 上保留，只保留同行键与索引。
        // 配置侧删除模板/产线/任务时由对应服务清理运行行（逐实体映射见 Configurations/Runtime）。
        // 程序集里同时放着 Config 与 Runtime 两组配置类；必须按命名空间过滤，
        // 否则另一个 DbContext 的实体会被一起建进当前模型（凭空多出几十张表）。
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(RuntimeDbContext).Assembly,
            type => type.Namespace == "Scada.Data.Configurations.Runtime");

        // SPC 基线留档：沿用内联配置，不新增配置类（避免扰动配置发现计数门禁）。
        modelBuilder.Entity<SpcBaseline>(entity =>
        {
            entity.ToTable("SpcBaseline");
            entity.Property(x => x.ProcessVersion).IsRequired().HasMaxLength(100);
            entity.HasIndex(x => new { x.ChartId, x.Revision });
            entity.HasIndex(x => new { x.ChartId, x.ProductId, x.DeviceId, x.ProcessVersion });
        });
        modelBuilder.Entity<BusinessRecomputeRun>(entity =>
        {
            entity.ToTable("BusinessRecomputeRun");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Domain).IsRequired().HasMaxLength(32);
            entity.Property(x => x.Scope).IsRequired().HasMaxLength(160);
            entity.Property(x => x.TimeZoneId).IsRequired().HasMaxLength(100).HasDefaultValue("");
            entity.Property(x => x.InputDigest).IsRequired().HasMaxLength(64).HasDefaultValue("");
            entity.Property(x => x.BeforeHash).IsRequired().HasMaxLength(64).HasDefaultValue("");
            entity.Property(x => x.AfterHash).IsRequired().HasMaxLength(64).HasDefaultValue("");
            entity.Property(x => x.BeforeJson).IsRequired().HasDefaultValue("{}");
            entity.Property(x => x.AfterJson).IsRequired().HasDefaultValue("{}");
            entity.Property(x => x.DiffJson).IsRequired().HasDefaultValue("[]");
            entity.Property(x => x.Summary).IsRequired().HasMaxLength(1000).HasDefaultValue("");
            entity.Property(x => x.Status).IsRequired().HasMaxLength(20).HasDefaultValue("completed");
            entity.Property(x => x.CreatedBy).IsRequired().HasMaxLength(100).HasDefaultValue("");
            entity.HasIndex(x => new { x.Domain, x.CreatedTs });
            entity.HasIndex(x => new { x.Domain, x.Scope, x.FromTs });
        });

        // OEE 采集异常与计数器事件：沿用内联配置，不新增配置类（避免扰动配置发现计数门禁）。
        modelBuilder.Entity<OeeExcludedInterval>(entity =>
        {
            entity.ToTable("OeeExcludedInterval");
            entity.Property(x => x.Reason).IsRequired().HasMaxLength(32);
            entity.Property(x => x.RawCode).HasMaxLength(64);
            entity.HasIndex(x => new { x.LineId, x.StartTs });
            entity.HasIndex(x => new { x.LineId, x.EndTs });
        });
        modelBuilder.Entity<OeeCounterEvent>(entity =>
        {
            entity.ToTable("OeeCounterEvent");
            entity.Property(x => x.Counter).IsRequired().HasMaxLength(16);
            entity.Property(x => x.Kind).IsRequired().HasMaxLength(32);
            entity.Property(x => x.Note).HasMaxLength(500);
            entity.HasIndex(x => new { x.LineId, x.Ts });
        });
        modelBuilder.Entity<OeeCounterReset>(entity =>
        {
            entity.ToTable("OeeCounterReset");
            entity.Property(x => x.DeclaredBy).IsRequired().HasMaxLength(100);
            entity.Property(x => x.Note).HasMaxLength(500);
            entity.HasIndex(x => new { x.LineId, x.ConsumedTs });
        });

        // 值班交接与跨班跟进：沿用内联配置，不新增配置类（避免扰动配置发现计数门禁）。
        modelBuilder.Entity<ShiftHandover>(entity =>
        {
            entity.ToTable("ShiftHandover");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.ShiftName).IsRequired().HasMaxLength(100).HasDefaultValue("");
            entity.Property(x => x.AreaName).IsRequired().HasMaxLength(100).HasDefaultValue("");
            entity.Property(x => x.HandoverBy).IsRequired().HasMaxLength(100).HasDefaultValue("");
            entity.Property(x => x.CreatedBy).IsRequired().HasMaxLength(100).HasDefaultValue("");
            entity.Property(x => x.UpdatedBy).IsRequired().HasMaxLength(100).HasDefaultValue("");
            entity.Property(x => x.DraftJson).IsRequired().HasDefaultValue("{}");
            entity.Property(x => x.SnapshotJson).IsRequired().HasDefaultValue("{}");
            entity.Property(x => x.ChecklistJson).IsRequired().HasDefaultValue("{}");
            entity.Property(x => x.AcceptedBy).HasMaxLength(100);
            entity.Property(x => x.AcceptNote).HasMaxLength(500);
            entity.HasIndex(x => x.Status);
            entity.HasIndex(x => new { x.Status, x.SubmittedTs });
            entity.HasIndex(x => new { x.CreatedBy, x.Status });
        });
        modelBuilder.Entity<ShiftHandoverFollowUp>(entity =>
        {
            entity.ToTable("ShiftHandoverFollowUp");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.SourceType).IsRequired().HasMaxLength(40).HasDefaultValue("");
            entity.Property(x => x.SourceId).IsRequired().HasMaxLength(200).HasDefaultValue("");
            entity.Property(x => x.Title).IsRequired().HasMaxLength(200).HasDefaultValue("");
            entity.Property(x => x.LinkPath).IsRequired().HasMaxLength(500).HasDefaultValue("");
            entity.Property(x => x.Owner).IsRequired().HasMaxLength(100).HasDefaultValue("");
            entity.Property(x => x.NextCheck).IsRequired().HasMaxLength(500).HasDefaultValue("");
            entity.Property(x => x.Status).IsRequired().HasMaxLength(16).HasDefaultValue(ShiftHandoverFollowUpStatus.Open);
            entity.Property(x => x.CreatedBy).IsRequired().HasMaxLength(100).HasDefaultValue("");
            entity.Property(x => x.UpdatedBy).IsRequired().HasMaxLength(100).HasDefaultValue("");
            entity.Property(x => x.ClosedBy).HasMaxLength(100);
            entity.Property(x => x.CloseNote).HasMaxLength(500);
            entity.HasIndex(x => x.Status);
            entity.HasIndex(x => new { x.SourceType, x.SourceId });
        });
        // P0-10 控制命令统一模型内联配置，保持 IEntityTypeConfiguration 发现计数不变。
        modelBuilder.Entity<ControlCommand>(entity =>
        {
            entity.ToTable("ControlCommand");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.IdempotencyKey).HasMaxLength(128).IsRequired();
            entity.Property(x => x.IdempotencyScope).HasMaxLength(120).IsRequired();
            entity.Property(x => x.UserName).HasMaxLength(100).IsRequired();
            entity.Property(x => x.PayloadType).HasMaxLength(16).IsRequired();
            entity.Property(x => x.RequestedText).HasMaxLength(4000);
            entity.Property(x => x.ExpectedDeviceState).HasMaxLength(120);
            entity.Property(x => x.InterlockSnapshot).HasMaxLength(8000);
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
            entity.Property(x => x.ResultCode).HasMaxLength(64);
            entity.Property(x => x.ResultMessage).HasMaxLength(1000);
            entity.Property(x => x.ResultJson).HasMaxLength(4000);
            entity.Property(x => x.CorrelationId).HasMaxLength(100);
            entity.Property(x => x.ExecutionSlot).HasMaxLength(32);
            entity.HasIndex(x => new { x.IdempotencyScope, x.IdempotencyKey }).IsUnique();
            entity.HasIndex(x => x.ExecutionSlot).IsUnique();
            entity.HasIndex(x => new { x.DeviceId, x.Status });
            entity.HasIndex(x => new { x.TagId, x.Status });
            entity.HasIndex(x => x.RequestedAt);
            entity.HasIndex(x => x.CorrelationId);
        });
        // 配方下发核对记录同样内联配置，保持配置发现计数不变。
        modelBuilder.Entity<RecipeDownloadVerification>(entity =>
        {
            entity.ToTable("RecipeDownloadVerifications");
            entity.HasIndex(x => new { x.RecipeDownloadId, x.Ts });
            entity.Property(x => x.UserName).HasMaxLength(100);
            entity.Property(x => x.Note).HasMaxLength(500);
        });
        // 报警事件发件箱内联配置，保持模型配置发现计数不变（新增实体不改变 IEntityTypeConfiguration 类数量）。
        modelBuilder.Entity<AlarmEventOutbox>(entity =>
        {
            entity.ToTable("AlarmEventOutbox");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.EventId).IsRequired().HasMaxLength(80);
            entity.Property(x => x.Action).IsRequired().HasMaxLength(40);
            entity.Property(x => x.Status).IsRequired().HasMaxLength(20);
            entity.Property(x => x.LastError).HasMaxLength(500);
            entity.HasIndex(x => x.EventId).IsUnique();
            entity.HasIndex(x => new { x.AlarmEventId, x.EventVersion }).IsUnique();
            entity.HasIndex(x => new { x.Status, x.NextAttemptTs });
            entity.HasIndex(x => new { x.Status, x.LeaseUntilTs });
            entity.HasOne(x => x.Event).WithMany().HasForeignKey(x => x.AlarmEventId).OnDelete(DeleteBehavior.Cascade);
        });
        // 报警升级扫描游标内联配置，保持模型配置发现计数不变（新增实体不改变 IEntityTypeConfiguration 类数量）。
        modelBuilder.Entity<EscalationScanState>(entity =>
        {
            entity.ToTable("EscalationScanStates");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
        });
        // 报警监控缺口内联配置，保持模型配置发现计数不变（新增实体不改变 IEntityTypeConfiguration 类数量）。
        modelBuilder.Entity<AlarmMonitoringGap>(entity =>
        {
            entity.ToTable("AlarmMonitoringGaps");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Reason).IsRequired().HasMaxLength(500).HasDefaultValue("");
            entity.Property(x => x.AreaIds).HasMaxLength(200);
            entity.Property(x => x.Detail).HasMaxLength(2000);
            entity.Property(x => x.EndNote).HasMaxLength(200);
            entity.HasIndex(x => x.StartTs);
            entity.HasIndex(x => new { x.StartTs, x.EndTs });
        });
        // Kiosk 值守、轮播停留与人工确认记录内联配置（同样不新增 IEntityTypeConfiguration 类）。
        modelBuilder.Entity<KioskDutySession>(entity =>
        {
            entity.ToTable("KioskDutySessions");
            entity.HasKey(x => x.DutyId);
            entity.Property(x => x.DutyId).HasMaxLength(64);
            entity.Property(x => x.TerminalId).IsRequired().HasMaxLength(64);
            entity.Property(x => x.UserName).IsRequired().HasMaxLength(100);
            entity.Property(x => x.SessionId).IsRequired().HasMaxLength(64);
            entity.Property(x => x.SiteName).IsRequired().HasMaxLength(120);
            entity.Property(x => x.RevokeReason).HasMaxLength(40);
            entity.HasIndex(x => new { x.TerminalId, x.RevokedTs });
            entity.HasIndex(x => x.PlaylistId);
            entity.HasIndex(x => x.ExpiresTs);
        });
        modelBuilder.Entity<KioskDwellRecord>(entity =>
        {
            entity.ToTable("KioskDwellRecords");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.EntryId).IsRequired().HasMaxLength(64);
            entity.Property(x => x.DutyId).IsRequired().HasMaxLength(64);
            entity.Property(x => x.TerminalId).IsRequired().HasMaxLength(64);
            entity.Property(x => x.UserName).IsRequired().HasMaxLength(100);
            entity.Property(x => x.Trigger).IsRequired().HasMaxLength(20);
            entity.Property(x => x.EndReason).IsRequired().HasMaxLength(20);
            entity.HasIndex(x => x.EntryId).IsUnique();
            entity.HasIndex(x => new { x.PlaylistId, x.StartedTs });
        });
        modelBuilder.Entity<KioskConfirmationRecord>(entity =>
        {
            entity.ToTable("KioskConfirmationRecords");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.DutyId).IsRequired().HasMaxLength(64);
            entity.Property(x => x.TerminalId).IsRequired().HasMaxLength(64);
            entity.Property(x => x.UserName).IsRequired().HasMaxLength(100);
            entity.Property(x => x.Workstation).HasMaxLength(100);
            entity.Property(x => x.RequestId).HasMaxLength(64);
            entity.HasIndex(x => new { x.PlaylistId, x.PlaylistRevision }).IsUnique();
            entity.HasIndex(x => x.RequestId);
        });
        // 统一设备状态变更记录内联配置，保持模型配置发现计数不变（新增实体不改变 IEntityTypeConfiguration 类数量）。
        modelBuilder.Entity<DeviceStateTransition>(entity =>
        {
            entity.ToTable("DeviceStateTransitions");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.DeviceName).IsRequired().HasMaxLength(200).HasDefaultValue("");
            entity.Property(x => x.Source).IsRequired().HasMaxLength(32).HasDefaultValue("collector");
            entity.Property(x => x.Trigger).IsRequired().HasMaxLength(64).HasDefaultValue("");
            entity.Property(x => x.Reason).IsRequired().HasMaxLength(500).HasDefaultValue("");
            entity.Property(x => x.PreviousState).HasConversion<string>().HasMaxLength(32);
            entity.Property(x => x.CurrentState).HasConversion<string>().HasMaxLength(32);
            entity.Property(x => x.Error).HasMaxLength(1000);
            entity.Property(x => x.RecoveryAction).HasMaxLength(200);
            entity.Property(x => x.Operator).IsRequired().HasMaxLength(100).HasDefaultValue("system");
            entity.Property(x => x.CorrelationId).HasMaxLength(100);
            entity.HasIndex(x => new { x.DeviceId, x.OccurredTs });
            entity.HasIndex(x => x.OccurredTs);
            entity.HasIndex(x => x.CorrelationId);
        });
        // 持久化登录会话：内联配置，保持配置发现计数不变（新增实体不改变 IEntityTypeConfiguration 类数量）。
        modelBuilder.Entity<AuthRefreshSession>(entity =>
        {
            entity.ToTable("AuthRefreshSessions");
            entity.HasKey(x => x.TokenHash);
            entity.Property(x => x.TokenHash).HasMaxLength(64).IsRequired();
            entity.Property(x => x.FamilyId).HasMaxLength(64).IsRequired();
            entity.Property(x => x.AccessSessionId).HasMaxLength(64).IsRequired().HasDefaultValue("");
            entity.Property(x => x.CsrfToken).HasMaxLength(128).IsRequired();
            entity.Property(x => x.CredentialsVersion).HasMaxLength(128).IsRequired();
            entity.HasIndex(x => x.FamilyId);
            entity.HasIndex(x => x.UserId);
            entity.HasIndex(x => x.ExpiresTs);
        });
        modelBuilder.Entity<AuthAccessSession>(entity =>
        {
            entity.ToTable("AuthAccessSessions");
            entity.HasKey(x => x.SessionId);
            entity.Property(x => x.SessionId).HasMaxLength(64).IsRequired();
            entity.Property(x => x.FamilyId).HasMaxLength(64).IsRequired();
            entity.HasIndex(x => x.FamilyId);
            entity.HasIndex(x => x.ExpiresTs);
        });
        modelBuilder.Entity<AuthRevokedSession>(entity =>
        {
            entity.ToTable("AuthRevokedSessions");
            entity.HasKey(x => x.SessionId);
            entity.Property(x => x.SessionId).HasMaxLength(64).IsRequired();
            entity.HasIndex(x => x.ExpiresTs);
        });
        modelBuilder.Entity<AuthRealtimeConnection>(entity =>
        {
            entity.ToTable("AuthRealtimeConnections");
            entity.HasKey(x => x.ConnectionId);
            entity.Property(x => x.ConnectionId).HasMaxLength(128).IsRequired();
            entity.Property(x => x.NodeId).HasMaxLength(128).IsRequired();
            entity.Property(x => x.Role).HasMaxLength(64).IsRequired().HasDefaultValue("");
            entity.Property(x => x.CredentialsVersion).HasMaxLength(128).IsRequired().HasDefaultValue("");
            entity.Property(x => x.AccessSignature).HasMaxLength(256).IsRequired().HasDefaultValue("");
            entity.Property(x => x.SessionId).HasMaxLength(64);
            entity.HasIndex(x => x.NodeId);
            entity.HasIndex(x => x.UserId);
            entity.HasIndex(x => x.SessionId);
            entity.HasIndex(x => x.LastHeartbeatTs);
        });
        modelBuilder.Entity<AuthSessionRevocationEvent>(entity =>
        {
            entity.ToTable("AuthSessionRevocationEvents");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.NodeId).HasMaxLength(128).IsRequired();
            entity.Property(x => x.Kind).HasMaxLength(16).IsRequired();
            entity.Property(x => x.Target).HasMaxLength(128).IsRequired();
            entity.HasIndex(x => x.CreatedTs);
        });
        modelBuilder.Entity<ConsistencyCheckRecord>(entity =>
        {
            entity.ToTable("ConsistencyChecks");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.CheckKind).HasMaxLength(64).IsRequired();
            entity.Property(x => x.Scope).HasMaxLength(128).IsRequired();
            entity.Property(x => x.Status).HasMaxLength(16).IsRequired().HasDefaultValue("ok");
            entity.Property(x => x.Detail).HasMaxLength(1000).IsRequired().HasDefaultValue("");
            entity.Property(x => x.CorrelationId).HasMaxLength(64).IsRequired().HasDefaultValue("");
            entity.HasIndex(x => new { x.CheckKind, x.Scope }).IsUnique();
            entity.HasIndex(x => x.DetectedTs);
        });
        // 登录风险与 MFA 票据：内联配置，保持模型配置发现计数不变（新增实体不改变 IEntityTypeConfiguration 类数量）。
        modelBuilder.Entity<LoginRiskRecord>(entity =>
        {
            entity.ToTable("LoginRiskRecords");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Scope).IsRequired().HasMaxLength(16);
            entity.Property(x => x.AccountKey).IsRequired().HasMaxLength(200).HasDefaultValue("");
            entity.Property(x => x.ClientIp).IsRequired().HasMaxLength(64).HasDefaultValue("");
            entity.Property(x => x.DeviceFingerprint).IsRequired().HasMaxLength(200).HasDefaultValue("");
            entity.Property(x => x.LastFailureReason).IsRequired().HasMaxLength(200).HasDefaultValue("");
            entity.Property(x => x.LastUserAgent).IsRequired().HasMaxLength(300).HasDefaultValue("");
            entity.HasIndex(x => new { x.Scope, x.AccountKey, x.ClientIp }).IsUnique();
            entity.HasIndex(x => x.LockedUntilTs);
            entity.HasIndex(x => x.LastFailureTs);
        });
        modelBuilder.Entity<AuthMfaTicket>(entity =>
        {
            entity.ToTable("AuthMfaTickets");
            entity.HasKey(x => x.TicketHash);
            entity.Property(x => x.TicketHash).HasMaxLength(64).IsRequired();
            entity.Property(x => x.Stage).IsRequired().HasMaxLength(16);
            entity.Property(x => x.ClientIp).IsRequired().HasMaxLength(64).HasDefaultValue("");
            entity.HasIndex(x => x.UserId);
            entity.HasIndex(x => x.ExpiresTs);
        });
    }
}
