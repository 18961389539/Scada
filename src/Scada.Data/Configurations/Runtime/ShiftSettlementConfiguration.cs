using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Scada.Core.Entities;

namespace Scada.Data.Configurations.Runtime;

public sealed class ShiftSettlementConfiguration : IEntityTypeConfiguration<ShiftSettlement>
{
    public void Configure(EntityTypeBuilder<ShiftSettlement> entity)
    {
        entity.ToTable("ShiftSettlements");
        entity.HasKey(x => x.Id);
        entity.Property(x => x.ShiftKey).HasMaxLength(40);
        entity.Property(x => x.ShiftStarts).HasMaxLength(100);
        entity.Property(x => x.TimeZoneId).HasMaxLength(100);
        entity.Property(x => x.FormulaHash).HasMaxLength(64);
        entity.Property(x => x.InputDigest).HasMaxLength(64);
        entity.Property(x => x.SettledBy).HasMaxLength(100);
        entity.Property(x => x.Note).HasMaxLength(500);
        entity.HasIndex(x => new { x.JobId, x.ShiftKey, x.SettledAtTs });
        entity.HasIndex(x => new { x.JobId, x.TimeZoneId, x.CalendarVersion, x.FormulaVersion });
    }
}
