using Microsoft.Extensions.Options;
using Npgsql;
using Scada.Core.Options;
using Scada.Engine.History;

namespace ScadaHistoryBenchmark;

internal static class BackendFactory
{
    public const string PostgresEnv = "SCADA_HISTORY_BENCH_POSTGRES";
    public const string PostgresSampleTimestamp = "1.800e12 (2027-01-15T08:00:00Z)";
    public const long DefaultBenchmarkBaseTs = 1_800_000_000_000L;
    public const long DefaultSoakBaseTs = 1_900_000_000_000L;

    public static string? PostgresConnection => Environment.GetEnvironmentVariable(PostgresEnv);

    public static IOptions<ScadaSettings> SqliteOptions(string historyRoot, bool aggregationEnabled = false)
    {
        var settings = new ScadaSettings { HistoryRoot = historyRoot, ShiftTimeZone = "UTC", AggregationEnabled = aggregationEnabled };
        return Options.Create(settings);
    }

    public static PostgresHistoryBackend CreatePostgres(string connection, string? scratchRoot = null)
    {
        scratchRoot ??= Path.Combine(Path.GetTempPath(), "scada-history-bench-pg-" + Guid.NewGuid().ToString("N"));
        var settings = new ScadaSettings
        {
            HistoryRoot = Path.Combine(scratchRoot, "history"),
            BackupRoot = Path.Combine(scratchRoot, "backups"),
            HistoryArchiveRoot = Path.Combine(scratchRoot, "archive"),
            ShiftTimeZone = "UTC",
            AggregationEnabled = false
        };
        return new PostgresHistoryBackend(connection, Options.Create(settings));
    }

    public static async Task TruncatePostgresAsync(string connection, CancellationToken ct = default)
    {
        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync(ct);
        await using var truncate = new NpgsqlCommand("""
            TRUNCATE TABLE "HistoryValue", "Agg5Min", "AggHour", "PendingAggregation", "AggregateState", "HistoryAppliedBatch"
            """, db);
        await truncate.ExecuteNonQueryAsync(ct);
    }

    public static async Task<(int Major, string Version)> DetectPostgresAsync(string connection, CancellationToken ct = default)
    {
        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("SELECT current_setting('server_version_num')::int / 10000, current_setting('server_version')", db);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return (reader.GetInt32(0), reader.GetString(1));
    }

    public static string SqliteVersion
    {
        get
        {
            var assembly = typeof(Microsoft.Data.Sqlite.SqliteConnection).Assembly.GetName();
            return $"SQLite (Microsoft.Data.Sqlite {assembly.Version?.ToString() ?? "unknown"})";
        }
    }

    public static void TryDeleteDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try { Directory.Delete(path, true); } catch { /* SQLite 连接池可能延迟释放，临时目录留给系统清理 */ }
    }
}
