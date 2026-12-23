using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Scada.Core.Entities;

namespace Scada.Data.Tests;

/// <summary>
/// OnModelCreating 拆成 88 个 IEntityTypeConfiguration 之后的回归网：
/// 模型必须和拆分前完全一致，且 Config / Runtime 两组配置不能互相串进对方的模型
/// （ApplyConfigurationsFromAssembly 默认会扫整个程序集，漏了命名空间过滤会凭空多出几十张表）。
/// 另有一道 EF 自己的验证：dotnet ef migrations add 生成的探针迁移 Up/Down 为空。
/// </summary>
public sealed class ModelConfigurationTests
{
    [Fact]
    public void ConfigurationsDoNotLeakAcrossContexts()
    {
        using var config = new ConfigDbContext(
            new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite("Data Source=:memory:").Options);
        Assert.NotNull(config.Model.FindEntityType(typeof(Tag)));
        Assert.NotNull(config.Model.FindEntityType(typeof(AuditOutboxEntry)));
        Assert.NotNull(config.Model.FindEntityType(typeof(SiteOperationsSettings)));
        Assert.NotNull(config.Model.FindEntityType(typeof(DeliveryManifest)));
        Assert.NotNull(config.Model.FindEntityType(typeof(ProjectCloneRecord)));
        Assert.NotNull(config.Model.FindEntityType(typeof(SyncBaseline)));
        Assert.NotNull(config.Model.FindEntityType(typeof(SiteSyncState)));
        Assert.NotNull(config.Model.FindEntityType(typeof(ProjectSyncPlan)));
        Assert.NotNull(config.Model.FindEntityType(typeof(SyncReceipt)));
        Assert.NotNull(config.Model.FindEntityType(typeof(ProjectTextResourceVersion)));
        Assert.NotNull(config.Model.FindEntityType(typeof(ProjectTextResourceState)));
        Assert.NotNull(config.Model.FindEntityType(typeof(ProjectManual)));
        Assert.NotNull(config.Model.FindEntityType(typeof(AcceptanceCaseRun)));
        Assert.NotNull(config.Model.FindEntityType(typeof(AcceptanceCaseRecord)));
        Assert.NotNull(config.Model.FindEntityType(typeof(AcceptanceCaseEvidence)));
        Assert.NotNull(config.Model.FindEntityType(typeof(AcceptanceFinding)));
        Assert.NotNull(config.Model.FindEntityType(typeof(AcceptanceRetest)));
        Assert.NotNull(config.Model.FindEntityType(typeof(AcceptanceSignoff)));
        var manual = config.Model.FindEntityType(typeof(ProjectManual))!;
        Assert.Contains(manual.GetIndexes(), i => i.IsUnique && i.Properties.Select(p => p.Name).SequenceEqual(new[] { nameof(ProjectManual.Role) }));
        var caseRecord = config.Model.FindEntityType(typeof(AcceptanceCaseRecord))!;
        Assert.Contains(caseRecord.GetIndexes(), i => i.IsUnique && i.Properties.Select(p => p.Name).SequenceEqual(new[] { nameof(AcceptanceCaseRecord.RunId), nameof(AcceptanceCaseRecord.CaseKey) }));
        var signoff = config.Model.FindEntityType(typeof(AcceptanceSignoff))!;
        Assert.Contains(signoff.GetIndexes(), i => i.IsUnique && i.Properties.Select(p => p.Name).SequenceEqual(new[] { nameof(AcceptanceSignoff.RunId), nameof(AcceptanceSignoff.SignerRole) }));
        var baseline = config.Model.FindEntityType(typeof(SyncBaseline))!;
        Assert.Contains(baseline.GetIndexes(), i => i.IsUnique && i.Properties.Select(p => p.Name).SequenceEqual(new[] { nameof(SyncBaseline.BaselineKey), nameof(SyncBaseline.Version) }));
        var siteState = config.Model.FindEntityType(typeof(SiteSyncState))!;
        Assert.Contains(siteState.GetIndexes(), i => i.IsUnique && i.Properties.Select(p => p.Name).SequenceEqual(new[] { nameof(SiteSyncState.SiteId) }));
        var textVersion = config.Model.FindEntityType(typeof(ProjectTextResourceVersion))!;
        Assert.Contains(textVersion.GetIndexes(), i => i.IsUnique && i.Properties.Select(p => p.Name).SequenceEqual(new[] { nameof(ProjectTextResourceVersion.Locale), nameof(ProjectTextResourceVersion.Version) }));
        var textState = config.Model.FindEntityType(typeof(ProjectTextResourceState))!;
        Assert.Contains(textState.GetIndexes(), i => i.IsUnique && i.Properties.Select(p => p.Name).SequenceEqual(new[] { nameof(ProjectTextResourceState.Locale) }));
        Assert.Null(config.Model.FindEntityType(typeof(AlarmEvent)));

        using var runtime = new RuntimeDbContext(
            new DbContextOptionsBuilder<RuntimeDbContext>().UseSqlite("Data Source=:memory:").Options);
        Assert.NotNull(runtime.Model.FindEntityType(typeof(AlarmEvent)));
        Assert.NotNull(runtime.Model.FindEntityType(typeof(OperationLog)));
        Assert.Null(runtime.Model.FindEntityType(typeof(Device)));
        Assert.Null(runtime.Model.FindEntityType(typeof(SiteOperationsSettings)));
    }

    [Fact]
    public void CriticalMappingsSurviveTheSplit()
    {
        using var config = new ConfigDbContext(
            new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite("Data Source=:memory:").Options);
        // EF 10 的运行时模型是 read-optimized 的，CheckConstraint 只存在于设计期模型里。
        var designModel = config.GetService<IDesignTimeModel>().Model;
        var tag = designModel.FindEntityType(typeof(Tag))!;
        Assert.Equal("Tag", tag.GetTableName());
        Assert.Contains(tag.GetCheckConstraints(), c => c.Name == "CK_Tag_Source");
        Assert.Equal("AuditOutbox", config.Model.FindEntityType(typeof(AuditOutboxEntry))!.GetTableName());

        using var runtime = new RuntimeDbContext(
            new DbContextOptionsBuilder<RuntimeDbContext>().UseSqlite("Data Source=:memory:").Options);
        var log = runtime.Model.FindEntityType(typeof(OperationLog))!;
        Assert.Contains(log.GetIndexes(),
            index => index.IsUnique && index.Properties.Any(p => p.Name == nameof(OperationLog.SourceId)));
    }

    [Fact]
    public void EveryConfigurationIsPublicAndDiscoverable()
    {
        var types = typeof(ConfigDbContext).Assembly.GetTypes()
            .Where(t => t.IsClass && !t.IsAbstract && t.GetInterfaces().Any(i =>
                i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEntityTypeConfiguration<>)))
            .ToArray();
        Assert.Equal(116, types.Length);
        Assert.All(types, t => Assert.True(t.IsPublic));
        Assert.Equal(65, types.Count(t => t.Namespace == "Scada.Data.Configurations.Config"));
        Assert.Equal(51, types.Count(t => t.Namespace == "Scada.Data.Configurations.Runtime"));
    }
}
