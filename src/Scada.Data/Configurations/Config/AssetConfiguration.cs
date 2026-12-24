using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Scada.Core.Entities;
using Scada.Core.Scripting;
using Scada.Data.Infrastructure;

namespace Scada.Data.Configurations.Config;

// 由 OnModelCreating 机械拆出：一个实体一个配置类，避免多人同时编辑同一个巨型方法。
// 加载方式见 ConfigDbContext.OnModelCreating 的 ApplyConfigurationsFromAssembly。
public sealed class AssetConfiguration : IEntityTypeConfiguration<Asset>
{
    public void Configure(EntityTypeBuilder<Asset> entity)
    {
        entity.ToTable("Asset");
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Code).IsRequired().HasMaxLength(64);
        entity.HasIndex(x => x.Code).IsUnique();
        entity.Property(x => x.Name).IsRequired().HasMaxLength(100);
        entity.Property(x => x.Category).HasMaxLength(64).HasDefaultValue("");
        entity.Property(x => x.Model).HasMaxLength(128).HasDefaultValue("");
        entity.Property(x => x.Manufacturer).HasMaxLength(128).HasDefaultValue("");
        entity.Property(x => x.SerialNumber).HasMaxLength(128).HasDefaultValue("");
        entity.Property(x => x.Location).HasMaxLength(128).HasDefaultValue("");
        entity.Property(x => x.Description).HasMaxLength(500).HasDefaultValue("");
        entity.Property(x => x.UpdatedBy).HasMaxLength(100).HasDefaultValue("");
        entity.Property(x => x.Revision).HasDefaultValue(1L).IsConcurrencyToken();
        entity.HasIndex(x => x.AreaId);
        entity.HasIndex(x => x.DeviceId);
        entity.HasOne<Device>().WithMany().HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.SetNull);
    }
}
