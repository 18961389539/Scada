using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Scada.Core.Entities;

namespace Scada.Data.Configurations.Runtime;

public sealed class CalcJobExecutionConfiguration : IEntityTypeConfiguration<CalcJobExecution>
{
    public void Configure(EntityTypeBuilder<CalcJobExecution> entity)
    {
        entity.ToTable("CalcJobExecutions");
        entity.HasIndex(x => new { x.JobId, x.Id });
        entity.Property(x => x.TerminationReason).HasMaxLength(32);
        entity.Property(x => x.PolicyVersion).HasMaxLength(128);
        entity.Property(x => x.ExecutorVersion).HasMaxLength(64);
        entity.Property(x => x.ErrorCode).HasMaxLength(64);
        entity.Property(x => x.CorrelationId).HasMaxLength(100);
        entity.HasIndex(x => x.CorrelationId);
    }
}
