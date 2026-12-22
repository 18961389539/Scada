using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Data;
using Scada.Engine.Traceability;
using HistoryValue = Scada.Core.Models.HistoryValue;

namespace Scada.Engine.Tests;

public sealed class TraceabilityProductOverviewTests
{
    private sealed class TempScada : IAsyncDisposable
    {
        public string Root { get; }
        public string RuntimePath { get; }
        public IDbContextFactory<RuntimeDbContext> Runtime { get; }
        public IDbContextFactory<ConfigDbContext> Config { get; }
        private readonly SqliteConnection _configConnection;

        private TempScada(string root, SqliteConnection configConnection, string runtimePath,
            IDbContextFactory<RuntimeDbContext> runtime, IDbContextFactory<ConfigDbContext> config)
        {
            Root = root; _configConnection = configConnection; RuntimePath = runtimePath; Runtime = runtime; Config = config;
        }

        public static async Task<TempScada> CreateAsync()
        {
            var root = Path.Combine(Path.GetTempPath(), "scada-overview-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var configConnection = new SqliteConnection($"Data Source={Path.Combine(root, "scada.db")};Pooling=False");
            await configConnection.OpenAsync();
            var configFactory = new ConfigFactory(configConnection);
            await using (var config = configFactory.CreateDbContext())
                await config.Database.MigrateAsync();
            var runtimePath = Path.Combine(root, "runtime.db");
            var runtimeFactory = TestRuntime.Factory(runtimePath);
            return new TempScada(root, configConnection, runtimePath, runtimeFactory, configFactory);
        }

        public async ValueTask DisposeAsync()
        {
            await _configConnection.DisposeAsync();
            SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(Root)) Directory.Delete(Root, true); } catch { /* 文件句柄释放失败不影响断言 */ }
        }
    }

    private sealed class ConfigFactory(SqliteConnection connection) : IDbContextFactory<ConfigDbContext>
    {
        public ConfigDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite(connection).Options);
    }

    private sealed class FakeHistoryReader : IHistoryStreamReader
    {
        public List<HistoryValue> Samples { get; } = [];
        public bool Throw { get; set; }
        public IReadOnlyList<int> LastTagIds { get; private set; } = [];
        public long LastFrom { get; private set; }
        public long LastTo { get; private set; }

        public async IAsyncEnumerable<HistoryValue> ReadAsync(IReadOnlyCollection<int> tagIds, long from, long to,
            HistoryResolution resolution, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            LastTagIds = tagIds.ToArray(); LastFrom = from; LastTo = to;
            await Task.CompletedTask;
            if (Throw) throw new InvalidOperationException("history offline");
            foreach (var sample in Samples.Where(row => tagIds.Contains(row.TagId) && row.Ts >= from && row.Ts <= to))
                yield return sample;
        }
    }

    private static async Task<long> SeedCaptureAsync(IDbContextFactory<RuntimeDbContext> runtime, string sn, long ts)
    {
        await using var db = await runtime.CreateDbContextAsync();
        var record = new TraceabilityRecord
        {
            JobId = 1, JobName = "测试工站", AreaId = 1, CycleId = Guid.NewGuid(), Sn = sn, RawSn = sn,
            NormalizedSn = sn, Ts = ts, Outcome = TraceabilityOutcome.Passed, Acknowledged = true, JobRevision = 2,
            ValuesJson = JsonSerializer.Serialize(new[]
            {
                new TraceabilityValue("扭矩", 1, 12.5, "Nm", TraceabilityOutcome.Passed, ts),
                new TraceabilityValue("压力", 2, 100, "kN", TraceabilityOutcome.Passed, ts)
            })
        };
        db.TraceabilityRecords.Add(record);
        await db.SaveChangesAsync();
        return record.Id;
    }

    [Fact]
    public async Task OverviewBuildsCurvesFromHistoryAndFallsBackToCapturedValue()
    {
        await using var site = await TempScada.CreateAsync();
        var ts = 1_800_000_000_000L;
        const string sn = "CURVE-1";
        var recordId = await SeedCaptureAsync(site.Runtime, sn, ts);
        var history = new FakeHistoryReader();
        var samples = new[]
        {
            new HistoryValue(1, ts - 30_000, 10, TagQuality.Good),
            new HistoryValue(1, ts - 20_000, 11, TagQuality.Good),
            new HistoryValue(1, ts - 10_000, 999, TagQuality.Bad),
            new HistoryValue(1, ts - 5_000, 13, TagQuality.Good),
            new HistoryValue(1, ts, 12.5, TagQuality.Good),
            new HistoryValue(2, ts - 1_000, 50, TagQuality.Bad)
        };
        history.Samples.AddRange(samples);
        var service = new TraceabilityProductOverviewService(site.Runtime, site.Config, history);

        var overview = await service.GetOverviewAsync(sn, null, default, 60);
        Assert.True(overview.Found);
        Assert.Equal([1, 2], history.LastTagIds.OrderBy(x => x).ToArray());
        Assert.Equal(ts - 60_000, history.LastFrom);
        Assert.Equal(ts + 10_000, history.LastTo);
        Assert.Equal(recordId, overview.Stations.Single().Id);
        var curves = overview.TestData.Single().Curves;
        Assert.Equal(2, curves.Count);
        var torque = curves.Single(row => row.Name == "扭矩");
        Assert.Equal("History", torque.Source);
        Assert.Equal(4, torque.PointCount); // Bad 样本被剔除
        Assert.Equal(10, torque.Min);
        Assert.Equal(13, torque.Max);
        Assert.Equal(11.625, torque.Avg, 3);
        Assert.Equal(12.5, torque.CapturedValue);
        Assert.Equal([10, 11, 13, 12.5], torque.Points.Select(point => point.Value).ToArray());
        var pressure = curves.Single(row => row.Name == "压力");
        Assert.Equal("Capture", pressure.Source);
        Assert.Equal(1, pressure.PointCount);
        Assert.Equal(ts, pressure.Points.Single().Ts);
        Assert.Equal(100, pressure.Points.Single().Value);
        Assert.Equal(2, overview.Summary.CurveCount);

        // 历史不可用时不能阻断单件视图，回落到采集值单点。
        history.Throw = true;
        var fallback = await service.GetOverviewAsync(sn, null, default, 60);
        Assert.All(fallback.TestData.Single().Curves, curve => Assert.Equal("Capture", curve.Source));
        Assert.All(fallback.TestData.Single().Curves, curve => Assert.Equal(1, curve.PointCount));

        // 窗口参数被限制在 5~600 秒之间。
        await service.GetOverviewAsync(sn, null, default, 1);
        Assert.Equal(ts - 5_000, history.LastFrom);
    }

    [Fact]
    public async Task OverviewQueryAcrossOneMillionRecordsKeepsP95UnderOneSecond()
    {
        const int totalRecords = 1_000_000;
        const int stationsPerSn = 5;
        const string targetSn = "SN-000001";
        await using var site = await TempScada.CreateAsync();
        var baseTs = 1_800_000_000_000L;
        var insertWatch = Stopwatch.StartNew();
        await using (var connection = new SqliteConnection($"Data Source={site.RuntimePath};Pooling=False"))
        {
            await connection.OpenAsync();
            await using (var pragma = connection.CreateCommand())
            {
                pragma.CommandText = "PRAGMA synchronous=OFF; PRAGMA journal_mode=MEMORY; PRAGMA temp_store=MEMORY;";
                pragma.ExecuteNonQuery();
            }
            await using var transaction = await connection.BeginTransactionAsync();
            await using var command = connection.CreateCommand();
            command.Transaction = (SqliteTransaction)transaction;
            command.CommandText = """
                INSERT INTO TraceabilityRecord
                    (CycleId, JobId, AreaId, JobName, Sn, RawSn, NormalizedSn, SnPath, CycleNo, Ts,
                     SampledTs, ValuesJson, Outcome, Acknowledged, Simulated, JobRevision, SnSource, RunKind, OriginalRecordId)
                VALUES
                    ($cycle, 1, 1, $job, $sn, $sn, $sn, '', $cycleNo, $ts,
                     NULL, '[]', 1, 1, 0, 1, NULL, 0, NULL)
                """;
            var pCycle = command.Parameters.Add("$cycle", SqliteType.Text);
            var pJob = command.Parameters.Add("$job", SqliteType.Text);
            var pSn = command.Parameters.Add("$sn", SqliteType.Text);
            var pCycleNo = command.Parameters.Add("$cycleNo", SqliteType.Text);
            var pTs = command.Parameters.Add("$ts", SqliteType.Integer);
            command.Prepare();
            for (var i = 0; i < totalRecords; i++)
            {
                var snIndex = i / stationsPerSn;
                var station = i % stationsPerSn;
                pCycle.Value = new Guid(i + 1, 0, 0, new byte[8]).ToString();
                pJob.Value = "工站" + station;
                pSn.Value = $"SN-{snIndex:D6}";
                pCycleNo.Value = $"C-{station}";
                pTs.Value = baseTs + i;
                command.ExecuteNonQuery();
            }
            await transaction.CommitAsync();
        }
        insertWatch.Stop();
        await using (var db = await site.Runtime.CreateDbContextAsync())
            Assert.Equal(totalRecords, await db.TraceabilityRecords.CountAsync());

        var service = new TraceabilityProductOverviewService(site.Runtime, site.Config);
        var warmup = await service.GetOverviewAsync(targetSn, null, default, 60);
        Assert.True(warmup.Found);
        Assert.Equal(stationsPerSn, warmup.Stations.Count);
        Assert.Equal(stationsPerSn, warmup.Summary.RecordCount);

        var durations = new List<double>();
        for (var i = 0; i < 20; i++)
        {
            var watch = Stopwatch.StartNew();
            var overview = await service.GetOverviewAsync(targetSn, null, default, 60);
            watch.Stop();
            Assert.True(overview.Found);
            Assert.Equal(stationsPerSn, overview.Stations.Count);
            durations.Add(watch.Elapsed.TotalMilliseconds);
        }
        durations.Sort();
        var p95 = durations[(int)Math.Ceiling(0.95 * durations.Count) - 1];
        Assert.True(p95 < 1000,
            $"100 万条记录按 SN 精确查询 P95={p95:F1}ms 超过 1s（min={durations[0]:F1}ms, max={durations[^1]:F1}ms, 造数 {insertWatch.Elapsed.TotalSeconds:F1}s）");
        Assert.True(durations[0] < 1000, $"单次查询 {durations[0]:F1}ms 超过 1s");
    }
}