using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Scada.Core.Entities;

namespace Scada.Data.Configurations.Runtime;

public sealed class GatewayBatchTraceConfiguration : IEntityTypeConfiguration<GatewayBatchTrace>
{
    public void Configure(EntityTypeBuilder<GatewayBatchTrace> entity)
    {
        entity.ToTable("GatewayBatchTraces");
        entity.HasKey(x => new { x.GatewayId, x.StreamId, x.Sequence });
        entity.Property(x => x.Failure).HasMaxLength(500);
        entity.HasIndex(x => new { x.GatewayId, x.ReceivedTs });
    }
}

public sealed class GatewayStorageReportRowConfiguration : IEntityTypeConfiguration<GatewayStorageReportRow>
{
    public void Configure(EntityTypeBuilder<GatewayStorageReportRow> entity)
    {
        entity.ToTable("GatewayStorageReports");
        entity.HasKey(x => x.GatewayId);
        entity.Property(x => x.ReportJson).IsRequired();
    }
}