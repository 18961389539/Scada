using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Scada.Core.Entities;
using Scada.Core.Scripting;
using Scada.Data.Infrastructure;

namespace Scada.Data.Configurations.Runtime;

// 由 OnModelCreating 机械拆出：一个实体一个配置类，避免多人同时编辑同一个巨型方法。
// 加载方式见 RuntimeDbContext.OnModelCreating 的 ApplyConfigurationsFromAssembly。
public sealed class CalcJobStateConfiguration : IEntityTypeConfiguration<CalcJobState>
{
    public void Configure(EntityTypeBuilder<CalcJobState> entity)
    {
        entity.ToTable("CalcJobStates");
        entity.HasKey(x => x.JobId);
        entity.Property(x => x.TaskState).HasMaxLength(32);
        entity.Property(x => x.LastTerminationReason).HasMaxLength(32);
        entity.Property(x => x.ErrorCode).HasMaxLength(64);
        entity.Property(x => x.CorrelationId).HasMaxLength(100);
        entity.HasIndex(x => x.JobId);
    }
}
