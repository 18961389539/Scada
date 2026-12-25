using Scada.Core.Interfaces;

namespace Scada.Engine.History;

public partial class SqliteHistoryBackend
{
    public HistoryBackendCapabilities Capabilities { get; } = new(
        ProviderId: "sqlite",
        SupportsRaw: true,
        SupportsFiveMinuteAggregates: true,
        SupportsHourAggregates: true,
        SupportsRetentionPreview: true,
        SupportsArchive: true,
        SupportsBackupPacking: true,
        SupportsReplication: true,
        SupportsIdempotentBatchWrite: true,
        SupportsCompression: false,
        SupportsPartitioning: true,
        SupportsConcurrentQueries: false);
}
