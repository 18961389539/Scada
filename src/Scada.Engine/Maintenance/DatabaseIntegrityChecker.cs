using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;

namespace Scada.Engine.Maintenance;

/// <summary>
/// 数据库完整性检查：对配置库、运行库与历史月/年库执行只读 PRAGMA quick_check(1)。
/// 只读连接不阻塞 WAL 写入，采集与历史写入在检查期间保持运行。
/// </summary>
public sealed class DatabaseIntegrityChecker(IOptions<ScadaSettings> options)
{
    private readonly ScadaSettings _settings = options.Value;

    public async Task<DatabaseIntegrityReport> CheckAsync(CancellationToken cancellationToken)
    {
        var started = DateTimeOffset.UtcNow;
        var sw = Stopwatch.StartNew();
        var targets = EnumerateTargets();
        var results = new List<IntegrityDatabaseResult>(targets.Count);
        foreach (var (name, path) in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(await Task.Run(() => CheckFile(name, path), cancellationToken));
        }
        sw.Stop();
        return new DatabaseIntegrityReport(started, results.All(x => x.Ok), sw.ElapsedMilliseconds, results);
    }

    public IReadOnlyList<(string Name, string Path)> EnumerateTargets()
    {
        var targets = new List<(string, string)>();
        AddIfFile(targets, "config", _settings.ConfigDbPath);
        AddIfFile(targets, "runtime", DataServiceCollectionExtensions.ResolveRuntimePath(_settings));
        try
        {
            if (!string.IsNullOrWhiteSpace(_settings.HistoryRoot) && Directory.Exists(_settings.HistoryRoot))
            {
                foreach (var path in Directory.EnumerateFiles(_settings.HistoryRoot, "*.db").Order(StringComparer.Ordinal))
                {
                    var file = Path.GetFileName(path);
                    if (!(file.StartsWith("raw_", StringComparison.OrdinalIgnoreCase) ||
                          file.StartsWith("agg_", StringComparison.OrdinalIgnoreCase))) continue;
                    targets.Add(("history:" + file, Path.GetFullPath(path)));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return targets;
    }

    private static void AddIfFile(List<(string Name, string Path)> targets, string name, string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path == ":memory:") return;
        try
        {
            var full = Path.GetFullPath(path);
            if (File.Exists(full)) targets.Add((name, full));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
    }

    public static IntegrityDatabaseResult CheckFile(string name, string path)
    {
        var sw = Stopwatch.StartNew();
        long bytes = 0;
        try { bytes = new FileInfo(path).Length; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        var problems = new List<string>();
        try
        {
            using var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False;Default Timeout=5");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA quick_check(1);";
            command.CommandTimeout = 30;
            var result = command.ExecuteScalar()?.ToString();
            if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
                problems.Add(string.IsNullOrWhiteSpace(result) ? "quick_check 未返回 ok" : result);
        }
        catch (SqliteException ex)
        {
            problems.Add(ex.Message);
        }
        catch (IOException ex)
        {
            problems.Add(ex.Message);
        }
        sw.Stop();
        return new IntegrityDatabaseResult(name, path, problems.Count == 0, bytes, sw.ElapsedMilliseconds, problems);
    }
}