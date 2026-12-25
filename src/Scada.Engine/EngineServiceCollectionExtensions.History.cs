using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Scada.Core.Interfaces;
using Scada.Core.Options;
using Scada.Engine.History;
using Scada.Engine.Health;

namespace Scada.Engine;

public static partial class EngineServiceCollectionExtensions
{
    private static IServiceCollection AddScadaHistory(this IServiceCollection services)
    {
        // 历史分层与容量治理：保留策略 / 归档库 / 查询计划器 / 分层视图。均为无状态或文件驱动的单例。
        services.AddSingleton<IHistoryRetentionPolicy, ConfigurableHistoryRetentionPolicy>();
        // 归档服务随历史后端切换：SQLite 用 ZIP+SQLite 归档，PostgreSQL 用月分区压缩归档适配器。
        services.AddSingleton<IHistoryArchive>(sp =>
        {
            var configuration = sp.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>();
            if (string.Equals(configuration["History:Backend"], "postgresql", StringComparison.OrdinalIgnoreCase))
                return ((PostgresHistoryBackend)sp.GetRequiredService<IHistoryBackend>()).Archive;
            return new SqliteHistoryArchive(
                sp.GetRequiredService<Scada.Data.Infrastructure.IHistoryDbFactory>(),
                sp.GetRequiredService<IOptions<ScadaSettings>>(),
                sp.GetRequiredService<IHistoryRetentionPolicy>(),
                sp.GetService<ILogger<SqliteHistoryArchive>>());
        });
        services.AddSingleton<IHistoryQueryPlanner, SqliteHistoryQueryPlanner>();
        services.AddSingleton(sp => new HistoryTierService(
            sp.GetRequiredService<IOptions<ScadaSettings>>(),
            sp.GetRequiredService<IHistoryBackend>(),
            sp.GetRequiredService<IHistoryArchive>(),
            sp.GetRequiredService<IHistoryRetentionPolicy>(),
            sp.GetService<IRealtimeCache>()));

        // INodeRole is resolved lazily: HaCoordinator implements it and depends on IHistoryBackend,
        // so injecting the role into HistoryStore here would form a constructor cycle.
        services.AddSingleton<HistoryStore>(sp => new HistoryStore(
            sp.GetRequiredService<Scada.Data.Infrastructure.IHistoryDbFactory>(),
            sp.GetRequiredService<IOptions<ScadaSettings>>(),
            sp.GetService<ILogger<SqliteHistoryBackend>>(),
            role: null,
            services: sp,
            archive: sp.GetRequiredService<IHistoryArchive>(),
            policy: sp.GetRequiredService<IHistoryRetentionPolicy>()));
        // 默认 SQLite 月库；History:Backend=postgresql 时显式切换到可选后端，保持原接口不变。
        // 连接串属于部署密钥：由 Secret Provider 注入 History:PostgresConnectionString，不写进仓库。
        services.AddSingleton<IHistoryBackend>(sp =>
        {
            var configuration = sp.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>();
            if (!string.Equals(configuration["History:Backend"], "postgresql", StringComparison.OrdinalIgnoreCase))
                return sp.GetRequiredService<HistoryStore>();
            const string connectionKey = "History:PostgresConnectionString";
            var connectionString = configuration[connectionKey];
            if (string.IsNullOrWhiteSpace(connectionString))
                throw new InvalidOperationException("History:Backend=postgresql 时必须配置 History:PostgresConnectionString（建议经 Secret Provider 提供）");
            return new PostgresHistoryBackend(connectionString, sp.GetRequiredService<IOptions<ScadaSettings>>(),
                sp.GetService<ILogger<PostgresHistoryBackend>>());
        });
        services.AddSingleton<IHistoryStore>(sp => sp.GetRequiredService<IHistoryBackend>());
        services.AddSingleton<IGatewayHistoryWriter>(sp => sp.GetRequiredService<IHistoryBackend>());
        services.AddSingleton<IHistoryStreamReader>(sp => sp.GetRequiredService<IHistoryBackend>());
        services.AddSingleton(sp =>
        {
            var s = sp.GetRequiredService<IOptions<ScadaSettings>>().Value;
            Directory.CreateDirectory(s.HistoryRoot);
            var path = Path.Combine(s.HistoryRoot, HistoryLossLog.FileName);
            return new HistoryLossLog(path, () => DateTimeOffset.UtcNow.AddMonths(-Math.Max(s.HistoryRetentionMonths, 1)).ToUnixTimeMilliseconds());
        });
        services.AddSingleton(sp =>
        {
            var s = sp.GetRequiredService<IOptions<ScadaSettings>>().Value;
            Directory.CreateDirectory(s.HistoryRoot);
            return new HistoryQuarantineStore(s.HistoryRoot);
        });
        services.AddSingleton<HistoryQueryService>();
        services.AddSingleton<TrendDriftService>();
        services.AddSingleton(sp =>
        {
            var s = sp.GetRequiredService<IOptions<ScadaSettings>>().Value;
            return new HistorySpool(s.HistoryRoot, s.HistorySpoolMaxBytes, s.HistorySpoolSegmentBytes,
                s.HistorySpoolMinFreeMb, s.HistorySpoolDropOldestOnFull,
                lossLog: sp.GetRequiredService<HistoryLossLog>(),
                quarantine: sp.GetRequiredService<HistoryQuarantineStore>(),
                maxBatchBytes: Math.Max(256, s.HistorySpoolMaxBatchBytes),
                logger: sp.GetService<ILogger<HistorySpool>>());
        });
        services.AddSingleton<HistoryWriterService>();
        services.AddSingleton<HistoryQuarantineService>();
        services.AddSingleton<IHealthContributor, PostgresHistoryHealth>();
        return services;
    }
}
