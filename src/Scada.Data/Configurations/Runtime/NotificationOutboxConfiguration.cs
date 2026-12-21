using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Scada.Core.Entities;
using Scada.Core.Scripting;
using Scada.Data.Infrastructure;

namespace Scada.Data.Configurations.Runtime;

// 由 OnModelCreating 机械拆出：一个实体一个配置类，避免多人同时编辑同一个巨型方法。
// 加载方式见 RuntimeDbContext.OnModelCreating 的 ApplyConfigurationsFromAssembly。
public sealed class NotificationOutboxConfiguration : IEntityTypeConfiguration<NotificationOutbox>
{
    public void Configure(EntityTypeBuilder<NotificationOutbox> entity)
    {
        entity.ToTable("NotificationOutbox");
        entity.HasKey(x => x.Id);
        entity.Property(x => x.DedupKey).IsRequired().HasMaxLength(120);
        entity.HasIndex(x => x.DedupKey).IsUnique();
        // 历史行在升级后 DeliveryKey 为 NULL（SQLite 唯一索引允许多个 NULL）；新行一律写入稳定投递标识。
        entity.Property(x => x.DeliveryKey).HasMaxLength(160);
        entity.HasIndex(x => x.DeliveryKey).IsUnique();
        entity.Property(x => x.Action).IsRequired().HasMaxLength(40);
        entity.Property(x => x.ConfirmedBy).HasMaxLength(100);
        entity.Property(x => x.Status).IsRequired().HasMaxLength(20);
        entity.Property(x => x.LastError).HasMaxLength(500);
        // 逻辑事件来源：从 AlarmEventOutbox.EventId 可反查该事件经路由生成的全部投递行。
        entity.Property(x => x.SourceEventId).HasMaxLength(80);
        entity.HasIndex(x => x.SourceEventId);
        entity.HasIndex(x => new { x.AlarmEventId, x.Action });
        entity.HasIndex(x => new { x.Status, x.NextAttemptTs });
        entity.HasOne<AlarmEvent>().WithMany().HasForeignKey(x => x.AlarmEventId).OnDelete(DeleteBehavior.Cascade);
    }
}
