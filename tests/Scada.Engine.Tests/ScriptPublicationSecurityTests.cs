using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Scripting;
using Scada.Data;
using Scada.Engine.Calculations;
using Scada.Engine.Realtime;

namespace Scada.Engine.Tests;

public sealed class ScriptPublicationSecurityTests
{
    private sealed class NoopWriter : ICalcTagWriter
    {
        public Task<string?> CheckIdentityAsync(CalcJob job, IReadOnlyCollection<int> writeTags, CancellationToken ct) => Task.FromResult<string?>(null);
        public Task<CalcWriteResult> WriteAsync(CalcJob job, int tagId, double value, Guid commandId, CancellationToken ct) => Task.FromResult(new CalcWriteResult(true));
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public required string Directory;
        public required CalcJobTests.FileFactory Factory;
        public required IDbContextFactory<RuntimeDbContext> Runtime;
        public required RealtimeCache Cache;
        public required RealtimeBus Bus;
        public required CSharpScriptHost Host;
        public required CalcJobEngine Engine;
        public required CalcJobConfiguration Configuration;

        public static async Task<Fixture> CreateAsync()
        {
            var root = Path.Combine(Path.GetTempPath(), "script-security-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(root);
            var configPath = Path.Combine(root, "config.db");
            var runtimePath = Path.Combine(root, "runtime.db");
            var workRoot = Path.Combine(root, "work");
            var cacheDir = Path.Combine(root, "cache");
            System.IO.Directory.CreateDirectory(workRoot);
            var keyPath = Path.Combine(root, "script-signing-private.pem");
            using (var rsa = System.Security.Cryptography.RSA.Create(2048))
                await File.WriteAllTextAsync(keyPath, rsa.ExportPkcs8PrivateKeyPem());

            var options = new CSharpScriptOptions
            {
                Enabled = true,
                WorkerPath = Path.Combine(AppContext.BaseDirectory, "ScriptWorker", "Scada.ScriptWorker.dll"),
                TimeoutMs = 5000,
                CpuTimeMs = 2000,
                MemoryLimitMb = 512,
                WorkerCount = 1,
                CacheDirectory = cacheDir,
                WorkingDirectoryRoot = workRoot,
                PolicyVersion = "secure-test",
                RequireScriptSignature = true,
                ScriptSigningPrivateKeyPath = keyPath,
                ScriptSigningKeyId = "test-key"
            };
            var factory = new CalcJobTests.FileFactory(configPath);
            await using (var db = factory.CreateDbContext())
            {
                await db.Database.EnsureCreatedAsync();
                db.Devices.Add(new Device { Id = 7, Name = "plc", AreaId = Area.DefaultId });
                db.Tags.Add(new Tag { Id = 1, DeviceId = 7, Name = "input" });
                await db.SaveChangesAsync();
            }
            var runtime = TestRuntime.Factory(runtimePath);
            var cache = new RealtimeCache();
            var bus = new RealtimeBus();
            var host = new CSharpScriptHost(Options.Create(options));
            var engine = new CalcJobEngine(factory, new CalcJobTests.Snapshot(), cache, bus, new NoopWriter(),
                Options.Create(new ScadaSettings { ShiftTimeZone = "UTC", CalcStatePersistSec = 3600 }),
                NullLogger<CalcJobEngine>.Instance, runtime, csharp: host, scriptOptions: Options.Create(options));
            return new Fixture
            {
                Directory = root, Factory = factory, Runtime = runtime, Cache = cache, Bus = bus,
                Host = host, Engine = engine,
                Configuration = new CalcJobConfiguration(factory, runtime, engine)
            };
        }

        public async ValueTask DisposeAsync()
        {
            try { Engine.Dispose(); } catch { }
            Host.Dispose();
            Bus.Dispose();
            SqliteConnection.ClearAllPools();
            try { System.IO.Directory.Delete(Directory, recursive: true); } catch { }
            await Task.CompletedTask;
        }
    }

    [Fact]
    public async Task SignedApprovedPublicationRunsAndAuditsHashesDigestsPolicyAndTerminationReason()
    {
        await using var fixture = await Fixture.CreateAsync();
        var job = await fixture.Configuration.SaveAsync(null,
            new("signed", CalcJobKind.CSharp, Script: "context.Output(\"answer\", context.Read(1) * 2);", ReadTags: "1", IntervalMs: 1000),
            1, "admin", default);
        var publication = (await fixture.Configuration.PublicationsAsync(job.Id, default)).Single();
        Assert.Equal("Approved", publication.ApprovalStatus);
        Assert.Equal("test-key", publication.SigningKeyId);
        Assert.Equal(64, publication.ScriptHash.Length);
        Assert.Equal(64, publication.LibraryHash.Length);
        Assert.False(string.IsNullOrWhiteSpace(publication.Signature));
        var manifest = new ScriptPublicationManifest(publication.JobId, publication.Revision, publication.ScriptHash,
            publication.LibraryHash, publication.ReadTags, publication.WriteTags, publication.Libraries,
            publication.LibraryVersions, publication.Approver, publication.ApprovedTs ?? 0);
        var publicKey = ScriptPublicationSignature.PublicKeyFromPrivate(
            await File.ReadAllTextAsync(Path.Combine(fixture.Directory, "script-signing-private.pem")));
        Assert.True(ScriptPublicationSignature.Verify(manifest, publication.Signature, [publicKey]));

        var now = ScadaTime.NowMs();
        fixture.Cache.Set(new TagValue(1, 21, TagQuality.Good, now));
        await fixture.Engine.TickAsync(now);
        await fixture.Engine.WaitForScriptsAsync().WaitAsync(TimeSpan.FromSeconds(30));
        var status = (await fixture.Engine.StatusAsync()).Single();
        Assert.Null(status.LastError);
        Assert.Equal(42, status.Values["answer"]);

        var execution = (await fixture.Configuration.ExecutionsAsync(job.Id, 10, default)).First();
        Assert.True(execution.Success);
        Assert.Equal(ScriptTerminationReasons.Completed, execution.TerminationReason);
        Assert.Equal(publication.ScriptHash, execution.ScriptHash);
        Assert.StartsWith("sha256:", execution.InputDigest, StringComparison.Ordinal);
        Assert.StartsWith("sha256:", execution.OutputDigest, StringComparison.Ordinal);
        Assert.NotEqual(ScriptAuditDigest.EmptyOutputs, execution.OutputDigest);
        Assert.NotEmpty(execution.PolicyVersion);
        Assert.Equal("Approved", execution.ApprovalStatus);
        Assert.True(execution.SignatureVerified);
    }

    [Fact]
    public async Task PendingApprovalAndTamperedPublishedScriptAreRejectedBeforeExecutionAndAudited()
    {
        await using var fixture = await Fixture.CreateAsync();
        var job = await fixture.Configuration.SaveAsync(null,
            new("gated", CalcJobKind.CSharp, Script: "context.Output(\"answer\", context.Read(1) * 2);", ReadTags: "1", IntervalMs: 1000),
            1, "admin", default);
        var now = ScadaTime.NowMs();
        fixture.Cache.Set(new TagValue(1, 21, TagQuality.Good, now));
        await fixture.Engine.TickAsync(now);
        await fixture.Engine.WaitForScriptsAsync().WaitAsync(TimeSpan.FromSeconds(30));

        using (var db = fixture.Factory.CreateDbContext())
        {
            var publication = await db.CalcJobPublications.SingleAsync();
            publication.ApprovalStatus = ScriptPublicationSignature.ApprovalStatusPending;
            await db.SaveChangesAsync();
        }
        fixture.Engine.RequestReload();
        fixture.Cache.Set(new TagValue(1, 22, TagQuality.Good, now + 1000));
        await fixture.Engine.TickAsync(now + 1000);
        await fixture.Engine.WaitForScriptsAsync().WaitAsync(TimeSpan.FromSeconds(30));

        var rejected = (await fixture.Engine.StatusAsync()).Single();
        Assert.Equal(ScriptTerminationReasons.PolicyRejected, rejected.LastTerminationReason);
        Assert.Contains("签名", rejected.LastError, StringComparison.Ordinal);
        var firstRejected = (await fixture.Configuration.ExecutionsAsync(job.Id, 10, default)).First();
        Assert.False(firstRejected.Success);
        Assert.Equal(ScriptTerminationReasons.PolicyRejected, firstRejected.TerminationReason);
        Assert.Equal("Pending", firstRejected.ApprovalStatus);
        Assert.False(firstRejected.SignatureVerified);
        Assert.Equal(64, firstRejected.ScriptHash.Length);
        Assert.StartsWith("sha256:", firstRejected.InputDigest, StringComparison.Ordinal);
        Assert.StartsWith("sha256:", firstRejected.OutputDigest, StringComparison.Ordinal);

        // 审批状态恢复后篡改已发布源码：哈希与审批清单不一致，仍必须在进入 Worker 前拒绝。
        using (var db = fixture.Factory.CreateDbContext())
        {
            var publication = await db.CalcJobPublications.SingleAsync();
            publication.ApprovalStatus = ScriptPublicationSignature.ApprovalStatusApproved;
            var row = await db.CalcJobs.SingleAsync(x => x.Id == job.Id);
            row.PublishedScript = "context.Output(\"answer\", 99);";
            await db.SaveChangesAsync();
        }
        fixture.Engine.RequestReload();
        fixture.Cache.Set(new TagValue(1, 23, TagQuality.Good, now + 2000));
        await fixture.Engine.TickAsync(now + 2000);
        await fixture.Engine.WaitForScriptsAsync().WaitAsync(TimeSpan.FromSeconds(30));

        var latest = (await fixture.Configuration.ExecutionsAsync(job.Id, 10, default)).First();
        Assert.False(latest.Success);
        Assert.Equal(ScriptTerminationReasons.PolicyRejected, latest.TerminationReason);
        Assert.Equal(1, (await fixture.Engine.StatusAsync()).Single().IsRunning ? 0 : 1);
        Assert.NotEqual(99, (await fixture.Engine.StatusAsync()).Single().Values.GetValueOrDefault("answer", 42));
    }
}
