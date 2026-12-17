using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Scada.Core.Entities;

namespace Scada.Data.Configurations.Runtime;

public sealed class QualityDispositionConfiguration : IEntityTypeConfiguration<QualityDisposition>
{
    public void Configure(EntityTypeBuilder<QualityDisposition> entity)
    {
        entity.ToTable("QualityDisposition");
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Owner).HasMaxLength(100).HasDefaultValue("");
        entity.Property(x => x.Basis).HasMaxLength(500).HasDefaultValue("");
        entity.Property(x => x.OpenedBy).HasMaxLength(100).HasDefaultValue("");
        entity.Property(x => x.DecidedBy).HasMaxLength(100).HasDefaultValue("");
        entity.Property(x => x.ClosedBy).HasMaxLength(100).HasDefaultValue("");
        entity.Property(x => x.CloseNote).HasMaxLength(500).HasDefaultValue("");
        entity.HasIndex(x => new { x.InspectionId, x.Round }).IsUnique();
        entity.HasIndex(x => x.Status);
        entity.HasIndex(x => x.Owner);
    }
}

public sealed class QualityDispositionEventConfiguration : IEntityTypeConfiguration<QualityDispositionEvent>
{
    public void Configure(EntityTypeBuilder<QualityDispositionEvent> entity)
    {
        entity.ToTable("QualityDispositionEvent");
        entity.HasKey(x => x.Id);
        entity.Property(x => x.User).HasMaxLength(100).IsRequired();
        entity.Property(x => x.Action).HasMaxLength(40).IsRequired();
        entity.Property(x => x.Basis).HasMaxLength(500).HasDefaultValue("");
        entity.Property(x => x.Note).HasMaxLength(500).HasDefaultValue("");
        entity.HasIndex(x => new { x.DispositionId, x.Ts });
    }
}