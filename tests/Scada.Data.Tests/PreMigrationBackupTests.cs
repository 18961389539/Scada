using Microsoft.Data.Sqlite;
using Scada.Core.Options;
using Scada.Data;

namespace Scada.Data.Tests;

/// <summary>
/// 迁移前备份不只覆盖配置库：运行库与按月分文件的历史库在有待应用迁移时也要留下可读的回滚点，
/// 备份保留按“库/文件名”分别计数，互不挤占。
/// </summary>
public sealed class PreMigrationBackupTests
{
    [Fact]
    public void RuntimeBackupIsReadableAndPrunedPerPrefix()
    {
        using var root = new TempRoot();
        var runtimePath = root.Path("runtime.db");
        CreateMarkerDb(runtimePath, "before-runtime-upgrade");
        var settings = new ScadaSettings { BackupRoot = root.Path("backups"), HistoryRoot = root.Path("history") };

        for (var i = 0; i < DatabaseInitializer.PreMigrationBackupCount + 1; i++)
            Assert.NotNull(DatabaseInitializer.BackupRuntimeBeforeMigration(settings, runtimePath, ["20261220120000_Test"], null));

        var backups = Directory.GetFiles(root.Path("backups"), "pre-migrate-runtime-*.db");
        Assert.Equal(DatabaseInitializer.PreMigrationBackupCount, backups.Length);
        Assert.Contains(backups, path => ReadMarker(path) == "before-runtime-upgrade");

        // 没有待应用迁移、或运行库尚不存在（新装）时不制造空备份。
        Assert.Null(DatabaseInitializer.BackupRuntimeBeforeMigration(settings, runtimePath, [], null));
        Assert.Null(DatabaseInitializer.BackupRuntimeBeforeMigration(settings, root.Path("missing.db"), ["m"], null));
    }

    [Fact]
    public void HistoryBackupUsesPerFilePrefixAndFallsBackToDataBackupsDirectory()
    {
        using var root = new TempRoot();
        var historyRoot = root.Path("history");
        Directory.CreateDirectory(historyRoot);
        var historyPath = Path.Combine(historyRoot, "raw_202610.db");
        CreateMarkerDb(historyPath, "before-history-upgrade");
        // BackupRoot 留空时回退到数据目录下的 backups（历史库目录的同级），避免写进 history/ 被备份包当成历史文件。
        var settings = new ScadaSettings { HistoryRoot = historyRoot, BackupRoot = "" };

        var backup = DatabaseInitializer.BackupHistoryBeforeMigration(settings, historyPath, ["m1", "m2"], null);

        Assert.NotNull(backup);
        Assert.Equal(root.Path("backups"), Path.GetDirectoryName(backup));
        Assert.StartsWith("pre-migrate-history-raw_202610-", Path.GetFileName(backup));
        Assert.Equal("before-history-upgrade", ReadMarker(backup));
        Assert.Null(DatabaseInitializer.BackupHistoryBeforeMigration(settings, historyPath, [], null));
        Assert.Null(DatabaseInitializer.BackupHistoryBeforeMigration(settings, Path.Combine(historyRoot, "raw_202611.db"), ["m"], null));
    }

    private static void CreateMarkerDb(string path, string value)
    {
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE Marker(Value TEXT); INSERT INTO Marker VALUES ($value);";
        command.Parameters.AddWithValue("$value", value);
        command.ExecuteNonQuery();
    }

    private static string? ReadMarker(string path)
    {
        using var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Value FROM Marker";
        return command.ExecuteScalar() as string;
    }
}