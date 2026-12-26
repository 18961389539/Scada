using Scada.Engine.History;

namespace Scada.Engine.Tests;

/// <summary>实库验证状态接口由生产可选准入门禁驱动：证据齐全→production-optional，缺失→回退实验后端。</summary>
public sealed class PostgresProductionAdmissionTests
{
    [Fact]
    public async Task StatusFollowsAdmissionEvidenceAndFailsClosedWhenEvidenceMissing()
    {
        if (string.IsNullOrWhiteSpace(PostgresTestDatabase.BaseConnectionString)) return;
        using var dir = new TempDir();
        var settings = PostgresHistoryTestSupport.Settings(dir.Path);
        await using var db = await PostgresTestDatabase.CreateAsync();
        var now = PostgresHistoryTestSupport.FixedNow;
        var backend = PostgresHistoryTestSupport.Backend(db.ConnectionString, settings, now);
        var major = backend.ServerMajor ?? throw new InvalidOperationException("未探测到 PostgreSQL 服务器主版本");
        var version = backend.ServerVersion ?? "unknown";
        Assert.True(major >= 14);
        var evidenceRoot = PostgresProductionReadiness.ResolveEvidenceRoot(settings);

        var before = await backend.GetStatusAsync(default);
        Assert.True(before.Experimental);
        Assert.Equal(PostgresProductionReadiness.SupportLevelExperimental, before.SupportLevel);
        Assert.Contains(before.Warnings, w => w.StartsWith("pg_production_admission_pending", StringComparison.Ordinal));

        await PostgresAdmissionEvidenceFixtures.WriteAllAsync(evidenceRoot, major, version, now);
        var after = await backend.GetStatusAsync(default);
        Assert.False(after.Experimental);
        Assert.Equal(PostgresProductionReadiness.SupportLevelProductionOptional, after.SupportLevel);
        Assert.Equal("PostgreSQL（生产可选后端）", after.DisplayName);
        Assert.False(after.Capabilities.Experimental);
        Assert.Contains(after.CapabilityItems, c => c.Key == "archive" && c.Supported && !c.Experimental);
        Assert.DoesNotContain(after.Warnings, w => w.StartsWith("pg_production_admission_pending", StringComparison.Ordinal));
        Assert.False(backend.Capabilities.Experimental);

        // 任何一项证据缺失都必须立即回退为实验后端（fail closed）。
        File.Delete(Path.Combine(evidenceRoot, "pitr-restore.json"));
        var degraded = await backend.GetStatusAsync(default);
        Assert.True(degraded.Experimental);
        Assert.Equal(PostgresProductionReadiness.SupportLevelExperimental, degraded.SupportLevel);
        Assert.Contains(degraded.Warnings, w => w.StartsWith("pg_production_admission_pending", StringComparison.Ordinal));
        Assert.True(backend.Capabilities.Experimental);
    }
}
