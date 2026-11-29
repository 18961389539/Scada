using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Scada.Core.Entities;

namespace Scada.Data.Configurations.Config;

public sealed class DeviceAcquisitionPathConfiguration : IEntityTypeConfiguration<DeviceAcquisitionPath>
{
    public void Configure(EntityTypeBuilder<DeviceAcquisitionPath> entity)
    {
        entity.ToTable("DeviceAcquisitionPath");
        entity.HasKey(x => x.Id);
        entity.HasIndex(x => new { x.DeviceId, x.SortOrder }).IsUnique();
        entity.HasIndex(x => x.GatewayId);
        entity.HasIndex(x => x.ChannelId);
        entity.Property(x => x.Host).HasMaxLength(256);
        entity.Property(x => x.SerialPort).HasMaxLength(128);
        entity.Property(x => x.SortOrder).HasDefaultValue(1);
        entity.Property(x => x.Enabled).HasDefaultValue(true);
        entity.HasOne(x => x.Device).WithMany(x => x.AcquisitionPaths).HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne<AcquisitionGateway>().WithMany().HasForeignKey(x => x.GatewayId).OnDelete(DeleteBehavior.Restrict);
    }
}
