using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Scada.Core.Entities;

namespace Scada.Data.Configurations.Runtime;

public sealed class ProductionBatchConfiguration : IEntityTypeConfiguration<ProductionBatch>
{
    public void Configure(EntityTypeBuilder<ProductionBatch> entity)
    {
        entity.ToTable("ProductionBatches");
        entity.HasIndex(x => x.BatchNumber).IsUnique();
        entity.HasIndex(x => x.Status);
        entity.HasIndex(x => x.StartedTs);
        entity.HasIndex(x => new { x.UnitId, x.Status });
        entity.HasIndex(x => new { x.RecipeId, x.RecipeVersion });
        entity.HasIndex(x => x.UnitId)
            .HasDatabaseName("IX_ProductionBatches_UnitId_InFlight")
            .IsUnique()
            .HasFilter("Status IN (0, 1)");
        entity.Property(x => x.BatchNumber).HasMaxLength(100);
        entity.Property(x => x.UnitName).HasMaxLength(100);
        entity.Property(x => x.ProductName).HasMaxLength(100);
        entity.Property(x => x.RecipeName).HasMaxLength(100);
        entity.Property(x => x.SequenceName).HasMaxLength(100);
        entity.Property(x => x.KeyPointMappingVersion).HasMaxLength(64);
        entity.Property(x => x.StartedBy).HasMaxLength(100);
        entity.Property(x => x.Message).HasMaxLength(1000);
        entity.Property(x => x.QuantityReconciledBy).HasMaxLength(100);
        entity.Property(x => x.QuantityNote).HasMaxLength(500);
        entity.Property(x => x.ReviewResult).HasMaxLength(32);
        entity.Property(x => x.ReviewNote).HasMaxLength(500);
        entity.Property(x => x.ReviewedBy).HasMaxLength(100);
    }
}
