using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Scada.Core.Entities;

namespace Scada.Data.Configurations.Config;

public sealed class DeviceDependencyConfiguration : IEntityTypeConfiguration<DeviceDependency>
{
    public void Configure(EntityTypeBuilder<DeviceDependency> entity)
    {
        entity.ToTable("DeviceDependency");
        entity.HasKey(x => x.Id);
        entity.HasIndex(x => new { x.UpstreamDeviceId, x.DownstreamDeviceId }).IsUnique();
        entity.Property(x => x.Relation).IsRequired().HasMaxLength(64);
        entity.Property(x => x.Note).IsRequired().HasMaxLength(500);
        entity.Property(x => x.UpdatedBy).IsRequired().HasMaxLength(100);
    }
}