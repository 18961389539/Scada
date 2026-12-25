using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Infrastructure.Authorization;
using Scada.Server.Infrastructure.Paging;
using Scada.Server.Infrastructure.Query;

namespace Scada.Server.Tests;

/// <summary>
/// P0-3 查询治理回归：角色分页上限、统一响应头、稳定游标、SQL 权限下推、响应体积监控与后台导出。
/// </summary>
public sealed class QueryGovernanceTests(AuthorizationTests.Site site) : IClassFixture<AuthorizationTests.Site>
{
    private static readonly string? RepoRoot = FindRoot();

    [Fact]
    public void PageLimitsDistinguishAdminFromRegularUsers()
    {
        var model = AccessModel.Build(
            [],
            [],
            [],
            [(1, UserRole.Admin, true), (2, UserRole.None, true)],
            [(2, Permission.View, 1)],
            1);
        var admin = model.For(1);
        var user = model.For(2);

        Assert.True(PageLimits.IsAdmin(admin));
        Assert.False(PageLimits.IsAdmin(user));
        Assert.Equal(500, PageLimits.MaxPageSize(admin));
        Assert.Equal(100, PageLimits.MaxPageSize(user));
        Assert.Equal(500, PageLimits.Resolve(admin, 10_000));
        Assert.Equal(100, PageLimits.Resolve(user, 10_000));
        Assert.Equal(50, PageLimits.Resolve(user, null));
        Assert.Equal(1, PageLimits.Resolve(user, -5));
    }

    [Fact]
    public void CursorCodecRoundTripsTimeSeriesKeys()
    {
        var token = CursorCodec.Encode(1_765_000_000_123L, 42L);
        Assert.True(CursorCodec.TryDecodeLong(token, out var ts, out var id));
        Assert.Equal(1_765_000_000_123L, ts);
        Assert.Equal(42L, id);

        var guid = Guid.NewGuid();
        var guidToken = CursorCodec.Encode(1234L, guid);
        Assert.True(CursorCodec.TryDecodeGuid(guidToken, out var gts, out var gid));
        Assert.Equal(1234L, gts);
        Assert.Equal(guid, gid);
        Assert.False(CursorCodec.TryDecodeLong("not-a-cursor", out _, out _));
    }

    [Fact]
    public async Task PagedQueryUsesKeysetAndReportsHasMore()
    {
        using var connection = TestRuntime.Open();
        var options = new DbContextOptionsBuilder<RuntimeDbContext>().UseSqlite(connection).Options;
        using (var db = new RuntimeDbContext(options)) db.Database.Migrate();
        await using (var db = new RuntimeDbContext(options))
        {
            var now = ScadaTime.NowMs();
            for (var i = 0; i < 7; i++)
                db.OperationLogs.Add(new OperationLog { Ts = now, Action = "P" + i, Result = "成功" });
            await db.SaveChangesAsync();
        }

        await using (var db = new RuntimeDbContext(options))
        {
            var first = await PagedQuery.ReadAsync(db.OperationLogs.AsNoTracking().OrderByDescending(x => x.Id), 3, CancellationToken.None);
            Assert.Equal(3, first.Items.Count);
            Assert.True(first.HasMore);
            var cursor = CursorCodec.Encode(first.Items[^1].Ts, first.Items[^1].Id);
            Assert.True(CursorCodec.TryDecodeLong(cursor, out var ts, out var id));

            var second = await PagedQuery.ReadAsync(
                PagedQuery.AfterDescending(db.OperationLogs.AsNoTracking(), ts, id, x => x.Ts, x => x.Id)
                    .OrderByDescending(x => x.Ts).ThenByDescending(x => x.Id),
                3, CancellationToken.None);
            Assert.Equal(3, second.Items.Count);
            Assert.True(second.HasMore);
            Assert.DoesNotContain(second.Items, x => x.Id == first.Items[^1].Id);

            var third = await PagedQuery.ReadAsync(
                PagedQuery.AfterDescending(db.OperationLogs.AsNoTracking(), ts, id, x => x.Ts, x => x.Id)
                    .OrderByDescending(x => x.Ts).ThenByDescending(x => x.Id),
                10, CancellationToken.None);
            Assert.Equal(4, third.Items.Count);
            Assert.False(third.HasMore);
            var lastCursor = CursorCodec.Encode(third.Items[^1].Ts, third.Items[^1].Id);
            Assert.True(CursorCodec.TryDecodeLong(lastCursor, out var lastTs, out var lastId));
            var done = await PagedQuery.ReadAsync(
                PagedQuery.AfterDescending(db.OperationLogs.AsNoTracking(), lastTs, lastId, x => x.Ts, x => x.Id)
                    .OrderByDescending(x => x.Ts).ThenByDescending(x => x.Id),
                10, CancellationToken.None);
            Assert.Empty(done.Items);
        }
    }

    [Fact]
    public async Task AreaVisibilityFiltersInSqlForScopedUsers()
    {
        using var connection = TestRuntime.Open();
        var options = new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite(connection).Options;
        using (var db = new ConfigDbContext(options)) db.Database.Migrate();
        await using (var db = new ConfigDbContext(options))
        {
            db.Areas.AddRange(new Area { Id = 11, Name = "A" }, new Area { Id = 22, Name = "B" });
            db.RecipeTemplates.AddRange(
                new Scada.Core.Entities.RecipeTemplate { Name = "T-A", AreaId = 11 },
                new Scada.Core.Entities.RecipeTemplate { Name = "T-B", AreaId = 22 });
            await db.SaveChangesAsync();
        }
        var model = AccessModel.Build([], [], [], [(1, UserRole.None, true)], [(1, Permission.View, 11)], 1);
        var user = model.For(1);
        await using (var db = new ConfigDbContext(options))
        {
            var sql = AreaVisibility.WhereAreaVisible(db.RecipeTemplates.AsNoTracking(), user, x => x.AreaId, Permission.View).ToQueryString();
            Assert.Contains("WHERE", sql, StringComparison.OrdinalIgnoreCase);
            var rows = await AreaVisibility.WhereAreaVisible(db.RecipeTemplates.AsNoTracking(), user, x => x.AreaId, Permission.View)
                .ToListAsync();
            Assert.Equal(["T-A"], rows.Select(x => x.Name));
        }
    }

    [Fact]
    public async Task ListEndpointsEmitUnifiedHeadersAndRespectRoleCaps()
    {
        using var admin = await site.ClientAsync("admin");
        using var opA = await site.ClientAsync("opA");

        foreach (var (client, expectedSize) in new[] { (admin, 500), (opA, 100) })
        {
            using var response = await client.GetAsync("/api/tags?take=9999");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(expectedSize.ToString(CultureInfo.InvariantCulture),
                response.Headers.GetValues(PageLimits.HeaderPageSize).Single());
            Assert.Equal("0", response.Headers.GetValues(PageLimits.HeaderHasMore).Single());
            Assert.True(double.TryParse(response.Headers.GetValues(PageLimits.HeaderQueryTimeMs).Single(),
                NumberStyles.Float, CultureInfo.InvariantCulture, out var elapsed) && elapsed >= 0);
        }
    }

    [Fact]
    public async Task QueryGovernanceMonitorRecordsRequestAndOversizedResponses()
    {
        var monitor = site.Services.GetRequiredService<QueryGovernanceMonitor>();
        var before = monitor.Snapshot();
        using var client = await site.ClientAsync("admin");
        using var response = await client.GetAsync("/api/tags");
        response.EnsureSuccessStatusCode();
        var after = monitor.Snapshot();
        Assert.True(after.GovernedRequests > before.GovernedRequests);
        Assert.True(after.MaxResponseBytes >= before.MaxResponseBytes);

        var direct = new QueryGovernanceMonitor();
        direct.RecordRequest("/api/test", 4096, 12.5, 1024, 2000, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        Assert.Equal(1, direct.Snapshot().OversizedResponses);
        Assert.Equal(4096, direct.Snapshot().MaxResponseBytes);
    }

    [Fact]
    public async Task TagVisibilityBuildsSqlPredicateFromAreaGrants()
    {
        using var connection = TestRuntime.Open();
        var options = new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite(connection).Options;
        using (var db = new ConfigDbContext(options)) db.Database.Migrate();
        await using (var db = new ConfigDbContext(options))
        {
            db.Areas.AddRange(new Area { Id = 11, Name = "A" }, new Area { Id = 22, Name = "B" });
            db.Devices.AddRange(new Device { Id = 101, Name = "D-A", AreaId = 11 }, new Device { Id = 202, Name = "D-B", AreaId = 22 });
            await db.SaveChangesAsync();
        }
        var model = AccessModel.Build(
            [(101, 11), (202, 22)],
            [],
            [],
            [(1, UserRole.None, true)],
            [(1, Permission.View, 11)],
            1);
        var user = model.For(1);
        await using (var db = new ConfigDbContext(options))
        {
            var sql = TagVisibility.WhereDeviceVisible(db.Devices.AsNoTracking(), user, x => x.Id, Permission.View).ToQueryString();
            Assert.Contains("WHERE", sql, StringComparison.OrdinalIgnoreCase);
            var rows = await TagVisibility.WhereDeviceVisible(db.Devices.AsNoTracking(), user, x => x.Id, Permission.View).ToListAsync();
            Assert.Equal([101], rows.Select(x => x.Id));
        }
    }

    [Fact]
    public async Task LargeTableReturnsOnlyRoleCapWithHasMore()
    {
        using var admin = await site.ClientAsync("admin");
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var areaId = 0; var deviceId = 0;
        await using (var db = await site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>().CreateDbContextAsync())
        {
            var area = new Area { Name = "GOV-" + suffix };
            db.Areas.Add(area);
            var device = new Device
            {
                Name = "GOV-" + suffix, AreaId = area.Id, Protocol = ProtocolType.ModbusTcp, Host = "127.0.0.1",
                Port = 1502, StationNumber = 1, ByteOrder = ByteOrder.ABCD, PollIntervalMs = 1000, Enabled = false
            };
            db.Devices.Add(device);
            await db.SaveChangesAsync();
            areaId = area.Id; deviceId = device.Id;
            for (var i = 0; i < 520; i++)
                db.Tags.Add(new Scada.Core.Entities.Tag
                {
                    DeviceId = deviceId, Name = $"GOV-{i:D4}-{Guid.NewGuid():N}",
                    Area = Scada.Core.Enums.TagArea.HoldingRegister, Address = 100_000 + i,
                    DataType = Scada.Core.Enums.TagDataType.Float, Kind = Scada.Core.Enums.TagKind.Physical,
                    ArchiveMode = Scada.Core.Enums.ArchiveMode.None
                });
            await db.SaveChangesAsync();
        }

        try
        {
            using var adminResponse = await admin.GetAsync($"/api/tags?deviceId={deviceId}&take=100000");
            adminResponse.EnsureSuccessStatusCode();
            Assert.Equal("500", adminResponse.Headers.GetValues(PageLimits.HeaderPageSize).Single());
            Assert.Equal("1", adminResponse.Headers.GetValues(PageLimits.HeaderHasMore).Single());
            Assert.Equal(500, (await adminResponse.Content.ReadFromJsonAsync<JsonElement[]>())!.Length);
        }
        finally
        {
            await using var db = await site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>().CreateDbContextAsync();
            db.Tags.RemoveRange(db.Tags.Where(t => t.DeviceId == deviceId));
            var device = await db.Devices.FindAsync(deviceId);
            if (device is not null) db.Devices.Remove(device);
            var area = await db.Areas.FindAsync(areaId);
            if (area is not null) db.Areas.Remove(area);
            await db.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task ExportJobsAreBackgroundedAndOwnerScoped()
    {
        using var admin = await site.ClientAsync("admin");
        using var opA = await site.ClientAsync("opA");
        using var submit = await admin.GetAsync("/api/tags/export?background=true");
        Assert.Equal(HttpStatusCode.Accepted, submit.StatusCode);
        Assert.Equal("background", submit.Headers.GetValues("X-Scada-Export-Mode").Single());
        var accepted = await submit.Content.ReadFromJsonAsync<JsonElement>();
        var jobId = accepted.GetProperty("jobId").GetString()!;

        // 其他用户不能查询或下载管理员的导出任务。
        Assert.Equal(HttpStatusCode.NotFound, (await opA.GetAsync($"/api/exports/{jobId}")).StatusCode);

        ExportJobStatus? status = null;
        for (var i = 0; i < 60; i++)
        {
            using var poll = await admin.GetAsync($"/api/exports/{jobId}");
            poll.EnsureSuccessStatusCode();
            status = await poll.Content.ReadFromJsonAsync<ExportJobStatus>();
            if (status?.State is "Completed" or "Failed") break;
            await Task.Delay(100);
        }
        Assert.NotNull(status);
        Assert.Equal("Completed", status!.State);
        using var download = await admin.GetAsync($"/api/exports/{jobId}/download");
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.True((await download.Content.ReadAsByteArrayAsync()).Length > 0);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/exports/{jobId}")).StatusCode);
    }

    [Fact]
    public void NoNewUnboundedToListAsyncBeyondGovernanceBaseline()
    {
        Assert.NotNull(RepoRoot);
        var baselinePath = Path.Combine(RepoRoot!, "tools", "query-governance", "unbounded-baseline.txt");
        Assert.True(File.Exists(baselinePath), "缺少无上限查询基线文件");
        var baseline = File.ReadAllLines(baselinePath)
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .Select(line =>
            {
                var separator = line.IndexOf('|');
                return (Count: int.Parse(line[..separator], CultureInfo.InvariantCulture), Text: line[(separator + 1)..]);
            })
            .ToDictionary(part => part.Text, part => part.Count);

        var current = QueryGovernanceScanner.Scan(Path.Combine(RepoRoot!, "src", "Scada.Server"))
            .GroupBy(QueryGovernanceScanner.Normalize)
            .ToDictionary(group => group.Key, group => group.Count());
        var additions = current.Where(pair => !baseline.TryGetValue(pair.Key, out var allowed) || pair.Value > allowed)
            .Select(pair => $"{pair.Key} (当前 {pair.Value}，基线 {baseline.GetValueOrDefault(pair.Key)})")
            .ToArray();
        Assert.True(additions.Length == 0,
            "检测到新增无上限 ToListAsync（请加 .Take(...) 或分页后再读取）：\n" + string.Join('\n', additions));
    }

    private static string? FindRoot([System.Runtime.CompilerServices.CallerFilePath] string source = "")
    {
        foreach (var start in new[] { Path.GetDirectoryName(source), Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            if (start is null) continue;
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "Scada.sln"))) return dir.FullName;
        }
        return null;
    }
}

internal static class QueryGovernanceScanner
{
    public static IReadOnlyList<string> Scan(string root)
    {
        var violations = new List<string>();
        foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (rel.Contains("/obj/", StringComparison.Ordinal) || rel.Contains("/bin/", StringComparison.Ordinal)
                || rel.StartsWith("Infrastructure/", StringComparison.Ordinal)) continue;
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                if (!lines[i].Contains(".ToListAsync(", StringComparison.Ordinal)) continue;
                var start = i;
                while (start > 0 && !IsStatementBoundary(lines[start - 1])) start--;
                var statement = string.Join('\n', lines[start..(i + 1)]);
                if (statement.Contains(".Take(", StringComparison.Ordinal)
                    || statement.Contains(".TakeLast(", StringComparison.Ordinal)
                    || statement.Contains(".Skip(", StringComparison.Ordinal)) continue;
                violations.Add($"{rel}:{i + 1}: {lines[i].Trim()}");
            }
        }
        return violations;
    }

    public static string Normalize(string violation)
    {
        var colon = violation.IndexOf(": ", StringComparison.Ordinal);
        var text = colon >= 0 ? violation[(colon + 2)..] : violation;
        return string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static bool IsStatementBoundary(string line)
    {
        var text = line.Trim();
        return text.EndsWith(';') || text.EndsWith('{') || text.EndsWith('}')
            || text.StartsWith("var ", StringComparison.Ordinal)
            || text.StartsWith("return ", StringComparison.Ordinal)
            || text.StartsWith("await ", StringComparison.Ordinal)
            || text.StartsWith("if (", StringComparison.Ordinal);
    }
}
