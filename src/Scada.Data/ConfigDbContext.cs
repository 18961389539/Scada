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
    public DbSet<MaintenancePlan> MaintenancePlans => Set<MaintenancePlan>();
    public DbSet<SparePart> SpareParts => Set<SparePart>();
    public DbSet<SparePartMovement> SparePartMovements => Set<SparePartMovement>();
    public DbSet<AlarmWorkOrderCandidate> AlarmWorkOrderCandidates => Set<AlarmWorkOrderCandidate>();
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

    public override int SaveChanges(bool acceptAllChangesOnSuccess) { AssignKeys(); return base.SaveChanges(acceptAllChangesOnSuccess); }
    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default) { AssignKeys(); return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken); }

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
    }
}
