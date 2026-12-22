using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Scada.Core.Entities;

namespace Scada.Data.Configurations.Runtime;

public sealed class TraceabilityMaterialConfiguration : IEntityTypeConfiguration<TraceabilityMaterialLot>, IEntityTypeConfiguration<TraceabilityMaterialBinding>
{
    public void Configure(EntityTypeBuilder<TraceabilityMaterialLot> entity)
    {
        entity.ToTable("TraceabilityMaterialLot");
        entity.HasKey(x => x.Id);
        entity.Property(x => x.LotNo).IsRequired().HasMaxLength(100);
        entity.Property(x => x.MaterialCode).IsRequired().HasMaxLength(100).HasDefaultValue("");
        entity.Property(x => x.MaterialName).IsRequired().HasMaxLength(200).HasDefaultValue("");
        entity.Property(x => x.Supplier).IsRequired().HasMaxLength(200).HasDefaultValue("");
        entity.Property(x => x.CreatedBy).IsRequired().HasMaxLength(100).HasDefaultValue("");
        entity.HasIndex(x => x.LotNo).IsUnique();
        entity.HasIndex(x => x.AreaId);
        entity.HasIndex(x => x.UpdatedTs);
    }

    public void Configure(EntityTypeBuilder<TraceabilityMaterialBinding> entity)
    {
        entity.ToTable("TraceabilityMaterialBinding");
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Sn).IsRequired().HasMaxLength(200);
        entity.Property(x => x.JobName).IsRequired().HasMaxLength(100).HasDefaultValue("");
        entity.Property(x => x.Unit).IsRequired().HasMaxLength(20).HasDefaultValue("");
        entity.Property(x => x.Operator).IsRequired().HasMaxLength(100).HasDefaultValue("");
        entity.Property(x => x.Source).IsRequired().HasMaxLength(20).HasDefaultValue("Manual");
        entity.Property(x => x.Note).IsRequired().HasMaxLength(500).HasDefaultValue("");
        entity.Property(x => x.CreatedBy).IsRequired().HasMaxLength(100).HasDefaultValue("");
        entity.HasIndex(x => new { x.Sn, x.BoundTs });
        entity.HasIndex(x => new { x.LotId, x.Sn });
        entity.HasIndex(x => new { x.LotId, x.BoundTs });
        entity.HasIndex(x => x.AreaId);
        entity.HasIndex(x => x.BoundTs);
    }
}