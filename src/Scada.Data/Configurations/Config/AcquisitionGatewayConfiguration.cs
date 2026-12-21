using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Scada.Core.Entities;
using Scada.Core.Scripting;
using Scada.Data.Infrastructure;

namespace Scada.Data.Configurations.Config;

// 由 OnModelCreating 机械拆出：一个实体一个配置类，避免多人同时编辑同一个巨型方法。
// 加载方式见 ConfigDbContext.OnModelCreating 的 ApplyConfigurationsFromAssembly。
public sealed class AcquisitionGatewayConfiguration : IEntityTypeConfiguration<AcquisitionGateway>
{
    public void Configure(EntityTypeBuilder<AcquisitionGateway> entity)
    {
        entity.ToTable("AcquisitionGateway"); entity.HasKey(x => x.Id);
        entity.Property(x => x.Name).HasMaxLength(100).IsRequired(); entity.HasIndex(x => x.Name).IsUnique();
        entity.Property(x => x.TokenHash).HasMaxLength(64).IsRequired();
        entity.Property(x => x.AgentVersion).HasMaxLength(64); entity.Property(x => x.AppliedRevision).HasMaxLength(64);
        entity.Property(x => x.CapabilitiesJson).HasMaxLength(512).HasDefaultValue("[]");
        entity.Property(x => x.LastError).HasMaxLength(1000);
        entity.Property(x => x.PendingTokenHash).HasMaxLength(64);
        entity.Property(x => x.KeyRotationStartedBy).HasMaxLength(100);
        entity.Property(x => x.KeyRotationCompletedBy).HasMaxLength(100);
    }
}
