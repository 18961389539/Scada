using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Scripting;
using Scada.Data;
using Scada.Engine.Calculations;
using Scada.Server.Endpoints;

namespace Scada.Server.Tests;

// 串口配置是全局资源：只有全局配置权限能改，增删改由审计拦截器自动记录。
public sealed class SerialProfileApiTests : IClassFixture<AuthorizationTests.Site>
{
    private readonly AuthorizationTests.Site _site;
    public SerialProfileApiTests(AuthorizationTests.Site site) => _site = site;

    private static object Input(string name, string port, bool enabled = false, long revision = 0) => new
    {
        name, description = "test", enabled, port, baudRate = 9600, dataBits = 8,
        parity = "None", stopBits = "One", encoding = "utf-8", newLine = "\r\n",
        readTimeoutMs = 2000, maxReplyChars = 4096, dtrEnable = false, rtsEnable = false, revision
    };

    [Fact]
    public async Task CrudIsGlobalConfigureAuditedAndRejectsDuplicateNames()
    {
        var admin = await _site.ClientAsync("admin");
        var cfg = await _site.ClientAsync("cfgA");
        var name = "serial-" + Guid.NewGuid().ToString("N")[..8];
        var port = "COM_TEST_" + Guid.NewGuid().ToString("N")[..6];
        var input = Input(name, port);

        Assert.Equal(HttpStatusCode.Forbidden, (await cfg.PostAsJsonAsync("/api/serial-profiles", input)).StatusCode);

        var created = await admin.PostAsJsonAsync("/api/serial-profiles", input);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var item = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = item.GetProperty("id").GetInt32();
        Assert.True(item.GetProperty("editable").GetBoolean());
        Assert.Equal("database", item.GetProperty("source").GetString());
        var createdLog = await _site.LastLogAsync(x => x.TargetType == "SerialProfile" && x.TargetId == id.ToString() && x.Action.Contains(name));
        Assert.NotNull(createdLog);

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/serial-profiles", input)).StatusCode);

        var update = new
        {
            name, description = "updated", enabled = false, port, baudRate = 19200, dataBits = 8,
            parity = "Even", stopBits = "One", encoding = "ascii", newLine = "\n",
            readTimeoutMs = 1500, maxReplyChars = 1024, dtrEnable = true, rtsEnable = false,
            revision = item.GetProperty("revision").GetInt64()
        };
        var updated = await admin.PutAsJsonAsync($"/api/serial-profiles/{id}", update);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var updatedItem = await updated.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(19200, updatedItem.GetProperty("baudRate").GetInt32());
        Assert.Equal("ascii", updatedItem.GetProperty("encoding").GetString());
        Assert.NotNull(await _site.LastLogAsync(x => x.TargetType == "SerialProfile" && x.TargetId == id.ToString() && x.Action.StartsWith("修改")));

        var list = await admin.GetFromJsonAsync<JsonElement>("/api/serial-profiles");
        Assert.Contains(list.GetProperty("items").EnumerateArray(), row => row.GetProperty("id").GetInt32() == id);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/serial-profiles/{id}")).StatusCode);
        var after = await admin.GetFromJsonAsync<JsonElement>("/api/serial-profiles");
        Assert.DoesNotContain(after.GetProperty("items").EnumerateArray(), row => row.GetProperty("id").GetInt32() == id);
        Assert.NotNull(await _site.LastLogAsync(x => x.TargetType == "SerialProfile" && x.TargetId == id.ToString() && x.Action.StartsWith("删除")));
    }

    [Fact]
    public async Task RenameAndDeleteAreBlockedByPublishedScriptReferencesButDraftOnlyIsAllowed()
    {
        var admin = await _site.ClientAsync("admin");
        var name = "serial-ref-" + Guid.NewGuid().ToString("N")[..8];
        var port = "COM_REF_" + Guid.NewGuid().ToString("N")[..6];
        var created = await admin.PostAsJsonAsync("/api/serial-profiles", Input(name, port));
        var item = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = item.GetProperty("id").GetInt32();
        var revision = item.GetProperty("revision").GetInt64();
        var jobName = "扫码任务-" + Guid.NewGuid().ToString("N")[..6];
        await using (var db = await _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>().CreateDbContextAsync())
        {
            db.CalcJobs.Add(new CalcJob
            {
                Name = jobName, Kind = CalcJobKind.CSharp, Enabled = false,
                Script = $"context.Serial(\"{name}\", \"x\");",
                PublishedRevision = 1, PublishedScript = $"context.Serial(\"{name}\", \"x\");"
            });
            await db.SaveChangesAsync();
        }

        var references = await admin.GetFromJsonAsync<JsonElement>($"/api/serial-profiles/{id}/references");
        Assert.True(references.GetProperty("publishedReferenced").GetBoolean());
        Assert.False(references.GetProperty("draftReferenced").GetBoolean());
        var task = Assert.Single(references.GetProperty("tasks").EnumerateArray());
        Assert.Equal(jobName, task.GetProperty("jobName").GetString());
        Assert.True(task.GetProperty("published").GetBoolean());

        var list = await admin.GetFromJsonAsync<JsonElement>("/api/serial-profiles");
        var row = list.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("id").GetInt32() == id);
        Assert.Equal(1, row.GetProperty("publishedReferences").GetInt32());
        Assert.Equal(0, row.GetProperty("draftReferences").GetInt32());
        Assert.False(row.GetProperty("referencesUncertain").GetBoolean());

        var blockedRename = await admin.PutAsJsonAsync($"/api/serial-profiles/{id}", Input(name + "-renamed", port, revision: revision));
        Assert.Equal(HttpStatusCode.Conflict, blockedRename.StatusCode);
        Assert.Contains(jobName, await blockedRename.Content.ReadAsStringAsync());
        var blockedDelete = await admin.DeleteAsync($"/api/serial-profiles/{id}");
        Assert.Equal(HttpStatusCode.Conflict, blockedDelete.StatusCode);
        Assert.Contains(jobName, await blockedDelete.Content.ReadAsStringAsync());

        var disabled = await admin.PutAsJsonAsync($"/api/serial-profiles/{id}", Input(name, port, revision: revision));
        Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);

        await using (var db = await _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>().CreateDbContextAsync())
        {
            var job = await db.CalcJobs.SingleAsync(x => x.Name == jobName);
            job.PublishedScript = "context.Output(\"ok\", 1);";
            await db.SaveChangesAsync();
        }
        var draftOnly = await admin.GetFromJsonAsync<JsonElement>($"/api/serial-profiles/{id}/references");
        Assert.False(draftOnly.GetProperty("publishedReferenced").GetBoolean());
        Assert.True(draftOnly.GetProperty("draftReferenced").GetBoolean());
        var renamed = await admin.PutAsJsonAsync($"/api/serial-profiles/{id}", Input(name + "-renamed", port, revision: revision + 1));
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/serial-profiles/{id}")).StatusCode);
        await using (var db = await _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>().CreateDbContextAsync())
        {
            var job = await db.CalcJobs.SingleAsync(x => x.Name == jobName);
            db.CalcJobs.Remove(job);
            await db.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task DynamicSerialNamesAreReportedAsUncertainAndBlockRenameAndDelete()
    {
        var admin = await _site.ClientAsync("admin");
        var name = "serial-dyn-" + Guid.NewGuid().ToString("N")[..8];
        var port = "COM_DYN_" + Guid.NewGuid().ToString("N")[..6];
        var created = await admin.PostAsJsonAsync("/api/serial-profiles", Input(name, port));
        var item = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = item.GetProperty("id").GetInt32();
        var revision = item.GetProperty("revision").GetInt64();
        var jobName = "动态任务-" + Guid.NewGuid().ToString("N")[..6];
        await using (var db = await _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>().CreateDbContextAsync())
        {
            db.CalcJobs.Add(new CalcJob
            {
                Name = jobName, Kind = CalcJobKind.CSharp, Enabled = false,
                Script = "context.Serial(profileName, \"x\");",
                PublishedRevision = 1, PublishedScript = "context.Serial(profileName, \"x\");"
            });
            await db.SaveChangesAsync();
        }

        var references = await admin.GetFromJsonAsync<JsonElement>($"/api/serial-profiles/{id}/references");
        Assert.True(references.GetProperty("uncertain").GetBoolean());
        Assert.True(references.GetProperty("publishedReferenced").GetBoolean());
        var task = Assert.Single(references.GetProperty("tasks").EnumerateArray());
        Assert.True(task.GetProperty("publishedUncertain").GetBoolean());
        Assert.False(task.GetProperty("published").GetBoolean());

        var list = await admin.GetFromJsonAsync<JsonElement>("/api/serial-profiles");
        var row = list.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("id").GetInt32() == id);
        Assert.True(row.GetProperty("referencesUncertain").GetBoolean());
        Assert.Equal(0, row.GetProperty("publishedReferences").GetInt32());

        var blockedRename = await admin.PutAsJsonAsync($"/api/serial-profiles/{id}", Input(name + "-renamed", port, revision: revision));
        Assert.Equal(HttpStatusCode.Conflict, blockedRename.StatusCode);
        Assert.Contains("动态名称", await blockedRename.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"/api/serial-profiles/{id}")).StatusCode);

        await using (var db = await _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>().CreateDbContextAsync())
        {
            var job = await db.CalcJobs.SingleAsync(x => x.Name == jobName);
            db.CalcJobs.Remove(job);
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/serial-profiles/{id}")).StatusCode);
    }

    [Fact]
    public async Task TelemetryShowsStaleAfterConfigChangeAndClearsAfterRemoval()
    {
        var admin = await _site.ClientAsync("admin");
        var name = "serial-tel-" + Guid.NewGuid().ToString("N")[..8];
        var port = "COM_TEL_" + Guid.NewGuid().ToString("N")[..6];
        var created = await admin.PostAsJsonAsync("/api/serial-profiles", Input(name, port));
        var item = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = item.GetProperty("id").GetInt32();
        var telemetry = _site.Services.GetRequiredService<SerialProfileTelemetry>();
        telemetry.Record([new ScriptSerialUse(name, true, 12)],
            new Dictionary<string, SerialProfileVersion>(StringComparer.OrdinalIgnoreCase)
            {
                [name] = SerialProfileVersioning.Database(id, 1)
            });

        var fresh = await admin.GetFromJsonAsync<JsonElement>("/api/serial-profiles");
        var freshRow = fresh.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("id").GetInt32() == id);
        Assert.False(freshRow.GetProperty("lastStale").GetBoolean());
        Assert.Equal(1, freshRow.GetProperty("lastRevision").GetInt64());

        var updated = await admin.PutAsJsonAsync($"/api/serial-profiles/{id}", Input(name, port, revision: 1));
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var stale = await admin.GetFromJsonAsync<JsonElement>("/api/serial-profiles");
        var staleRow = stale.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("id").GetInt32() == id);
        Assert.True(staleRow.GetProperty("lastStale").GetBoolean());
        Assert.Equal(1, staleRow.GetProperty("lastRevision").GetInt64());

        telemetry.Remove(name);
        var cleared = await admin.GetFromJsonAsync<JsonElement>("/api/serial-profiles");
        var clearedRow = cleared.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("id").GetInt32() == id);
        Assert.False(clearedRow.TryGetProperty("lastUsedAt", out var lastUsed) && lastUsed.ValueKind != JsonValueKind.Null);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/serial-profiles/{id}")).StatusCode);
    }

    [Fact]
    public async Task PortsScanReportsStatusAndOwnersAndSupportsExcludingSelf()
    {
        var admin = await _site.ClientAsync("admin");
        var name = "serial-port-" + Guid.NewGuid().ToString("N")[..8];
        var port = "COM_PORT_" + Guid.NewGuid().ToString("N")[..6];
        int id;
        await using (var db = await _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>().CreateDbContextAsync())
        {
            var entity = new SerialProfileConfig { Name = name, Port = port, Enabled = true, Revision = 1 };
            db.SerialProfiles.Add(entity);
            await db.SaveChangesAsync();
            id = entity.Id;
        }
        try
        {
            var scan = await admin.GetFromJsonAsync<JsonElement>("/api/serial-profiles/ports");
            var status = scan.GetProperty("status").GetString();
            Assert.Contains(status, new[] { SerialPortScanStatuses.Discovered, SerialPortScanStatuses.None, SerialPortScanStatuses.Failed });
            Assert.True(scan.TryGetProperty("ports", out var ports) && ports.ValueKind == JsonValueKind.Array);
            var owners = scan.GetProperty("owners").EnumerateArray();
            Assert.Contains(owners, owner => owner.GetProperty("name").GetString() == name
                && owner.GetProperty("port").GetString() == port && owner.GetProperty("kind").GetString() == "profile");

            var excluded = await admin.GetFromJsonAsync<JsonElement>($"/api/serial-profiles/ports?exceptProfileId={id}");
            Assert.DoesNotContain(excluded.GetProperty("owners").EnumerateArray(),
                owner => owner.GetProperty("name").GetString() == name);
        }
        finally
        {
            await using var db = await _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>().CreateDbContextAsync();
            var row = await db.SerialProfiles.SingleOrDefaultAsync(x => x.Id == id);
            if (row is not null) { db.SerialProfiles.Remove(row); await db.SaveChangesAsync(); }
        }
    }
}
