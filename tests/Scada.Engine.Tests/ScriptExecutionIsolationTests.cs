using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Calculations;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Scripting;
using Scada.Data;
using Scada.Engine.Calculations;
using Scada.Engine.Realtime;

namespace Scada.Engine.Tests;

// 超时/进程退出时主采集与其他任务持续运行，错误可定位到脚本版本；发布记录审计与回退可复核。
public sealed class ScriptExecutionIsolationTests
{
    private static CSharpScriptHost Host(string workRoot, string cacheDirectory, int timeoutMs = 5000)
        => new(Options.Create(new CSharpScriptOptions
        {
            Enabled = true,
            WorkerPath = Path.Combine(AppContext.BaseDirectory, "ScriptWorker", "Scada.ScriptWorker.dll"),
            TimeoutMs = timeoutMs,
            WorkerCount = 1,
            CacheDirectory = cacheDirectory,
            WorkingDirectoryRoot = workRoot,
            PolicyVersion = "2026.12"
        }));

    private sealed class NoopWriter : ICalcTagWriter
    {
        public Task<string?> CheckIdentityAsync(CalcJob job, IReadOnlyCollection<int> writeTags, CancellationToken ct) => Task.FromResult<string?>(null);
        public Task<CalcWriteResult> WriteAsync(CalcJob job, int tagId, double value, Guid commandId, CancellationToken ct) => Task.FromResult(new CalcWriteResult(true));
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public required string DbPath;
        public required string WorkRoot;
        public required string CacheDir;
        public required CalcJobTests.FileFactory Factory;
        public required IDbContextFactory<RuntimeDbContext> Runtime;
        public required RealtimeCache Cache;
        public required RealtimeBus Bus;
        public required CSharpScriptHost Host;
        public required CalcJobEngine Engine;
        public required CalcJobConfiguration Configuration;

        public static async Task<Fixture> CreateAsync(int timeoutMs = 5000)
        {
            var dbPath = Path.Combine(Path.GetTempPath(), "csharp-isolation-" + Guid.NewGuid().ToString("N") + ".db");
            var workRoot = Path.Combine(Path.GetTempPath(), "csharp-isolation-work-" + Guid.NewGuid().ToString("N"));
            var cacheDir = Path.Combine(Path.GetTempPath(), "csharp-isolation-cache-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(workRoot);
            var factory = new CalcJobTests.FileFactory(dbPath);
            await using (var db = factory.CreateDbContext())
            {
                await db.Database.EnsureCreatedAsync();
                db.Devices.Add(new Device { Id = 7, Name = "plc", AreaId = Area.DefaultId });
                db.Tags.Add(new Tag { Id = 1, DeviceId = 7, Name = "input" });
                await db.SaveChangesAsync();
            }
            var runtime = TestRuntime.Factory(TestRuntime.Open());
            var cache = new RealtimeCache();
            var bus = new RealtimeBus();
            var host = Host(workRoot, cacheDir, timeoutMs);
            var engine = new CalcJobEngine(factory, new CalcJobTests.Snapshot(), cache, bus, new NoopWriter(),
                Options.Create(new ScadaSettings { ShiftTimeZone = "UTC", CalcStatePersistSec = 3600 }),
                NullLogger<CalcJobEngine>.Instance, runtime, csharp: host);
            var configuration = new CalcJobConfiguration(factory, runtime, engine);
            return new Fixture
            {
                DbPath = dbPath, WorkRoot = workRoot, CacheDir = cacheDir, Factory = factory, Runtime = runtime,
                Cache = cache, Bus = bus, Host = host, Engine = engine, Configuration = configuration
            };
        }

        public async ValueTask DisposeAsync()
        {
            try { Engine.Dispose(); } catch { }
            Host.Dispose();
            Bus.Dispose();
            SqliteConnectionClear();
            try { if (File.Exists(DbPath)) File.Delete(DbPath); } catch { }
            foreach (var directory in new[] { WorkRoot, CacheDir })
                try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); } catch { }
        }

        private static void SqliteConnectionClear() => Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition, int timeoutMs = 3000)
    {
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < timeoutMs)
        {
            if (await condition()) return;
            await Task.Delay(20);
        }
        Assert.True(await condition(), "condition was not met in time");
    }

    [Fact]
    public async Task TimeoutKeepsAcquisitionRunningAndErrorsLocateScriptVersion()
    {
        await using var f = await Fixture.CreateAsync(timeoutMs: 1500);
        var script = await f.Configuration.SaveAsync(null,
            new("timeout-script", CalcJobKind.CSharp, Script: "while (true) { }", ReadTags: "1", IntervalMs: 1000), 1, "admin", default);
        var accumulator = await f.Configuration.SaveAsync(null,
            new("flow", CalcJobKind.Accumulator, InputTagId: 1, Mode: AccumulatorMode.Flow, Factor: 1, IntervalMs: 200), 1, "admin", default);
        var now = ScadaTime.NowMs();
        f.Cache.Set(new TagValue(1, 21, TagQuality.Good, now));
        var started = Stopwatch.StartNew();
        await f.Engine.TickAsync(now);
        Assert.True(started.ElapsedMilliseconds < 400, $"TickAsync blocked for {started.ElapsedMilliseconds} ms");
        // 等第一拍已派生任务完成合并，第二拍才会重新调度同一任务。
        await Task.Delay(100);

        f.Cache.Set(new TagValue(1, 21, TagQuality.Good, now + 200));
        await f.Engine.TickAsync(now + 200);
        await WaitUntilAsync(async () =>
        {
            var statuses = await f.Engine.StatusAsync();
            return statuses.Single(x => x.JobId == accumulator.Id).Values.TryGetValue("total", out var total) && total > 0;
        });
        var mid = (await f.Engine.StatusAsync()).Single(x => x.JobId == script.Id);
        Assert.True(mid.IsRunning, "script should still be running while acquisition advances");
        await f.Engine.WaitForScriptsAsync();

        var failed = (await f.Engine.StatusAsync()).Single(x => x.JobId == script.Id);
        Assert.Equal(ScriptTerminationReasons.Timeout, failed.LastTerminationReason);
        Assert.Equal(script.PublishedRevision, failed.ScriptRevision);
        Assert.NotNull(failed.PublicationId);
        Assert.Contains($"脚本版本 v{script.PublishedRevision}", failed.LastError);
        Assert.NotEmpty(failed.PolicyVersion!);
        Assert.NotEmpty(failed.ExecutorVersion!);
        var timeoutRecord = (await f.Configuration.ExecutionsAsync(script.Id, 10, default)).First();
        Assert.False(timeoutRecord.Success);
        Assert.Equal(ScriptTerminationReasons.Timeout, timeoutRecord.TerminationReason);
        Assert.Equal(script.PublishedRevision, timeoutRecord.ScriptRevision);
        Assert.Equal(failed.PublicationId, timeoutRecord.PublicationId);
        Assert.True(timeoutRecord.ElapsedMs > 0);
        Assert.Contains($"脚本版本 v{script.PublishedRevision}", timeoutRecord.Error);

        // 发布修复版本：错误消失且执行记录关联到新脚本版本。
        var current = await f.Configuration.GetAsync(script.Id, default);
        var draft = await f.Configuration.SaveAsync(script.Id,
            new("timeout-script", CalcJobKind.CSharp, Script: "context.Output(\"answer\", context.Read(1) * 2);", ReadTags: "1", Revision: current!.Revision), 1, "admin", default);
        var published = await f.Configuration.PublishAsync(script.Id, draft.Revision, 1, "admin", default);
        f.Cache.Set(new TagValue(1, 21, TagQuality.Good, now + 5000));
        await f.Engine.TickAsync(now + 5000);
        await f.Engine.WaitForScriptsAsync();
        var recovered = (await f.Engine.StatusAsync()).Single(x => x.JobId == script.Id);
        Assert.Null(recovered.LastError);
        Assert.Equal(42, recovered.Values["answer"]);
        Assert.Equal(ScriptTerminationReasons.Completed, recovered.LastTerminationReason);
        Assert.Equal(published.PublishedRevision, recovered.ScriptRevision);
        var latest = (await f.Configuration.ExecutionsAsync(script.Id, 10, default)).First();
        Assert.True(latest.Success);
        Assert.Equal(ScriptTerminationReasons.Completed, latest.TerminationReason);
        Assert.Equal(published.PublishedRevision, latest.ScriptRevision);
        Assert.Equal(recovered.PublicationId, latest.PublicationId);
    }

    [Fact]
    public async Task WorkerExitKeepsAcquisitionRunningAndRecoversAfterRepublishing()
    {
        await using var f = await Fixture.CreateAsync(timeoutMs: 5000);
        var script = await f.Configuration.SaveAsync(null,
            new("exit-script", CalcJobKind.CSharp, Script: "while (true) { }", ReadTags: "1", IntervalMs: 1000), 1, "admin", default);
        var accumulator = await f.Configuration.SaveAsync(null,
            new("flow", CalcJobKind.Accumulator, InputTagId: 1, Mode: AccumulatorMode.Flow, Factor: 1, IntervalMs: 200), 1, "admin", default);
        var now = ScadaTime.NowMs();
        f.Cache.Set(new TagValue(1, 21, TagQuality.Good, now));
        await f.Engine.TickAsync(now);
        await WaitUntilAsync(() => Task.FromResult(Directory.GetDirectories(f.WorkRoot, "scada-script-*").Any()));
        var directory = Directory.GetDirectories(f.WorkRoot, "scada-script-*").Single();
        var pid = int.Parse(File.ReadAllText(Path.Combine(directory, "worker.pid")).Trim());
        using (var process = Process.GetProcessById(pid)) process.Kill(entireProcessTree: true);
        await f.Engine.WaitForScriptsAsync();

        var failed = (await f.Engine.StatusAsync()).Single(x => x.JobId == script.Id);
        Assert.Equal(ScriptTerminationReasons.WorkerExited, failed.LastTerminationReason);
        Assert.Equal(script.PublishedRevision, failed.ScriptRevision);
        Assert.Contains($"脚本版本 v{script.PublishedRevision}", failed.LastError);
        var record = (await f.Configuration.ExecutionsAsync(script.Id, 10, default)).First();
        Assert.Equal(ScriptTerminationReasons.WorkerExited, record.TerminationReason);
        Assert.Equal(script.PublishedRevision, record.ScriptRevision);
        Assert.Equal(failed.PublicationId, record.PublicationId);

        // 主采集/其他任务继续运行。
        f.Cache.Set(new TagValue(1, 21, TagQuality.Good, now + 200));
        await f.Engine.TickAsync(now + 200);
        await WaitUntilAsync(async () =>
        {
            var statuses = await f.Engine.StatusAsync();
            return statuses.Single(x => x.JobId == accumulator.Id).Values.TryGetValue("total", out var total) && total > 0;
        });

        var current = await f.Configuration.GetAsync(script.Id, default);
        var draft = await f.Configuration.SaveAsync(script.Id,
            new("exit-script", CalcJobKind.CSharp, Script: "context.Output(\"answer\", context.Read(1) * 2);", ReadTags: "1", Revision: current!.Revision), 1, "admin", default);
        var published = await f.Configuration.PublishAsync(script.Id, draft.Revision, 1, "admin", default);
        f.Cache.Set(new TagValue(1, 21, TagQuality.Good, now + 5000));
        await f.Engine.TickAsync(now + 5000);
        await f.Engine.WaitForScriptsAsync();
        var recovered = (await f.Engine.StatusAsync()).Single(x => x.JobId == script.Id);
        Assert.Null(recovered.LastError);
        Assert.Equal(42, recovered.Values["answer"]);
        Assert.Equal(ScriptTerminationReasons.Completed, recovered.LastTerminationReason);
        Assert.Equal(published.PublishedRevision, recovered.ScriptRevision);
    }

    [Fact]
    public async Task PublicationRecordsApproverLibrariesTimingAndRollbackResultCanBeVerified()
    {
        await using var f = await Fixture.CreateAsync();
        await f.Configuration.SaveLibraryAsync(null, new ScriptLibraryInput("Twice", "double Twice(double value) => value * 2;", 0), "admin", default);
        var job = await f.Configuration.SaveAsync(null,
            new("lib-script", CalcJobKind.CSharp, Script: "context.Output(\"answer\", Twice(context.Read(1)));", ReadTags: "1", Libraries: "Twice"), 1, "admin", default);
        var first = (await f.Configuration.PublicationsAsync(job.Id, default)).Single();
        Assert.Equal("admin", first.Approver);
        Assert.NotNull(first.ApprovedTs);
        Assert.True(first.CompileMs >= 0);
        Assert.Null(first.PreviousPublicationId);
        Assert.Null(first.PreviousGoodPublicationId);
        Assert.Contains("\"name\":\"Twice\"", first.LibraryVersions);
        Assert.Contains("\"sha256\":", first.LibraryVersions);
        var firstId = first.Id;

        var now = ScadaTime.NowMs();
        f.Cache.Set(new TagValue(1, 21, TagQuality.Good, now));
        await f.Engine.TickAsync(now);
        await f.Engine.WaitForScriptsAsync();
        var firstRun = (await f.Configuration.ExecutionsAsync(job.Id, 10, default)).First();
        Assert.True(firstRun.Success);
        Assert.Equal(ScriptTerminationReasons.Completed, firstRun.TerminationReason);
        Assert.Equal(firstId, firstRun.PublicationId);
        Assert.Equal(first.Revision, firstRun.ScriptRevision);
        Assert.Contains("\"name\":\"Twice\"", firstRun.LibraryVersions);
        Assert.NotEmpty(firstRun.PolicyVersion);
        Assert.NotEmpty(firstRun.ExecutorVersion);
        Assert.Equal(42, (await f.Engine.StatusAsync()).Single(x => x.JobId == job.Id).Values["answer"]);

        var current = await f.Configuration.GetAsync(job.Id, default);
        await f.Configuration.SaveAsync(job.Id,
            new("lib-script", CalcJobKind.CSharp, Script: "context.Output(\"answer\", Twice(context.Read(1)) + 1);", ReadTags: "1", Libraries: "Twice", Revision: current!.Revision), 1, "admin", default);
        var draft = await f.Configuration.GetAsync(job.Id, default);
        var v2 = await f.Configuration.PublishAsync(job.Id, draft!.Revision, 1, "admin", default, "supervisor");
        var publications = await f.Configuration.PublicationsAsync(job.Id, default);
        var second = publications.Single(x => x.Revision == v2.PublishedRevision);
        Assert.Equal("supervisor", second.Approver);
        Assert.NotNull(second.ApprovedTs);
        Assert.True(second.CompileMs >= 0);
        Assert.Equal(firstId, second.PreviousPublicationId);
        Assert.Equal(firstId, second.PreviousGoodPublicationId);
        Assert.Contains("\"name\":\"Twice\"", second.LibraryVersions);

        f.Cache.Set(new TagValue(1, 21, TagQuality.Good, now + 1000));
        await f.Engine.TickAsync(now + 1000);
        await f.Engine.WaitForScriptsAsync();
        Assert.Equal(43, (await f.Engine.StatusAsync()).Single(x => x.JobId == job.Id).Values["answer"]);

        var rolledBack = await f.Configuration.RollbackAsync(job.Id, firstId, v2.Revision, 1, "admin", default);
        var rollbackPublication = (await f.Configuration.PublicationsAsync(job.Id, default)).Single(x => x.Revision == rolledBack.PublishedRevision);
        Assert.Equal(second.Id, rollbackPublication.PreviousPublicationId);
        Assert.Contains("\"name\":\"Twice\"", rollbackPublication.LibraryVersions);
        Assert.Equal("admin", rollbackPublication.Approver);

        f.Cache.Set(new TagValue(1, 21, TagQuality.Good, now + 2000));
        await f.Engine.TickAsync(now + 2000);
        await f.Engine.WaitForScriptsAsync();
        var restored = (await f.Engine.StatusAsync()).Single(x => x.JobId == job.Id);
        Assert.Null(restored.LastError);
        Assert.Equal(42, restored.Values["answer"]);
        Assert.Equal(rolledBack.PublishedRevision, restored.ScriptRevision);
        var executions = await f.Configuration.ExecutionsAsync(job.Id, 10, default);
        Assert.Contains(executions, x => x.PublicationId == rollbackPublication.Id && x.ScriptRevision == rolledBack.PublishedRevision && x.Success && x.TerminationReason == ScriptTerminationReasons.Completed);
        Assert.Contains(executions, x => x.PublicationId == firstId && x.ScriptRevision == first.Revision && x.Success);
        Assert.Contains(executions, x => x.PublicationId == second.Id && x.ScriptRevision == second.Revision && x.Success);
    }
}
