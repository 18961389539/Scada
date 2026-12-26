using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Scada.Core.Entities;

namespace Scada.Data.Configurations.Runtime;

public sealed class TraceabilityManualRecordConfiguration : IEntityTypeConfiguration<TraceabilityManualRecord>
{
    public void Configure(EntityTypeBuilder<TraceabilityManualRecord> entity)
    {
        entity.ToTable("TraceabilityManualRecord");
        entity.HasKey(x => x.Id);
        entity.Property(x => x.JobName).IsRequired().HasMaxLength(100).HasDefaultValue("");
        entity.Property(x => x.Sn).IsRequired().HasMaxLength(200);
        entity.Property(x => x.RawSn).IsRequired().HasMaxLength(200).HasDefaultValue("");
        entity.Property(x => x.NormalizedSn).IsRequired().HasMaxLength(200).HasDefaultValue("");
        entity.Property(x => x.CycleNo).HasMaxLength(100);
        entity.Property(x => x.Source).IsRequired().HasMaxLength(20).HasDefaultValue("Manual");
        entity.Property(x => x.Reason).IsRequired().HasMaxLength(500);
        entity.Property(x => x.Status).IsRequired().HasMaxLength(20).HasDefaultValue(CorrectionApprovalStatuses.Approved);
        entity.Property(x => x.ApprovedBy).HasMaxLength(100);
        entity.Property(x => x.ApprovalNote).HasMaxLength(500);
        entity.Property(x => x.OperatorUserId).IsRequired().HasMaxLength(100).HasDefaultValue("");
        entity.Property(x => x.Operator).IsRequired().HasMaxLength(100).HasDefaultValue("");
        entity.HasIndex(x => new { x.Sn, x.Ts });
        entity.HasIndex(x => new { x.JobId, x.Ts });
        entity.HasIndex(x => new { x.AreaId, x.Ts });
        entity.HasIndex(x => x.OriginalRecordId);
        entity.HasIndex(x => x.AttemptId);
        entity.HasIndex(x => x.Status);
    }
}
