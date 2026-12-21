using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Scada.Core.Entities;

namespace Scada.Data.Configurations.Runtime;

public sealed class QualityInspectionItemConfiguration : IEntityTypeConfiguration<QualityInspectionItem>
{
    public void Configure(EntityTypeBuilder<QualityInspectionItem> entity)
    {
        entity.ToTable("QualityInspectionItem");
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Name).HasMaxLength(100).IsRequired();
        entity.Property(x => x.Unit).HasMaxLength(20).HasDefaultValue("");
        entity.Property(x => x.Instrument).HasMaxLength(100).HasDefaultValue("");
        entity.Property(x => x.Note).HasMaxLength(200).HasDefaultValue("");
        entity.HasIndex(x => new { x.InspectionId, x.Seq });
    }
}