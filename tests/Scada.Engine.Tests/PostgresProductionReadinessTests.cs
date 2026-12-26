using System.Text.Json;
using Scada.Engine.History;

namespace Scada.Engine.Tests;

public sealed class PostgresProductionReadinessTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 26, 2, 0, 0, TimeSpan.Zero);
    private const int Major = 16;
    private const string Version = "16.9";

    [Fact]
    public void MissingEvidenceKeepsPostgresExperimentalAndListsEveryGate()
    {
        using var dir = new TempDir();
        var view = PostgresProductionReadiness.Evaluate(Path.Combine(dir.Path, "readiness"), Major, Version, Now);
        Assert.False(view.ProductionOptional);
        Assert.Equal(PostgresProductionReadiness.SupportLevelExperimental, view.SupportLevel);
        Assert.Equal(6, view.Gates.Count);
        Assert.All(view.Gates, g => Assert.Equal("missing", g.Status));
        Assert.Equal(6, view.BlockingReasons.Count);
        Assert.StartsWith("生产可选准入 0/6", view.Summary);
    }

    [Fact]
    public async Task CompleteFreshEvidenceMatchingServerMajorAdmitsProductionOptional()
    {
        using var dir = new TempDir();
        await PostgresAdmissionEvidenceFixtures.WriteAllAsync(dir.Path, Major, Version, Now);
        var view = PostgresProductionReadiness.Evaluate(dir.Path, Major, Version, Now.AddHours(1));
        Assert.True(view.ProductionOptional, string.Join("；", view.BlockingReasons));
        Assert.Equal(PostgresProductionReadiness.SupportLevelProductionOptional, view.SupportLevel);
        Assert.All(view.Gates, g => Assert.Equal("pass", g.Status));
        Assert.Empty(view.BlockingReasons);
        Assert.All(view.Gates, g => Assert.NotNull(g.ObservedAt));
        // 证据 Roundtrip：写入的文件能被重新读取且字段完整。
        var text = await File.ReadAllTextAsync(Path.Combine(dir.Path, "soak-72h.json"));
        var soak = JsonSerializer.Deserialize<PostgresAdmissionEvidence>(text, PostgresProductionReadiness.EvidenceJsonOptions);
        Assert.NotNull(soak);
        Assert.Equal(PostgresProductionReadiness.GateSoak, soak!.Gate);
        Assert.Equal(72, soak.Metrics["completedHours"]);
    }

    [Fact]
    public async Task EvidenceIsBoundToPostgresMajorAndExpires()
    {
        using var dir = new TempDir();
        await PostgresAdmissionEvidenceFixtures.WriteAllAsync(dir.Path, Major, Version, Now);
        var otherMajor = PostgresProductionReadiness.Evaluate(dir.Path, 15, "15.8", Now);
        Assert.False(otherMajor.ProductionOptional);
        Assert.All(otherMajor.Gates, g => Assert.Equal("server-mismatch", g.Status));

        var unknownServer = PostgresProductionReadiness.Evaluate(dir.Path, null, null, Now);
        Assert.False(unknownServer.ProductionOptional);
        Assert.All(unknownServer.Gates, g => Assert.Equal("unknown-server", g.Status));

        var after181Days = PostgresProductionReadiness.Evaluate(dir.Path, Major, Version, Now.AddDays(181));
        Assert.False(after181Days.ProductionOptional);
        Assert.Equal("expired", after181Days.Gates.Single(g => g.Key == PostgresProductionReadiness.GateSoak).Status);
        Assert.Equal("expired", after181Days.Gates.Single(g => g.Key == PostgresProductionReadiness.GatePitr).Status);
        Assert.Equal("pass", after181Days.Gates.Single(g => g.Key == PostgresProductionReadiness.GateCapacity).Status);

        var after366Days = PostgresProductionReadiness.Evaluate(dir.Path, Major, Version, Now.AddDays(366));
        Assert.All(after366Days.Gates, g => Assert.Equal("expired", g.Status));
    }

    [Fact]
    public async Task SoakGateRequiresReal72HourWallClockAndZeroErrors()
    {
        using var dir = new TempDir();
        var baseline = PostgresAdmissionEvidenceFixtures.Create(PostgresProductionReadiness.GateSoak, Major, Version, Now);
        await WriteAndEvaluateSoakAsync(dir, baseline, "pass");

        // 指标写 72h 但 finishedAt-startedAt 只有 10 小时：拒绝（不允许加速时间）。
        await WriteAndEvaluateSoakAsync(dir, baseline with { StartedAt = Now.AddHours(-10) }, "failed");
        // 短时 dry-run：指标不足 72h。
        var shortMetrics = baseline.Metrics.ToDictionary(k => k.Key, k => k.Value); shortMetrics["plannedHours"] = 1; shortMetrics["completedHours"] = 1;
        await WriteAndEvaluateSoakAsync(dir, baseline with { Metrics = shortMetrics, StartedAt = Now.AddHours(-1) }, "failed");
        // 任何错误/缺失/查询失败都拒绝。
        foreach (var key in new[] { "errorCount", "missingOrDuplicate", "queryFailures" })
        {
            var metrics = baseline.Metrics.ToDictionary(k => k.Key, k => k.Value);
            metrics[key] = key == "errorCount" ? 1 : 1;
            await WriteAndEvaluateSoakAsync(dir, baseline with { Metrics = metrics }, "failed");
        }
        // ok=false 直接 failed。
        await WriteAndEvaluateSoakAsync(dir, baseline with { Ok = false }, "failed");
        // 非 PostgreSQL 证据无效（facts.backend=sqlite）。
        var sqliteFacts = baseline.Facts.ToDictionary(k => k.Key, k => k.Value); sqliteFacts["backend"] = "sqlite";
        await WriteAndEvaluateSoakAsync(dir, baseline with { Facts = sqliteFacts }, "failed");
    }

    private static async Task WriteAndEvaluateSoakAsync(TempDir dir, PostgresAdmissionEvidence evidence, string expectedStatus)
    {
        await PostgresProductionReadiness.WriteEvidenceAsync(dir.Path, evidence);
        var view = PostgresProductionReadiness.Evaluate(dir.Path, Major, Version, Now);
        var gate = view.Gates.Single(g => g.Key == PostgresProductionReadiness.GateSoak);
        Assert.Equal(expectedStatus, gate.Status);
        Assert.False(view.ProductionOptional);
    }

    [Fact]
    public async Task CorruptMismatchedOrFutureEvidenceIsRejected()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "soak-72h.json");
        await File.WriteAllTextAsync(path, "{ not-json");
        Assert.Equal("invalid", PostgresProductionReadiness.Evaluate(dir.Path, Major, Version, Now).Gates[0].Status);

        await File.WriteAllTextAsync(path, "null");
        Assert.Equal("invalid", PostgresProductionReadiness.Evaluate(dir.Path, Major, Version, Now).Gates[0].Status);

        var valid = PostgresAdmissionEvidenceFixtures.Create(PostgresProductionReadiness.GateSoak, Major, Version, Now);
        // WriteEvidenceAsync 按 Gate 写文件名，因此这里直接手工写到 soak-72h.json 验证 gate 字段错配。
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(valid with { Gate = PostgresProductionReadiness.GatePitr }, PostgresProductionReadiness.EvidenceJsonOptions));
        Assert.Equal("invalid", PostgresProductionReadiness.Evaluate(dir.Path, Major, Version, Now).Gates[0].Status);

        // 未来时间（时钟可疑）。
        await PostgresProductionReadiness.WriteEvidenceAsync(dir.Path, valid with { StartedAt = Now.AddHours(-72), FinishedAt = Now.AddHours(2) });
        Assert.Equal("invalid", PostgresProductionReadiness.Evaluate(dir.Path, Major, Version, Now).Gates[0].Status);

        // schemaVersion 不匹配。
        await PostgresProductionReadiness.WriteEvidenceAsync(dir.Path, valid with { SchemaVersion = 99 });
        Assert.Equal("invalid", PostgresProductionReadiness.Evaluate(dir.Path, Major, Version, Now).Gates[0].Status);

        // 缺少 metrics/facts。
        await PostgresProductionReadiness.WriteEvidenceAsync(dir.Path, valid with { Metrics = null!, Facts = null! });
        Assert.Equal("invalid", PostgresProductionReadiness.Evaluate(dir.Path, Major, Version, Now).Gates[0].Status);
    }

    [Theory]
    [InlineData(PostgresProductionReadiness.GateReplicationFailover, "dataLossRows", 1)]
    [InlineData(PostgresProductionReadiness.GateReplicationFailover, "rpoSeconds", 61)]
    [InlineData(PostgresProductionReadiness.GateReplicationFailover, "failoverSeconds", 301)]
    [InlineData(PostgresProductionReadiness.GatePitr, "rpoSeconds", 61)]
    [InlineData(PostgresProductionReadiness.GatePitr, "rtoSeconds", 3601)]
    [InlineData(PostgresProductionReadiness.GatePitr, "hashMismatch", 1)]
    [InlineData(PostgresProductionReadiness.GateMigration, "targetRows", 999)]
    [InlineData(PostgresProductionReadiness.GateMigration, "mismatchCount", 1)]
    [InlineData(PostgresProductionReadiness.GateDualWrite, "mismatchCount", 1)]
    [InlineData(PostgresProductionReadiness.GateCapacity, "bytesPerRawRow", 0)]
    public async Task GateThresholdViolationsFailClosed(string gateKey, string metric, double value)
    {
        using var dir = new TempDir();
        var evidence = PostgresAdmissionEvidenceFixtures.Create(gateKey, Major, Version, Now);
        var metrics = evidence.Metrics.ToDictionary(k => k.Key, k => k.Value);
        metrics[metric] = value;
        await PostgresProductionReadiness.WriteEvidenceAsync(dir.Path, evidence with { Metrics = metrics, Ok = true });
        var view = PostgresProductionReadiness.Evaluate(dir.Path, Major, Version, Now);
        var gate = view.Gates.Single(g => g.Key == gateKey);
        Assert.Equal("failed", gate.Status);
        Assert.False(view.ProductionOptional);
    }

    [Theory]
    [InlineData(PostgresProductionReadiness.GateReplicationFailover, "oldPrimaryRejoined", "false")]
    [InlineData(PostgresProductionReadiness.GateReplicationFailover, "splitBrainObserved", "true")]
    [InlineData(PostgresProductionReadiness.GateReplicationFailover, "promotedNodeWritable", "false")]
    [InlineData(PostgresProductionReadiness.GatePitr, "walArchiveUsed", "false")]
    [InlineData(PostgresProductionReadiness.GatePitr, "recoveryTargetReached", "false")]
    [InlineData(PostgresProductionReadiness.GateMigration, "verified", "false")]
    [InlineData(PostgresProductionReadiness.GateMigration, "status", "Failed")]
    public async Task GateFactViolationsFailClosed(string gateKey, string fact, string value)
    {
        using var dir = new TempDir();
        var evidence = PostgresAdmissionEvidenceFixtures.Create(gateKey, Major, Version, Now);
        var facts = evidence.Facts.ToDictionary(k => k.Key, k => k.Value);
        facts[fact] = value;
        await PostgresProductionReadiness.WriteEvidenceAsync(dir.Path, evidence with { Facts = facts, Ok = true });
        var gate = PostgresProductionReadiness.Evaluate(dir.Path, Major, Version, Now).Gates.Single(g => g.Key == gateKey);
        Assert.Equal("failed", gate.Status);
    }
}
