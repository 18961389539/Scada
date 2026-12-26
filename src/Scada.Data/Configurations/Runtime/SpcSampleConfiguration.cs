using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Scada.Core.Entities;
using Scada.Core.Scripting;
using Scada.Data.Infrastructure;

namespace Scada.Data.Configurations.Runtime;

// 由 OnModelCreating 机械拆出：一个实体一个配置类，避免多人同时编辑同一个巨型方法。
// 加载方式见 RuntimeDbContext.OnModelCreating 的 ApplyConfigurationsFromAssembly。
public sealed class SpcSampleConfiguration : IEntityTypeConfiguration<SpcSample>
{
    public void Configure(EntityTypeBuilder<SpcSample> entity)
    {
        entity.ToTable("SpcSample");
        entity.HasKey(x => x.Id);
        entity.Property(x => x.ValuesJson).IsRequired().HasMaxLength(4000).HasDefaultValue("[]");
        entity.Property(x => x.RuleCodes).IsRequired().HasMaxLength(200).HasDefaultValue("");
        entity.Property(x => x.RuleSetHash).IsRequired().HasMaxLength(64).HasDefaultValue("");
        entity.HasIndex(x => new { x.ChartId, x.Ts });
        entity.HasIndex(x => new { x.ChartId, x.Revision, x.Ts });
    }
}
