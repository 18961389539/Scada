using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Scada.Core.Entities;

namespace Scada.Data.Configurations.Config;

public sealed class AlarmWorkOrderCandidateConfiguration : IEntityTypeConfiguration<AlarmWorkOrderCandidate>
{
    public void Configure(EntityTypeBuilder<AlarmWorkOrderCandidate> entity)
    {
        entity.ToTable("AlarmWorkOrderCandidate");
        entity.HasKey(x => x.Id);
        entity.Property(x => x.FaultCode).IsRequired().HasMaxLength(64);
        entity.Property(x => x.Title).IsRequired().HasMaxLength(200);
        entity.Property(x => x.Description).HasMaxLength(2000).HasDefaultValue("");
        entity.Property(x => x.Message).HasMaxLength(500).HasDefaultValue("");
        entity.Property(x => x.AlarmEventIdsJson).IsRequired().HasDefaultValue("[]");
        entity.Property(x => x.UpdatedBy).HasMaxLength(100).HasDefaultValue("");
        entity.Property(x => x.Revision).HasDefaultValue(1L).IsConcurrencyToken();
        entity.HasIndex(x => new { x.DeviceId, x.FaultCode, x.Status });
        entity.HasIndex(x => x.Status);
        entity.HasIndex(x => x.WorkOrderId);
    }
}
