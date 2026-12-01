using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Scada.Core.Entities;

namespace Scada.Data.Configurations.Config;

public sealed class ProcessScreenFolderConfiguration : IEntityTypeConfiguration<ProcessScreenFolder>
{
    public void Configure(EntityTypeBuilder<ProcessScreenFolder> entity)
    {
        entity.ToTable("ProcessScreenFolder");
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Name).IsRequired().HasMaxLength(80);
        entity.Property(x => x.Revision).HasDefaultValue(1L).IsConcurrencyToken();
        entity.HasIndex(x => new { x.AreaId, x.ParentId, x.Name }).IsUnique();
        entity.HasOne<Area>().WithMany().HasForeignKey(x => x.AreaId).OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<ProcessScreenFolder>().WithMany().HasForeignKey(x => x.ParentId).OnDelete(DeleteBehavior.Restrict);
    }
}
