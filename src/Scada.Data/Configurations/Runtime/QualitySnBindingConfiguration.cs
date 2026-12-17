using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Scada.Core.Entities;

namespace Scada.Data.Configurations.Runtime;

public sealed class QualitySnBindingConfiguration : IEntityTypeConfiguration<QualitySnBinding>
{
    public void Configure(EntityTypeBuilder<QualitySnBinding> entity)
    {
        entity.ToTable("QualitySnBinding");
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Sn).IsRequired().HasMaxLength(200);
        entity.Property(x => x.BatchNo).HasMaxLength(100).HasDefaultValue("");
        entity.Property(x => x.Product).HasMaxLength(100).HasDefaultValue("");
        entity.Property(x => x.Source).HasMaxLength(20).HasDefaultValue("Manual");
        entity.Property(x => x.CreatedBy).HasMaxLength(100).HasDefaultValue("");
        entity.HasIndex(x => x.Sn).IsUnique();
        entity.HasIndex(x => x.AreaId);
        entity.HasIndex(x => x.BatchNo);
    }
}