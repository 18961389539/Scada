using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Scada.Core.Entities;

namespace Scada.Data.Configurations.Runtime;

public sealed class ReportJobConfiguration : IEntityTypeConfiguration<ReportJob>
{
    public void Configure(EntityTypeBuilder<ReportJob> entity)
    {
        entity.ToTable("ReportJobs");
        entity.HasIndex(x => new { x.Status, x.RequestedTs });
        entity.HasIndex(x => new { x.TemplateId, x.RequestedTs });
        entity.Property(x => x.TemplateName).HasMaxLength(100);
        entity.Property(x => x.PeriodKey).HasMaxLength(64);
        entity.Property(x => x.Trigger).HasMaxLength(32);
        entity.Property(x => x.RequestedBy).HasMaxLength(100);
        entity.Property(x => x.Stage).HasMaxLength(32);
        entity.Property(x => x.Error).HasMaxLength(500);
        entity.Property(x => x.RevisionReason).HasMaxLength(500);
    }
}
