using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Scada.Core.Entities;

namespace Scada.Data.Configurations.Config;

public sealed class MaintenanceKnowledgeConfiguration : IEntityTypeConfiguration<MaintenanceKnowledge>
{
    public void Configure(EntityTypeBuilder<MaintenanceKnowledge> entity)
    {
        entity.ToTable("MaintenanceKnowledge");
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Title).IsRequired().HasMaxLength(200);
        entity.Property(x => x.Keywords).IsRequired().HasMaxLength(500);
        entity.Property(x => x.Cause).IsRequired().HasMaxLength(1000);
        entity.Property(x => x.Action).IsRequired().HasMaxLength(2000);
        entity.Property(x => x.Reference).IsRequired().HasMaxLength(500);
        entity.Property(x => x.UpdatedBy).IsRequired().HasMaxLength(100);
        entity.HasIndex(x => x.DeviceId);
        entity.HasIndex(x => x.RuleId);
        entity.HasIndex(x => x.Enabled);
    }
}