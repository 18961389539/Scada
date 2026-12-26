using System.Security.Cryptography;
using System.Text.Json;
using Scada.Server.Ha;

namespace Scada.Server.Tests;

public sealed class HaFaultDrillArchiveTests
{
    [Fact]
    public async Task ArchiveWritesJsonMarkdownAndChecksumsAndCanBeQueriedAndVerified()
    {
        var root = Path.Combine(Path.GetTempPath(), "scada-ha-drill-archive-" + Guid.NewGuid().ToString("N"));
        try
        {
            var archive = new HaFaultDrillArchive(root);
            var started = DateTimeOffset.UtcNow.AddSeconds(-5);
            var report = FullReport(started, ok: true);

            var entry = await archive.ArchiveAsync(report);

            Assert.True(entry.Ok);
            Assert.True(entry.CoversFullMatrix);
            Assert.Equal(HaFaultDrillMatrix.RequiredScenarios.Count, entry.ScenarioCount);
            Assert.Equal(64, entry.Sha256.Length);
            Assert.Equal(64, entry.MarkdownSha256.Length);
            var directory = Path.Combine(root, entry.DirectoryName);
            Assert.True(File.Exists(Path.Combine(directory, HaFaultDrillArchive.JsonFileName)));
            Assert.True(File.Exists(Path.Combine(directory, HaFaultDrillArchive.MarkdownFileName)));
            var checksums = File.ReadAllLines(Path.Combine(directory, HaFaultDrillArchive.ChecksumsFileName));
            Assert.Equal(2, checksums.Length);
            foreach (var line in checksums)
            {
                var file = line[66..];
                var expected = line[..64];
                var actual = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(directory, file)))).ToLowerInvariant();
                Assert.Equal(expected, actual);
            }

            var reloaded = new HaFaultDrillArchive(root);
            var listed = Assert.Single(reloaded.List());
            Assert.Equal(entry.DirectoryName, listed.DirectoryName);
            Assert.True(listed.CoversFullMatrix);
            var restored = reloaded.Get(report.Id);
            Assert.NotNull(restored);
            Assert.Equal(report.Id, restored!.Id);
            Assert.Equal(HaFaultDrillMatrix.RequiredScenarios.Count, restored.Scenarios.Count);
            var verification = reloaded.Verify(report.Id);
            Assert.True(verification.Ok, string.Join("；", verification.Problems));
            var markdown = File.ReadAllText(Path.Combine(directory, HaFaultDrillArchive.MarkdownFileName));
            Assert.Contains("# SCADA 主备故障演练报告", markdown);
            Assert.Contains("覆盖完整矩阵：是", markdown);

            // 清空校验和清单不能当作“校验通过”。
            var checksumPath = Path.Combine(directory, HaFaultDrillArchive.ChecksumsFileName);
            var originalChecksums = await File.ReadAllTextAsync(checksumPath);
            await File.WriteAllTextAsync(checksumPath, "");
            var truncatedChecksums = reloaded.Verify(report.Id);
            Assert.False(truncatedChecksums.Ok);
            Assert.Contains(truncatedChecksums.Problems, x => x.Contains("缺少条目", StringComparison.Ordinal));
            await File.WriteAllTextAsync(checksumPath, originalChecksums);

            // 篡改 Markdown 后校验必须失败。
            await File.AppendAllTextAsync(Path.Combine(directory, HaFaultDrillArchive.MarkdownFileName), "\n篡改");
            var tampered = reloaded.Verify(report.Id);
            Assert.False(tampered.Ok);
            Assert.Contains(tampered.Problems, x => x.Contains("摘要不符", StringComparison.Ordinal));
        }
        finally
        {
            SqliteCleanup(root);
        }
    }

    [Fact]
    public async Task ArchiveRejectsIncompleteReportAndAcceptsFailedDrillReport()
    {
        var root = Path.Combine(Path.GetTempPath(), "scada-ha-drill-invalid-" + Guid.NewGuid().ToString("N"));
        try
        {
            var archive = new HaFaultDrillArchive(root);
            var full = FullReport(DateTimeOffset.UtcNow, ok: true);
            var inconsistent = full with
            {
                Scenarios = full.Scenarios.Select((scenario, index) => index == 0
                    ? scenario with { Passed = false } : scenario).ToArray()
            };
            var invalid = await Assert.ThrowsAsync<InvalidOperationException>(() => archive.ArchiveAsync(inconsistent));
            Assert.Contains("标记通过但存在失败场景", invalid.Message);
            var duplicate = full with
            {
                Scenarios = full.Scenarios.Concat([full.Scenarios[0]]).ToArray()
            };
            await Assert.ThrowsAsync<InvalidOperationException>(() => archive.ArchiveAsync(duplicate));
            Assert.Empty(archive.List());

            var failed = FullReport(DateTimeOffset.UtcNow, ok: false);
            var entry = await archive.ArchiveAsync(failed);
            Assert.False(entry.Ok);
            Assert.True(entry.CoversFullMatrix);
            Assert.Single(archive.List());
            Assert.False(archive.Get(failed.Id)!.Ok);

            var json = JsonSerializer.Serialize(failed, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            Assert.Contains("primary_power_loss", json);
            Assert.Contains("history_during_takeover", json);
        }
        finally
        {
            SqliteCleanup(root);
        }
    }

    internal static HaFaultDrillReport FullReport(DateTimeOffset started, bool ok, string id = "ha-drill-test")
    {
        var scenarios = HaFaultDrillMatrix.RequiredScenarios.Select((definition, index) =>
        {
            var passed = ok || index != 0;
            return new HaFaultDrillScenario(
                definition.Id,
                definition.Name,
                $"注入：{definition.Id}",
                passed ? "接管/恢复符合预期" : "注入故障导致报告标记失败",
                passed,
                100 + index,
                [
                    new HaFaultDrillCheck("single-writer", "故障期间只有一个写入方", passed, "监控采样 dualPrimary=0"),
                    new HaFaultDrillCheck("state", "状态可查询", true, "GET /api/ha/status")
                ]);
        }).ToArray();
        var acceptance = HaFaultDrillMatrix.RequiredAcceptance.Select(x =>
            new HaFaultDrillAcceptance(x.Code, x.Description, ok, ok ? "自动化演练证据" : "演练失败项" + x.Code)).ToArray();
        return new HaFaultDrillReport
        {
            Id = id,
            NodeId = "node-b",
            ExecutedBy = "HaFaultDrillTests",
            Environment = "test",
            Topology = "2 nodes + file witness + TCP proxy",
            StartedAt = started,
            CompletedAt = started.AddSeconds(5),
            DurationMs = 5000,
            Ok = ok,
            Scenarios = scenarios,
            Acceptance = acceptance,
            Artifacts = ["ha-events.ndjson", "takeover-log.json", "takeover-integrity.json"],
            Summary = ok ? "完整故障演练通过" : "存在失败场景，供复盘归档"
        };
    }

    private static void SqliteCleanup(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
