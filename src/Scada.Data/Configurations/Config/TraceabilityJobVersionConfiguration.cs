using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Scada.Core.Entities;

namespace Scada.Data.Configurations.Config;

public sealed class TraceabilityJobVersionConfiguration : IEntityTypeConfiguration<TraceabilityJobVersion>
{
    public void Configure(EntityTypeBuilder<TraceabilityJobVersion> entity)
    {
        entity.ToTable("TraceabilityJobVersion");
        entity.HasKey(x => new { x.JobId, x.Revision });
        entity.Property(x => x.SnapshotJson).IsRequired().HasDefaultValue("{}");
        entity.Property(x => x.CreatedBy).IsRequired().HasMaxLength(100).HasDefaultValue("");
        entity.HasIndex(x => new { x.JobId, x.CreatedTs });
    }
}