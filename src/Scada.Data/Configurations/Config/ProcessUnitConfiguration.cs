using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Scada.Core.Entities;

namespace Scada.Data.Configurations.Config;

public sealed class ProcessUnitConfiguration : IEntityTypeConfiguration<ProcessUnit>
{
    public void Configure(EntityTypeBuilder<ProcessUnit> entity)
    {
        entity.ToTable("ProcessUnit");
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Name).IsRequired().HasMaxLength(100);
        entity.Property(x => x.Description).HasMaxLength(200);
        entity.Property(x => x.EquipmentModulesJson).IsRequired().HasMaxLength(4000);
        entity.Property(x => x.UpdatedBy).IsRequired().HasMaxLength(100);
        entity.Property(x => x.Revision).HasDefaultValue(1L).IsConcurrencyToken();
        entity.HasIndex(x => new { x.AreaId, x.Name }).IsUnique();
        entity.HasOne<Area>().WithMany().HasForeignKey(x => x.AreaId).OnDelete(DeleteBehavior.Restrict);
    }
}
