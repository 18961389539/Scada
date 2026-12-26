using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Scada.Core.Entities;
using Scada.Core.Scripting;
using Scada.Data.Infrastructure;

namespace Scada.Data;

public class ConfigDbContext : DbContext
{
    public ConfigDbContext(DbContextOptions<ConfigDbContext> options) : base(options)
    {
    }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        optionsBuilder.ReplaceService<IMigrationsSqlGenerator, ScadaSqliteMigrationsSqlGenerator>();
        optionsBuilder.AddInterceptors(new SqliteSchemaCommandInterceptor());
    }

    public DbSet<Device> Devices => Set<Device>();
    public DbSet<DeviceAcquisitionPath> DeviceAcquisitionPaths => Set<DeviceAcquisitionPath>();
    public DbSet<AcquisitionChannel> Channels => Set<AcquisitionChannel>();
    public DbSet<Tag> Tags => Set<Tag>();
    public DbSet<TagDependency> TagDependencies => Set<TagDependency>();
    public DbSet<AlarmRule> AlarmRules => Set<AlarmRule>();
    public DbSet<AlarmShelve> AlarmShelves => Set<AlarmShelve>();
    public DbSet<AlarmAnalyticsConfig> AlarmAnalyticsConfigs => Set<AlarmAnalyticsConfig>();
    public DbSet<DeviceDependency> DeviceDependencies => Set<DeviceDependency>();
    public DbSet<MaintenanceKnowledge> MaintenanceKnowledge => Set<MaintenanceKnowledge>();
    public DbSet<NotificationChannel> NotificationChannels => Set<NotificationChannel>();
    public DbSet<NotificationRoute> NotificationRoutes => Set<NotificationRoute>();
    public DbSet<DutyShift> DutyShifts => Set<DutyShift>();
    public DbSet<CalcJob> CalcJobs => Set<CalcJob>();
    public DbSet<ReportTemplate> ReportTemplates => Set<ReportTemplate>();
    public DbSet<ConfigVersion> ConfigVersions => Set<ConfigVersion>();
    public DbSet<CalcJobPublication> CalcJobPublications => Set<CalcJobPublication>();
    public DbSet<ScriptLibrary> ScriptLibraries => Set<ScriptLibrary>();
    public DbSet<User> Users => Set<User>();
    // 密码历史：禁止复用近期用过的口令，只保存哈希。
    public DbSet<UserPasswordHistory> PasswordHistory => Set<UserPasswordHistory>();
    public DbSet<Area> Areas => Set<Area>();
    public DbSet<AccessRole> AccessRoles => Set<AccessRole>();
    public DbSet<UserRoleAssignment> UserRoleAssignments => Set<UserRoleAssignment>();
    public DbSet<ProcessScreen> ProcessScreens => Set<ProcessScreen>();
    public DbSet<ProcessScreenFolder> ProcessScreenFolders => Set<ProcessScreenFolder>();
    public DbSet<ProcessScreenVersion> ProcessScreenVersions => Set<ProcessScreenVersion>();
    public DbSet<HmiLibraryItem> HmiLibrary => Set<HmiLibraryItem>();
    public DbSet<HmiLibraryVersion> HmiLibraryVersions => Set<HmiLibraryVersion>();
    public DbSet<InstalledIndustryPack> InstalledIndustryPacks => Set<InstalledIndustryPack>();
    public DbSet<HmiLayout> HmiLayouts => Set<HmiLayout>();
    public DbSet<HmiLayoutVersion> HmiLayoutVersions => Set<HmiLayoutVersion>();
    public DbSet<HmiWorkstation> HmiWorkstations => Set<HmiWorkstation>();
    public DbSet<KioskPlaylist> KioskPlaylists => Set<KioskPlaylist>();
    public DbSet<DeviceObjectTemplate> ObjectTemplates => Set<DeviceObjectTemplate>();
    public DbSet<DeviceObjectTemplateVersion> ObjectTemplateVersions => Set<DeviceObjectTemplateVersion>();
    public DbSet<DeviceObjectInstance> ObjectInstances => Set<DeviceObjectInstance>();
    public DbSet<AcquisitionGateway> Gateways => Set<AcquisitionGateway>();
    public DbSet<GatewayConfigurationRevision> GatewayConfigurations => Set<GatewayConfigurationRevision>();
    public DbSet<ControlPoint> ControlPoints => Set<ControlPoint>();
    public DbSet<Asset> Assets => Set<Asset>();
    public DbSet<MaintenanceWorkOrder> MaintenanceWorkOrders => Set<MaintenanceWorkOrder>();
    public DbSet<ProjectBusinessScenario> ProjectBusinessScenarios => Set<ProjectBusinessScenario>();
    public DbSet<DeliveryManifest> DeliveryManifests => Set<DeliveryManifest>();
    public DbSet<ProjectCloneRecord> ProjectCloneRecords => Set<ProjectCloneRecord>();
    public DbSet<SyncBaseline> SyncBaselines => Set<SyncBaseline>();
    public DbSet<SiteSyncState> SiteSyncStates => Set<SiteSyncState>();
    public DbSet<ProjectSyncPlan> ProjectSyncPlans => Set<ProjectSyncPlan>();
    public DbSet<SyncReceipt> SyncReceipts => Set<SyncReceipt>();
    public DbSet<ProjectTextResourceVersion> ProjectTextResourceVersions => Set<ProjectTextResourceVersion>();
    public DbSet<ProjectTextResourceState> ProjectTextResourceStates => Set<ProjectTextResourceState>();
    public DbSet<ProjectManual> ProjectManuals => Set<ProjectManual>();
    public DbSet<AcceptanceCaseRun> AcceptanceCaseRuns => Set<AcceptanceCaseRun>();
    public DbSet<AcceptanceCaseRecord> AcceptanceCaseRecords => Set<AcceptanceCaseRecord>();
    public DbSet<AcceptanceCaseEvidence> AcceptanceCaseEvidence => Set<AcceptanceCaseEvidence>();
    public DbSet<AcceptanceFinding> AcceptanceFindings => Set<AcceptanceFinding>();
    public DbSet<AcceptanceRetest> AcceptanceRetests => Set<AcceptanceRetest>();
    public DbSet<AcceptanceSignoff> AcceptanceSignoffs => Set<AcceptanceSignoff>();
    public DbSet<MaintenancePlan> MaintenancePlans => Set<MaintenancePlan>();
    public DbSet<SparePart> SpareParts => Set<SparePart>();
    public DbSet<SparePartMovement> SparePartMovements => Set<SparePartMovement>();
    public DbSet<AlarmWorkOrderCandidate> AlarmWorkOrderCandidates => Set<AlarmWorkOrderCandidate>();
    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();
    public DbSet<SpcChart> SpcCharts => Set<SpcChart>();
    public DbSet<QualityDefectCode> QualityDefectCodes => Set<QualityDefectCode>();
    public DbSet<QualityStandard> QualityStandards => Set<QualityStandard>();
    public DbSet<QualityStandardItem> QualityStandardItems => Set<QualityStandardItem>();
    public DbSet<ControlSequence> ControlSequences => Set<ControlSequence>();
    public DbSet<ProcessUnit> ProcessUnits => Set<ProcessUnit>();
    public DbSet<RecipeTemplate> RecipeTemplates => Set<RecipeTemplate>();
    public DbSet<Recipe> Recipes => Set<Recipe>();
    public DbSet<RecipeVersion> RecipeVersions => Set<RecipeVersion>();

    public DbSet<ProductionLine> ProductionLines => Set<ProductionLine>();
    public DbSet<ProductionProduct> ProductionProducts => Set<ProductionProduct>();
    public DbSet<ProductionShift> ProductionShifts => Set<ProductionShift>();
    public DbSet<DowntimeReason> DowntimeReasons => Set<DowntimeReason>();
    public DbSet<OeeConfig> OeeConfigs => Set<OeeConfig>();
    public DbSet<BusinessRuleVersion> BusinessRuleVersions => Set<BusinessRuleVersion>();
    public DbSet<FactoryCalendarVersion> FactoryCalendarVersions => Set<FactoryCalendarVersion>();

    public DbSet<AnnunciatorPanel> AnnunciatorPanels => Set<AnnunciatorPanel>();
    public DbSet<AnnunciatorOutput> AnnunciatorOutputs => Set<AnnunciatorOutput>();
    public DbSet<AnnunciatorLevelMap> AnnunciatorLevelMaps => Set<AnnunciatorLevelMap>();

    public DbSet<ExternalApiKey> ExternalApiKeys => Set<ExternalApiKey>();

    // 审计发件箱：与业务写入同事务落库，再异步搬到运行库的 OperationLog（见 AuditInterceptor）。
    public DbSet<AuditOutboxEntry> AuditOutbox => Set<AuditOutboxEntry>();
    // 审计隔离区：无法解析的损坏审计从发件箱移到这里，原样保留等待修复重放。
    public DbSet<AuditDeadLetter> AuditDeadLetters => Set<AuditDeadLetter>();

    public DbSet<TraceabilityJob> TraceabilityJobs => Set<TraceabilityJob>();
    public DbSet<TraceabilityJobVersion> TraceabilityJobVersions => Set<TraceabilityJobVersion>();

    public DbSet<SerialProfileConfig> SerialProfiles => Set<SerialProfileConfig>();

    public DbSet<SiteOperationsSettings> SiteOperationsSettings => Set<SiteOperationsSettings>();

    // 授权模型版本与跨节点失效通知：与权限/设备/标签写操作同事务维护，见 AddAuthorizationModelVersion 迁移。
    public DbSet<AuthorizationModelVersion> AuthorizationModelVersions => Set<AuthorizationModelVersion>();
    public DbSet<AuthorizationModelChangeEvent> AuthorizationModelChangeEvents => Set<AuthorizationModelChangeEvent>();

    public override int SaveChanges(bool acceptAllChangesOnSuccess) { PrepareForSave(); return base.SaveChanges(acceptAllChangesOnSuccess); }
    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default) { PrepareForSave(); return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken); }

    // 保存前的统一准备：补齐报警规则稳定键，并推进关键记录（资产/工单/备件/保养计划/报警候选）的乐观并发修订号。
    private void PrepareForSave()
    {
        AssignKeys();
        BumpRevisions();
    }

    private void BumpRevisions()
    {
        foreach (var entry in ChangeTracker.Entries())
        {
            if (entry.Entity is not (Asset or MaintenanceWorkOrder or SparePart or MaintenancePlan or AlarmWorkOrderCandidate)) continue;
            var revision = entry.Properties.FirstOrDefault(p => p.Metadata.Name == nameof(Asset.Revision));
            if (revision is null) continue;
            if (entry.State == EntityState.Added)
            {
                if (revision.CurrentValue is not long value || value <= 0) revision.CurrentValue = 1L;
            }
            else if (entry.State == EntityState.Modified)
            {
                var original = revision.OriginalValue is long old ? old : 0L;
                revision.CurrentValue = original < 1 ? 2L : original + 1;
                revision.IsModified = true;
            }
        }
    }

    // 保存前补齐报警规则稳定键：新增或修改时 Key 为空就生成一个（API、模板实例化、初始化数据都不必关心）。
    // 同时归一化位报警触发条件，保证初始化数据、工程包和接口写入的语义一致。
    private void AssignKeys()
    {
        foreach (var entry in ChangeTracker.Entries<AlarmRule>())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified)) continue;
            if (string.IsNullOrWhiteSpace(entry.Entity.Key)) entry.Entity.Key = Guid.NewGuid().ToString("N");
            entry.Entity.ActiveWhen = Scada.Core.Models.AlarmRuleText.NormalizeActiveWhen(entry.Entity.Type, entry.Entity.ActiveWhen);
            // 自动优先级在落库前统一计算，避免接口、模板、工程包各自算一套。
            entry.Entity.ApplyAutoPriority();
        }
    }

    // 长度约定：HasMaxLength(...) 在 SQLite 上只是 EF 模型注解，不会生成 CHECK 约束。
    // Sn / Code / UserName 等字段的上限目前由接口层校验（EndpointHelpers 及各端点），
    // 外部 API、网关上报、工程包导入这些旁路必须各自校验，不能指望数据库兜底。
    // 真要数据库兜底，得用 ToTable(t => t.HasCheckConstraint(...)) 并配套迁移，只加属性无效。
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // 程序集里同时放着 Config 与 Runtime 两组配置类；必须按命名空间过滤，
        // 否则另一个 DbContext 的实体会被一起建进当前模型（凭空多出几十张表）。
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(ConfigDbContext).Assembly,
            type => type.Namespace == "Scada.Data.Configurations.Config");

        // 数据版本单例：Id 固定为 1，由数据库触发器递增，应用层只读。
        modelBuilder.Entity<AuthorizationModelVersion>(entity =>
        {
            entity.ToTable("AuthorizationModelVersion"); entity.HasKey(x => x.Id);
            entity.Property(x => x.Version).HasDefaultValue(1L);
            entity.Property(x => x.ChangedAt).HasDefaultValue(0L);
            entity.Property(x => x.ChangedBy).IsRequired().HasMaxLength(100).HasDefaultValue("system");
            entity.Property(x => x.ChangeType).IsRequired().HasMaxLength(64).HasDefaultValue("init");
        });
        modelBuilder.Entity<AuthorizationModelChangeEvent>(entity =>
        {
            entity.ToTable("AuthorizationModelChangeEvent"); entity.HasKey(x => x.Id);
            entity.Property(x => x.Version).IsRequired();
            entity.Property(x => x.ChangedBy).IsRequired().HasMaxLength(100);
            entity.Property(x => x.ChangeType).IsRequired().HasMaxLength(64);
            entity.Property(x => x.SourceNodeId).IsRequired().HasMaxLength(100);
            entity.HasIndex(x => x.Version).IsUnique();
            entity.HasIndex(x => x.ChangedAt);
        });

        // 写接口幂等键：与业务写入同库同事务，重启后仍可重放首次响应。
        modelBuilder.Entity<IdempotencyRecord>(entity =>
        {
            entity.ToTable("IdempotencyRecord"); entity.HasKey(x => x.Id);
            entity.Property(x => x.Scope).IsRequired().HasMaxLength(300);
            entity.Property(x => x.Key).IsRequired().HasMaxLength(128);
            entity.Property(x => x.RequestHash).IsRequired().HasMaxLength(64);
            entity.Property(x => x.ContentType).HasMaxLength(200).HasDefaultValue("");
            entity.Property(x => x.Location).HasMaxLength(500);
            entity.HasIndex(x => new { x.Scope, x.Key }).IsUnique();
            entity.HasIndex(x => x.ExpiresTs);
        });

        // 统一业务口径版本与工厂日历版本：OEE/SPC/追溯历史重算按不可变快照执行。
        modelBuilder.Entity<BusinessRuleVersion>(entity =>
        {
            entity.ToTable("BusinessRuleVersion");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Domain).IsRequired().HasMaxLength(32);
            entity.Property(x => x.Scope).IsRequired().HasMaxLength(160);
            entity.Property(x => x.Status).IsRequired().HasMaxLength(20).HasDefaultValue(BusinessRuleVersionStatuses.Active);
            entity.Property(x => x.DefinitionJson).IsRequired();
            entity.Property(x => x.DefinitionHash).IsRequired().HasMaxLength(64);
            entity.Property(x => x.TimeZoneId).IsRequired().HasMaxLength(100).HasDefaultValue("");
            entity.Property(x => x.CreatedBy).IsRequired().HasMaxLength(100).HasDefaultValue("");
            entity.Property(x => x.Note).IsRequired().HasMaxLength(500).HasDefaultValue("");
            entity.HasIndex(x => new { x.Domain, x.Scope, x.Version }).IsUnique();
            entity.HasIndex(x => new { x.Domain, x.Scope, x.Status });
        });
        modelBuilder.Entity<FactoryCalendarVersion>(entity =>
        {
            entity.ToTable("FactoryCalendarVersion");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.TimeZoneId).IsRequired().HasMaxLength(100);
            entity.Property(x => x.ShiftsJson).IsRequired();
            entity.Property(x => x.DefinitionHash).IsRequired().HasMaxLength(64);
            entity.Property(x => x.CreatedBy).IsRequired().HasMaxLength(100).HasDefaultValue("");
            entity.Property(x => x.Note).IsRequired().HasMaxLength(500).HasDefaultValue("");
            entity.HasIndex(x => x.Version).IsUnique();
            entity.HasIndex(x => x.CreatedTs);
        });

        // 新增实体沿用现有约定：不额外拆配置类，避免配置发现计数门禁被无意义地扰动。
        modelBuilder.Entity<HmiLibraryVersion>(entity =>
        {
            entity.ToTable("HmiLibraryVersion"); entity.HasKey(x => x.Id);
            entity.HasIndex(x => new { x.ItemId, x.Version }).IsUnique();
            entity.Property(x => x.Kind).IsRequired().HasMaxLength(16);
            entity.Property(x => x.Name).IsRequired().HasMaxLength(100);
            entity.Property(x => x.Category).IsRequired().HasMaxLength(40);
            entity.Property(x => x.Checksum).IsRequired().HasMaxLength(64);
            entity.Property(x => x.ChangeNote).IsRequired().HasMaxLength(500);
            entity.Property(x => x.CreatedBy).IsRequired().HasMaxLength(100);
            entity.Property(x => x.PublishedBy).IsRequired().HasMaxLength(100);
            entity.HasOne<HmiLibraryItem>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<InstalledIndustryPack>(entity =>
        {
            entity.ToTable("InstalledIndustryPack"); entity.HasKey(x => x.Id);
            entity.HasIndex(x => new { x.PackId, x.Version }).IsUnique();
            entity.Property(x => x.PackId).IsRequired().HasMaxLength(64);
            entity.Property(x => x.Name).IsRequired().HasMaxLength(100);
            entity.Property(x => x.Version).IsRequired().HasMaxLength(32);
            entity.Property(x => x.Checksum).IsRequired().HasMaxLength(64);
            entity.Property(x => x.InstalledBy).IsRequired().HasMaxLength(100);
        });
        // 报警洪水分析：DeviceDependency 与 MaintenanceKnowledge 的映射见 Configurations/Config 下独立配置类。
        // 审计隔离区与发件箱同库：隔离写入和删除原发件箱行在同一事务提交，隔离失败时原始记录一条不丢。
        modelBuilder.Entity<AuditDeadLetter>(entity =>
        {
            entity.ToTable("AuditDeadLetter"); entity.HasKey(x => x.Id);
            entity.Property(x => x.Payload).IsRequired();
            entity.Property(x => x.ErrorMessage).IsRequired().HasMaxLength(500);
            entity.HasIndex(x => x.SourceId);
            entity.HasIndex(x => new { x.Resolved, x.FailedTs });
        });
        // 业务场景回归：场景定义随配置库保存，步骤与预期结果以 JSON 保存（字段结构由服务端模型校验）。
        modelBuilder.Entity<ProjectBusinessScenario>(entity =>
        {
            entity.ToTable("ProjectBusinessScenario"); entity.HasKey(x => x.Id);
            entity.Property(x => x.Name).IsRequired().HasMaxLength(100);
            entity.Property(x => x.Description).IsRequired().HasMaxLength(500);
            entity.Property(x => x.StepsJson).IsRequired();
            entity.Property(x => x.AssertionsJson).IsRequired();
            entity.Property(x => x.UpdatedBy).IsRequired().HasMaxLength(100);
            entity.HasIndex(x => x.Name).IsUnique();
        });
        // 交付清单：与工程包分开保存，DeliveryId 唯一；摘要只由稳定字段计算（见 DeliveryManifestDigest）。
        modelBuilder.Entity<DeliveryManifest>(entity =>
        {
            entity.ToTable("DeliveryManifest"); entity.HasKey(x => x.Id);
            entity.Property(x => x.DeliveryId).IsRequired().HasMaxLength(64);
            entity.Property(x => x.SiteId).IsRequired().HasMaxLength(100);
            entity.Property(x => x.ProjectId).IsRequired().HasMaxLength(100);
            entity.Property(x => x.ProjectName).IsRequired().HasMaxLength(200);
            entity.Property(x => x.ProductVersion).IsRequired().HasMaxLength(64);
            entity.Property(x => x.ConfigVersion).IsRequired().HasMaxLength(100);
            entity.Property(x => x.ConfigContentHash).IsRequired().HasMaxLength(128);
            entity.Property(x => x.PackageFormat).IsRequired().HasMaxLength(32);
            entity.Property(x => x.TemplateVersion).IsRequired().HasMaxLength(64);
            entity.Property(x => x.BrandVersion).IsRequired().HasMaxLength(64);
            entity.Property(x => x.LanguagePackVersion).IsRequired().HasMaxLength(64);
            entity.Property(x => x.ContentDigest).IsRequired().HasMaxLength(64);
            entity.Property(x => x.SiteTimeZone).IsRequired().HasMaxLength(64);
            entity.Property(x => x.GeneratedBy).IsRequired().HasMaxLength(100);
            entity.HasIndex(x => x.DeliveryId).IsUnique();
            entity.HasIndex(x => new { x.SiteId, x.ProjectId });
        });
        // 从模板新建工程记录：保存源模板版本、渲染参数、对象映射与安全默认值，供第 07 项跨项目同步参考。
        modelBuilder.Entity<ProjectCloneRecord>(entity =>
        {
            entity.ToTable("ProjectCloneRecord"); entity.HasKey(x => x.Id);
            entity.Property(x => x.PackId).IsRequired().HasMaxLength(64);
            entity.Property(x => x.PackVersion).IsRequired().HasMaxLength(32);
            entity.Property(x => x.PackSource).IsRequired().HasMaxLength(160);
            entity.Property(x => x.PackChecksum).IsRequired().HasMaxLength(64);
            entity.Property(x => x.ParametersJson).IsRequired();
            entity.Property(x => x.MappingJson).IsRequired();
            entity.Property(x => x.SafetyJson).IsRequired();
            entity.Property(x => x.Operator).IsRequired().HasMaxLength(100);
            entity.Property(x => x.Notes).IsRequired().HasMaxLength(500);
            entity.HasIndex(x => new { x.PackId, x.PackVersion });
            entity.HasIndex(x => x.VersionId);
        });
        // 跨站同步：同型号母版基线版本、目标站现场/锁定状态、同步计划与逐站回执。
        modelBuilder.Entity<SyncBaseline>(entity =>
        {
            entity.ToTable("SyncBaseline"); entity.HasKey(x => x.Id);
            entity.Property(x => x.BaselineKey).IsRequired().HasMaxLength(100);
            entity.Property(x => x.Name).IsRequired().HasMaxLength(200);
            entity.Property(x => x.Source).IsRequired().HasMaxLength(32);
            entity.Property(x => x.PackageJson).IsRequired();
            entity.Property(x => x.ContentSha256).IsRequired().HasMaxLength(128);
            entity.Property(x => x.SummaryJson).IsRequired();
            entity.Property(x => x.Note).IsRequired().HasMaxLength(500);
            entity.Property(x => x.CreatedBy).IsRequired().HasMaxLength(100);
            entity.HasIndex(x => new { x.BaselineKey, x.Version }).IsUnique();
        });
        modelBuilder.Entity<SiteSyncState>(entity =>
        {
            entity.ToTable("SiteSyncState"); entity.HasKey(x => x.Id);
            entity.Property(x => x.SiteId).IsRequired().HasMaxLength(100);
            entity.Property(x => x.Name).IsRequired().HasMaxLength(200);
            entity.Property(x => x.BaselineKey).IsRequired().HasMaxLength(100);
            entity.Property(x => x.AppliedBaselineSha256).IsRequired().HasMaxLength(128);
            entity.Property(x => x.LivePackageJson).IsRequired();
            entity.Property(x => x.LiveSha256).IsRequired().HasMaxLength(128);
            entity.Property(x => x.LockedFieldsJson).IsRequired();
            entity.Property(x => x.LastReceiptId).HasMaxLength(64);
            entity.Property(x => x.PendingReceiptId).HasMaxLength(64);
            entity.Property(x => x.PendingBaselineSha256).IsRequired().HasMaxLength(128);
            entity.Property(x => x.PendingTargetSha256).IsRequired().HasMaxLength(128);
            entity.Property(x => x.PublishState).IsRequired().HasMaxLength(32).HasDefaultValue("idle");
            entity.Property(x => x.UpdatedBy).IsRequired().HasMaxLength(100);
            entity.HasIndex(x => x.SiteId).IsUnique();
            entity.HasIndex(x => x.BaselineKey);
        });
        modelBuilder.Entity<ProjectSyncPlan>(entity =>
        {
            entity.ToTable("ProjectSyncPlan"); entity.HasKey(x => x.Id);
            entity.Property(x => x.PlanId).IsRequired().HasMaxLength(64);
            entity.Property(x => x.SiteId).IsRequired().HasMaxLength(100);
            entity.Property(x => x.BaselineSha256).IsRequired().HasMaxLength(128);
            entity.Property(x => x.PreviousBaselineSha256).IsRequired().HasMaxLength(128);
            entity.Property(x => x.LiveSha256).IsRequired().HasMaxLength(128);
            entity.Property(x => x.LockedFieldsJson).IsRequired();
            entity.Property(x => x.MergedPackageJson).IsRequired();
            entity.Property(x => x.MergedSha256).IsRequired().HasMaxLength(128);
            entity.Property(x => x.ChangesJson).IsRequired();
            entity.Property(x => x.RisksJson).IsRequired();
            entity.Property(x => x.DependenciesJson).IsRequired();
            entity.Property(x => x.ErrorsJson).IsRequired();
            entity.Property(x => x.WarningsJson).IsRequired();
            entity.Property(x => x.SummaryJson).IsRequired();
            entity.Property(x => x.RollbackSha256).IsRequired().HasMaxLength(128);
            entity.Property(x => x.RollbackSnapshotSha256).IsRequired().HasMaxLength(128);
            entity.Property(x => x.Status).IsRequired().HasMaxLength(32);
            entity.Property(x => x.CreatedBy).IsRequired().HasMaxLength(100);
            entity.Property(x => x.PublishedBy).HasMaxLength(100);
            entity.Property(x => x.ReceiptId).HasMaxLength(64);
            entity.Property(x => x.AppliedBy).HasMaxLength(100);
            entity.HasIndex(x => x.PlanId).IsUnique();
            entity.HasIndex(x => new { x.SiteId, x.CreatedTs });
            entity.HasIndex(x => x.BaselineId);
        });
        modelBuilder.Entity<SyncReceipt>(entity =>
        {
            entity.ToTable("SyncReceipt"); entity.HasKey(x => x.Id);
            entity.Property(x => x.ReceiptId).IsRequired().HasMaxLength(64);
            entity.Property(x => x.PlanId).IsRequired().HasMaxLength(64);
            entity.Property(x => x.SiteId).IsRequired().HasMaxLength(100);
            entity.Property(x => x.BaselineSha256).IsRequired().HasMaxLength(128);
            entity.Property(x => x.TargetSha256).IsRequired().HasMaxLength(128);
            entity.Property(x => x.SnapshotSha256).IsRequired().HasMaxLength(128);
            entity.Property(x => x.SnapshotPackageJson).IsRequired();
            entity.Property(x => x.RollbackSha256).IsRequired().HasMaxLength(128);
            entity.Property(x => x.PackageJson).IsRequired();
            entity.Property(x => x.Status).IsRequired().HasMaxLength(32);
            entity.Property(x => x.Error).HasMaxLength(1000);
            entity.Property(x => x.PublishedBy).IsRequired().HasMaxLength(100);
            entity.Property(x => x.AppliedSha256).IsRequired().HasMaxLength(128);
            entity.Property(x => x.AppliedBy).HasMaxLength(100);
            entity.HasIndex(x => x.ReceiptId).IsUnique();
            entity.HasIndex(x => new { x.SiteId, x.PublishedTs });
            entity.HasIndex(x => x.PlanId);
        });
        // 多语言文本资源版本：按语言独立版本与生效指针，支持草稿预览、人工审核发布与回退。
        modelBuilder.Entity<ProjectTextResourceVersion>(entity =>
        {
            entity.ToTable("ProjectTextResourceVersion"); entity.HasKey(x => x.Id);
            entity.Property(x => x.Locale).IsRequired().HasMaxLength(16);
            entity.Property(x => x.Status).IsRequired().HasMaxLength(16);
            entity.Property(x => x.Source).IsRequired().HasMaxLength(16);
            entity.Property(x => x.CatalogSha256).IsRequired().HasMaxLength(128);
            entity.Property(x => x.EntriesJson).IsRequired();
            entity.Property(x => x.SummaryJson).IsRequired();
            entity.Property(x => x.ContentSha256).IsRequired().HasMaxLength(128);
            entity.Property(x => x.ReviewedTextIdsJson).IsRequired();
            entity.Property(x => x.Note).IsRequired().HasMaxLength(500);
            entity.Property(x => x.CreatedBy).IsRequired().HasMaxLength(100);
            entity.Property(x => x.PublishedBy).HasMaxLength(100);
            entity.HasIndex(x => new { x.Locale, x.Version }).IsUnique();
            entity.HasIndex(x => x.Status);
        });
        modelBuilder.Entity<ProjectTextResourceState>(entity =>
        {
            entity.ToTable("ProjectTextResourceState"); entity.HasKey(x => x.Id);
            entity.Property(x => x.Locale).IsRequired().HasMaxLength(16);
            entity.Property(x => x.UpdatedBy).IsRequired().HasMaxLength(100);
            entity.HasIndex(x => x.Locale).IsUnique();
        });
        // 操作手册：按岗位角色唯一；自动内容、人工补充、冲突与隔离截图分开存放。
        modelBuilder.Entity<ProjectManual>(entity =>
        {
            entity.ToTable("ProjectManual"); entity.HasKey(x => x.Id);
            entity.Property(x => x.Role).IsRequired().HasMaxLength(32);
            entity.Property(x => x.Title).IsRequired().HasMaxLength(200);
            entity.Property(x => x.Status).IsRequired().HasMaxLength(16);
            entity.Property(x => x.ProductVersion).IsRequired().HasMaxLength(100);
            entity.Property(x => x.ConfigVersion).IsRequired().HasMaxLength(100);
            entity.Property(x => x.ConfigContentHash).IsRequired().HasMaxLength(128);
            entity.Property(x => x.AutoSectionsJson).IsRequired();
            entity.Property(x => x.HumanEditsJson).IsRequired();
            entity.Property(x => x.ConflictsJson).IsRequired();
            entity.Property(x => x.ScreenshotsJson).IsRequired();
            entity.Property(x => x.SourceHash).IsRequired().HasMaxLength(128);
            entity.Property(x => x.CreatedBy).IsRequired().HasMaxLength(100);
            entity.Property(x => x.UpdatedBy).IsRequired().HasMaxLength(100);
            entity.Property(x => x.PublishedBy).HasMaxLength(100);
            entity.HasIndex(x => x.Role).IsUnique();
        });
        // B4 验收运行与用例证据：FAT/SAT 分离、问题闭环、双签认和签收锁定。
        modelBuilder.Entity<AcceptanceCaseRun>(entity =>
        {
            entity.ToTable("AcceptanceCaseRun"); entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasMaxLength(80);
            entity.Property(x => x.Phase).IsRequired().HasMaxLength(8);
            entity.Property(x => x.Environment).IsRequired().HasMaxLength(16);
            entity.Property(x => x.Status).IsRequired().HasMaxLength(16);
            entity.Property(x => x.Title).IsRequired().HasMaxLength(200);
            entity.Property(x => x.Note).IsRequired().HasMaxLength(1000);
            entity.Property(x => x.ProductVersion).IsRequired().HasMaxLength(100);
            entity.Property(x => x.ConfigVersion).IsRequired().HasMaxLength(100);
            entity.Property(x => x.ConfigContentHash).IsRequired().HasMaxLength(128);
            entity.Property(x => x.PlanSha256).IsRequired().HasMaxLength(64);
            entity.Property(x => x.AcceptanceReportId).HasMaxLength(80);
            entity.Property(x => x.ScanFileName).HasMaxLength(200);
            entity.Property(x => x.ScanContentType).HasMaxLength(100);
            entity.Property(x => x.ScanSha256).HasMaxLength(64);
            entity.Property(x => x.ScanUploadedBy).HasMaxLength(100);
            entity.Property(x => x.CreatedBy).IsRequired().HasMaxLength(100);
            entity.Property(x => x.UpdatedBy).IsRequired().HasMaxLength(100);
            entity.Property(x => x.SignatureHash).HasMaxLength(64);
            entity.HasIndex(x => x.Phase);
            entity.HasIndex(x => x.Status);
            entity.HasIndex(x => x.CreatedTs);
        });
        modelBuilder.Entity<AcceptanceCaseRecord>(entity =>
        {
            entity.ToTable("AcceptanceCaseRecord"); entity.HasKey(x => x.Id);
            entity.Property(x => x.RunId).IsRequired().HasMaxLength(80);
            entity.Property(x => x.CaseKey).IsRequired().HasMaxLength(40);
            entity.Property(x => x.Category).IsRequired().HasMaxLength(100);
            entity.Property(x => x.Title).IsRequired().HasMaxLength(200);
            entity.Property(x => x.Description).IsRequired().HasMaxLength(1000);
            entity.Property(x => x.Kind).IsRequired().HasMaxLength(16);
            entity.Property(x => x.Expected).IsRequired().HasMaxLength(500);
            entity.Property(x => x.Status).IsRequired().HasMaxLength(32);
            entity.Property(x => x.Actual).IsRequired().HasMaxLength(1000);
            entity.Property(x => x.Note).IsRequired().HasMaxLength(1000);
            entity.Property(x => x.Executor).HasMaxLength(100);
            entity.Property(x => x.WriteTestId).HasMaxLength(100);
            entity.HasIndex(x => new { x.RunId, x.CaseKey }).IsUnique();
        });
        modelBuilder.Entity<AcceptanceCaseEvidence>(entity =>
        {
            entity.ToTable("AcceptanceCaseEvidence"); entity.HasKey(x => x.Id);
            entity.Property(x => x.RunId).IsRequired().HasMaxLength(80);
            entity.Property(x => x.Kind).IsRequired().HasMaxLength(32);
            entity.Property(x => x.FileName).IsRequired().HasMaxLength(200);
            entity.Property(x => x.ContentType).IsRequired().HasMaxLength(100);
            entity.Property(x => x.Sha256).IsRequired().HasMaxLength(64);
            entity.Property(x => x.Summary).IsRequired().HasMaxLength(1000);
            entity.Property(x => x.SourceRecordId).HasMaxLength(100);
            entity.Property(x => x.RecordedBy).IsRequired().HasMaxLength(100);
            entity.HasIndex(x => x.RunId);
            entity.HasIndex(x => x.CaseId);
        });
        modelBuilder.Entity<AcceptanceFinding>(entity =>
        {
            entity.ToTable("AcceptanceFinding"); entity.HasKey(x => x.Id);
            entity.Property(x => x.RunId).IsRequired().HasMaxLength(80);
            entity.Property(x => x.Severity).IsRequired().HasMaxLength(4);
            entity.Property(x => x.Title).IsRequired().HasMaxLength(200);
            entity.Property(x => x.Description).IsRequired().HasMaxLength(2000);
            entity.Property(x => x.Status).IsRequired().HasMaxLength(16);
            entity.Property(x => x.Owner).IsRequired().HasMaxLength(100);
            entity.Property(x => x.CreatedBy).IsRequired().HasMaxLength(100);
            entity.Property(x => x.ClosedBy).HasMaxLength(100);
            entity.Property(x => x.ResolutionNote).HasMaxLength(1000);
            entity.HasIndex(x => x.RunId);
            entity.HasIndex(x => x.Status);
        });
        modelBuilder.Entity<AcceptanceRetest>(entity =>
        {
            entity.ToTable("AcceptanceRetest"); entity.HasKey(x => x.Id);
            entity.Property(x => x.RunId).IsRequired().HasMaxLength(80);
            entity.Property(x => x.Result).IsRequired().HasMaxLength(8);
            entity.Property(x => x.Note).IsRequired().HasMaxLength(1000);
            entity.Property(x => x.RetestedBy).IsRequired().HasMaxLength(100);
            entity.HasIndex(x => x.FindingId);
            entity.HasIndex(x => x.RunId);
        });
        modelBuilder.Entity<AcceptanceSignoff>(entity =>
        {
            entity.ToTable("AcceptanceSignoff"); entity.HasKey(x => x.Id);
            entity.Property(x => x.RunId).IsRequired().HasMaxLength(80);
            entity.Property(x => x.SignerRole).IsRequired().HasMaxLength(32);
            entity.Property(x => x.SignerName).IsRequired().HasMaxLength(100);
            entity.Property(x => x.SignerIdentity).IsRequired().HasMaxLength(200);
            entity.Property(x => x.SignatureNote).IsRequired().HasMaxLength(1000);
            entity.Property(x => x.SignatureSha256).IsRequired().HasMaxLength(64);
            entity.Property(x => x.RecordedBy).IsRequired().HasMaxLength(100);
            entity.HasIndex(x => new { x.RunId, x.SignerRole }).IsUnique();
        });
        // 密码历史：内联配置，保持模型配置发现计数不变（新增实体不改变 IEntityTypeConfiguration 类数量）。
        modelBuilder.Entity<UserPasswordHistory>(entity =>
        {
            entity.ToTable("PasswordHistory"); entity.HasKey(x => x.Id);
            entity.Property(x => x.PasswordHash).IsRequired().HasMaxLength(500);
            entity.HasIndex(x => new { x.UserId, x.Id });
        });
    }
}
