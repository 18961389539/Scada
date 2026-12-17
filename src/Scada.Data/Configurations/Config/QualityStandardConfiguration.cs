using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Scada.Core.Entities;

namespace Scada.Data.Configurations.Config;

public sealed class QualityStandardConfiguration : IEntityTypeConfiguration<QualityStandard>
{
    public void Configure(EntityTypeBuilder<QualityStandard> entity)
    {
        entity.ToTable("QualityStandard");
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Name).IsRequired().HasMaxLength(100);
        entity.Property(x => x.Description).HasMaxLength(500).HasDefaultValue("");
        entity.Property(x => x.CreatedBy).HasMaxLength(100).HasDefaultValue("");
        entity.Property(x => x.UpdatedBy).HasMaxLength(100).HasDefaultValue("");
        entity.Property(x => x.Revision).IsConcurrencyToken();
        entity.HasIndex(x => new { x.ProductId, x.ProcessUnitId, x.Version }).IsUnique();
        entity.HasIndex(x => new { x.ProductId, x.ProcessUnitId, x.Status });
        entity.HasOne<ProductionProduct>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<ProcessUnit>().WithMany().HasForeignKey(x => x.ProcessUnitId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class QualityStandardItemConfiguration : IEntityTypeConfiguration<QualityStandardItem>
{
    public void Configure(EntityTypeBuilder<QualityStandardItem> entity)
    {
        entity.ToTable("QualityStandardItem");
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Name).IsRequired().HasMaxLength(100);
        entity.Property(x => x.Unit).HasMaxLength(20).HasDefaultValue("");
        entity.Property(x => x.Method).HasMaxLength(50).HasDefaultValue("");
        entity.Property(x => x.Description).HasMaxLength(200).HasDefaultValue("");
        entity.HasIndex(x => new { x.StandardId, x.Seq }).IsUnique();
        entity.HasOne<QualityStandard>().WithMany().HasForeignKey(x => x.StandardId).OnDelete(DeleteBehavior.Cascade);
    }
}