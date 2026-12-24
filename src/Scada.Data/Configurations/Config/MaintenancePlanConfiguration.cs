using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Scada.Core.Entities;

namespace Scada.Data.Configurations.Config;

// 由 OnModelCreating 机械拆出：一个实体一个配置类，避免多人同时编辑同一个巨型方法。
// 加载方式见 ConfigDbContext.OnModelCreating 的 ApplyConfigurationsFromAssembly。
public sealed class MaintenancePlanConfiguration : IEntityTypeConfiguration<MaintenancePlan>
{
    public void Configure(EntityTypeBuilder<MaintenancePlan> entity)
    {
        entity.ToTable("MaintenancePlan");
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Title).IsRequired().HasMaxLength(200);
        entity.Property(x => x.Owner).HasMaxLength(100).HasDefaultValue("");
        entity.Property(x => x.UpdatedBy).HasMaxLength(100).HasDefaultValue("");
        entity.Property(x => x.Revision).HasDefaultValue(1L).IsConcurrencyToken();
        entity.HasIndex(x => x.AssetId);
        entity.HasIndex(x => new { x.AssetId, x.NextDueTs });
        entity.HasOne<Asset>().WithMany().HasForeignKey(x => x.AssetId).OnDelete(DeleteBehavior.Cascade);
    }
}
