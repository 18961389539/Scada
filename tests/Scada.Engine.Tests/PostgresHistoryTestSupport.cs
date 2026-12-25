using Microsoft.Extensions.Options;
using Npgsql;
using Scada.Core.Options;
using Scada.Engine.History;

namespace Scada.Engine.Tests;

/// <summary>共享同一 SCADA_TEST_POSTGRES 目标库的既有契约/迁移测试串行执行，避免 TRUNCATE/DROP 互相死锁。</summary>
[CollectionDefinition("postgres-shared", DisableParallelization = true)]
public sealed class PostgresSharedCollection;

/// <summary>P1-5 PostgreSQL 实库测试：每个用例创建独立数据库，结束后强制删除，互不污染。</summary>
internal sealed class PostgresTestDatabase : IAsyncDisposable
{
    public string Name { get; }
    public string ConnectionString { get; }
    private readonly string _adminConnectionString;

    private PostgresTestDatabase(string name, string connectionString, string adminConnectionString)
    {
        Name = name;
        ConnectionString = connectionString;
        _adminConnectionString = adminConnectionString;
    }

    public static string? BaseConnectionString => Environment.GetEnvironmentVariable("SCADA_TEST_POSTGRES");

    public static async Task<PostgresTestDatabase> CreateAsync(string prefix = "scada_p15")
    {
        var baseCs = BaseConnectionString;
        if (string.IsNullOrWhiteSpace(baseCs)) throw new InvalidOperationException("未设置 SCADA_TEST_POSTGRES");
        var builder = new NpgsqlConnectionStringBuilder(baseCs);
        var admin = new NpgsqlConnectionStringBuilder(baseCs) { Database = "postgres", Pooling = false };
        var name = $"{prefix}_{Guid.NewGuid():N}"[..Math.Min(prefix.Length + 1 + 16, 48)];
        await using (var connection = new NpgsqlConnection(admin.ConnectionString))
        {
            await connection.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", connection);
            await create.ExecuteNonQueryAsync();
        }
        var target = new NpgsqlConnectionStringBuilder(baseCs) { Database = name, Pooling = false };
        builder.Database = name;
        return new PostgresTestDatabase(name, target.ConnectionString, admin.ConnectionString);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            NpgsqlConnection.ClearPool(new NpgsqlConnection(ConnectionString));
            await using var connection = new NpgsqlConnection(_adminConnectionString);
            await connection.OpenAsync();
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{Name}\" WITH (FORCE)", connection);
            await drop.ExecuteNonQueryAsync();
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException or TimeoutException)
        {
            // 清理失败不影响测试结论；下一个用例使用独立库名。
        }
    }
}

internal static class PostgresHistoryTestSupport
{
    public static readonly DateTimeOffset FixedNow = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);

    public static ScadaSettings Settings(string root, Action<ScadaSettings>? configure = null)
    {
        var settings = new ScadaSettings
        {
            HistoryRoot = Path.Combine(root, "history"),
            BackupRoot = Path.Combine(root, "backups"),
            HistoryArchiveRoot = Path.Combine(root, "archive"),
            ShiftTimeZone = "UTC",
            AggregationEnabled = false
        };
        configure?.Invoke(settings);
        return settings;
    }

    public static PostgresHistoryBackend Backend(string connectionString, ScadaSettings settings, DateTimeOffset? now = null) =>
        new(connectionString, Options.Create(settings), clock: () => now ?? FixedNow);

    public static async Task<long> ScalarLongAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    public static async Task<string?> ScalarStringAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync() as string;
    }
}
