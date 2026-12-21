using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Scada.Core.Entities;
using Scada.Core.Scripting;
using Scada.Data.Infrastructure;

namespace Scada.Data.Configurations.Runtime;

// 由 OnModelCreating 机械拆出：一个实体一个配置类，避免多人同时编辑同一个巨型方法。
// 加载方式见 RuntimeDbContext.OnModelCreating 的 ApplyConfigurationsFromAssembly。
public sealed class TraceabilityAttemptConfiguration : IEntityTypeConfiguration<TraceabilityAttempt>, IEntityTypeConfiguration<TraceabilityScanEvent>
{
    public void Configure(EntityTypeBuilder<TraceabilityAttempt> entity)
    {
        entity.ToTable("TraceabilityAttempt"); entity.HasKey(x => x.Id);
        entity.Property(x => x.JobName).IsRequired().HasMaxLength(100).HasDefaultValue("");
        entity.Property(x => x.Sn).HasMaxLength(200);
        entity.Property(x => x.RawSn).IsRequired().HasMaxLength(200).HasDefaultValue("");
        entity.Property(x => x.NormalizedSn).IsRequired().HasMaxLength(200).HasDefaultValue("");
        entity.Property(x => x.SnPath).IsRequired().HasMaxLength(20).HasDefaultValue("");
        entity.Property(x => x.CycleNo).IsRequired().HasMaxLength(100).HasDefaultValue("");
        entity.Property(x => x.Reason).IsRequired().HasMaxLength(500).HasDefaultValue("");
        entity.Property(x => x.Error).HasMaxLength(1000);
        entity.HasIndex(x => x.JobId).IsUnique().HasFilter("\"ClosedTs\" IS NULL");
        entity.HasIndex(x => new { x.JobId, x.StartedTs });
        entity.HasIndex(x => new { x.FailureKind, x.StartedTs });
        entity.HasIndex(x => new { x.Sn, x.StartedTs });
        entity.HasIndex(x => new { x.AreaId, x.StartedTs });
        entity.HasIndex(x => x.DeviceId);
        entity.HasIndex(x => x.DuplicateOfRecordId);
        entity.HasIndex(x => new { x.JobId, x.CycleNo, x.StartedTs });
        entity.HasIndex(x => x.RetryOfRecordId);
        entity.HasIndex(x => x.RecordId);
    }

    public void Configure(EntityTypeBuilder<TraceabilityScanEvent> entity)
    {
        entity.ToTable("TraceabilityScanEvent"); entity.HasKey(x => x.Id);
        entity.Property(x => x.JobName).IsRequired().HasMaxLength(100).HasDefaultValue("");
        entity.Property(x => x.Sn).IsRequired().HasMaxLength(200);
        entity.Property(x => x.CycleNo).HasMaxLength(100);
        entity.Property(x => x.Detail).HasMaxLength(500);
        entity.HasIndex(x => new { x.Sn, x.Ts });
        entity.HasIndex(x => new { x.JobId, x.Ts });
        entity.HasIndex(x => new { x.AreaId, x.Ts });
    }
}
