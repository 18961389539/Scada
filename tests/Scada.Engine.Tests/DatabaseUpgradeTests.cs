using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;

namespace Scada.Engine.Tests;

public class DatabaseUpgradeTests
{
    [Fact]

    public async Task ProtocolMigrationPreservesZeroCpuAndSlotAndSupportsS7Tags()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        var factory = new Factory(connection); await using var db = factory.CreateDbContext(); await db.Database.MigrateAsync();
        var device = new Device { Name = "S7200", Protocol = Scada.Core.Enums.ProtocolType.SiemensS7, Cpu = Scada.Core.Enums.S7Cpu.S7200, Slot = 0 };
        db.Devices.Add(device); await db.SaveChangesAsync();
        db.Tags.Add(new Tag { DeviceId = device.Id, Name = "db-bit", Area = Scada.Core.Enums.TagArea.DataBlock, DbNumber = 12, Address = 7, BitOffset = 6, DataType = Scada.Core.Enums.TagDataType.Bool });
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        Assert.Equal(Scada.Core.Enums.S7Cpu.S7200, (await db.Devices.SingleAsync()).Cpu); Assert.Equal(0, (await db.Devices.SingleAsync()).Slot);
        var tag = await db.Tags.SingleAsync(); Assert.Equal(12, tag.DbNumber); Assert.Equal(6, tag.BitOffset);
    }

    [Fact]
    public async Task NewDemoDatabase_HasValidEditablePublishedScreenAndNonOverlappingRegisters()
    {
        var root = Path.Combine(Path.GetTempPath(), "scada-seed-test-" + Guid.NewGuid().ToString("N"));
        // 初始化器对配置库迁移使用 Settings.ConfigDbPath 指向的独立连接（不经工厂），
        // 因此这里必须让工厂与迁移落在同一个文件库上；内存库会得到「迁移了一个库、查另一个库」的假失败。
        var factory = new FileFactory(Path.Combine(root, "config.db"));
        await using var runtimeConnection = TestRuntime.Open(); var runtime = TestRuntime.Factory(runtimeConnection);
        using var services = new ServiceCollection()
            .AddSingleton<IDbContextFactory<ConfigDbContext>>(factory)
            .AddSingleton<IDbContextFactory<RuntimeDbContext>>(runtime)
            .AddSingleton<IConfigSnapshot, ConfigSnapshot>()
            .AddSingleton<IOptions<ScadaSettings>>(Options.Create(new ScadaSettings
            {
                SeedDemoData = true, ConfigDbPath = Path.Combine(root, "config.db"), HistoryRoot = Path.Combine(root, "history"), BackupRoot = Path.Combine(root, "backups")
            })).BuildServiceProvider();
        try
        {
            await DatabaseInitializer.InitializeAsync(services);
            await using var db = factory.CreateDbContext();
            await using var runtimeDb = runtime.CreateDbContext();
            var screens = await db.ProcessScreens.ToListAsync();
            var screen = Assert.Single(screens, x => x.Name == "锅炉运行总览");
            Assert.Equal(screen.DraftJson, screen.PublishedJson); Assert.Equal(screen.Revision, screen.PublishedRevision);
            var document = JsonSerializer.Deserialize<ScreenDocument>(screen.PublishedJson!, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            var tags = await db.Tags.AsNoTracking().ToDictionaryAsync(x => x.Id);
            Assert.Empty(ScreenValidator.Validate(document, tags, new HashSet<int> { screen.Id }));
            Assert.Contains(document.Nodes, x => x.Type == "pump" && x.TagId is not null);
            var registerAddresses = tags.Values.Where(t => t.Area == Core.Enums.TagArea.HoldingRegister)
                .SelectMany(t => Enumerable.Range(t.Address, Scada.Core.Protocols.PointAddress.RegisterCount(t.DataType))).ToList();
            Assert.Equal(registerAddresses.Count, registerAddresses.Distinct().Count());
            var deviceCount = await db.Devices.CountAsync();
            Assert.Equal(10, deviceCount);
            // 每台设备一份运行总览（锅炉除外）+ 全厂驾驶舱/图表展厅/报警中心 + 锅炉总览。
            Assert.Equal(deviceCount + 3, screens.Count);
            foreach (var published in screens)
            {
                var layout = JsonSerializer.Deserialize<ScreenDocument>(published.PublishedJson!, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
                Assert.Empty(ScreenValidator.Validate(layout, tags, screens.Select(x => x.Id).ToHashSet()));
            }
            var assembly = Assert.Single(screens, x => x.Name == "A01 电机智能装配线运行总览");
            var assemblyDocument = JsonSerializer.Deserialize<ScreenDocument>(assembly.PublishedJson!, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            var assemblyDevice = await db.Devices.SingleAsync(x => x.Name == "A01 电机智能装配线");
            var assemblyTags = tags.Values.Where(x => x.DeviceId == assemblyDevice.Id).ToDictionary(x => x.Name);
            Assert.Equal(1600, assemblyDocument.Width);
            Assert.Equal(440, assemblyDocument.Height);
            Assert.Equal(assemblyTags.Values.Select(x => x.Id).Order(), assemblyDocument.Nodes.Where(x => x.TagId is not null).Select(x => x.TagId!.Value).Order());
            foreach (var name in new[] { "累计总产量", "累计良品数", "累计不良品数" })
                Assert.Equal(0, Assert.Single(assemblyDocument.Nodes, x => x.TagId == assemblyTags[name].Id).Decimals);
            Assert.Equal(1, Assert.Single(assemblyDocument.Nodes, x => x.TagId == assemblyTags["压装压力"].Id).Decimals);
            Assert.Contains(assemblyDocument.Nodes, x => x.TagId == assemblyTags["锁付扭矩"].Id && x.Text.Contains("实际"));
            Assert.Contains(assemblyDocument.Nodes, x => x.TagId == assemblyTags["扭矩设定"].Id && x.Text.Contains("设定"));
            Assert.Equal(new[] { new ScreenState(0, "停机", "#b6c4d5"), new ScreenState(1, "运行", "#dce6f0"), new ScreenState(2, "故障", "#ff8e8e") },
                Assert.Single(assemblyDocument.Nodes, x => x.TagId == assemblyTags["运行状态码"].Id).States);
            Assert.Equal(new[] { "未运行", "运行" }, Assert.Single(assemblyDocument.Nodes, x => x.TagId == assemblyTags["装配线运行"].Id).States!.Select(x => x.Label));
            Assert.Equal(new[] { "未等待", "等待中" }, Assert.Single(assemblyDocument.Nodes, x => x.TagId == assemblyTags["缺料等待"].Id).States!.Select(x => x.Label));
            foreach (var id in new[] { "group-production", "group-cycle", "group-process", "group-state", "trend", "compare" })
                Assert.Contains(assemblyDocument.Nodes, x => x.Id == id);
            Assert.All(assemblyDocument.Nodes, x => Assert.Equal("none", x.Action.Type));
            for (var i = 0; i < assemblyDocument.Nodes.Count; i++)
            {
                var left = assemblyDocument.Nodes[i];
                for (var j = i + 1; j < assemblyDocument.Nodes.Count; j++)
                {
                    var right = assemblyDocument.Nodes[j];
                    Assert.False(left.X < right.X + right.Width && left.X + left.Width > right.X
                        && left.Y < right.Y + right.Height && left.Y + left.Height > right.Y, $"{left.Id} overlaps {right.Id}");
                }
            }
            Assert.Equal(3, await db.ProductionProducts.CountAsync());
            Assert.Equal(168, await runtimeDb.DowntimeEvents.CountAsync());
            Assert.Equal(168, await runtimeDb.ProductionCountCorrections.CountAsync());
            Assert.Equal(6, await db.RecipeVersions.CountAsync());
            Assert.Equal(3, await db.ReportTemplates.CountAsync());
            var layouts = await db.HmiLayouts.ToListAsync();
            Assert.Equal(2, layouts.Count);
            var publishedIds = screens.Select(x => x.Id).ToHashSet();
            foreach (var row in layouts)
            {
                Assert.Equal(row.DocumentJson, row.PublishedJson);
                var layoutDocument = JsonSerializer.Deserialize<HmiLayoutDocument>(row.PublishedJson!, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
                Assert.Null(HmiLayoutValidator.Validate(layoutDocument, publishedIds));
            }
            var station = await db.HmiWorkstations.SingleAsync();
            Assert.Equal("demo-console", station.Name);
            Assert.Equal(layouts.Single(x => x.Name == "[DEMO] 全厂控制室").Id, station.LayoutId);
            foreach (var template in await db.ReportTemplates.ToListAsync())
                Scada.Engine.Reports.ReportTemplates.Validate(template, Scada.Engine.Reports.ReportTemplates.Columns(template.ColumnsJson));
            var oee = new Scada.Engine.Oee.OeeService(factory, runtime, services.GetRequiredService<IOptions<ScadaSettings>>());
            var line = await db.ProductionLines.SingleAsync();
            var now = ScadaTime.NowMs();
            var report = await oee.AnalyzeAsync(now - 7L * 86400000, now, [line.Id], null, null, now, oee.Defaults(), default);
            Assert.True(report.Kpi.Good > 1000);
            Assert.InRange(report.Kpi.Oee.GetValueOrDefault(), 0.5, 1);
            Assert.Equal(2, report.Kpi.DowntimePareto.Count);
            Assert.Equal(4, report.Kpi.DowntimeParetoAll!.Count);
            Assert.Equal(2, await db.TraceabilityJobs.CountAsync());
            Assert.All(await db.TraceabilityJobs.ToListAsync(), job => Assert.False(job.Enabled));
            Assert.Equal(168, await runtimeDb.TraceabilityRecords.CountAsync());
            Assert.Equal(7, await runtimeDb.TraceabilityAttempts.CountAsync(x => x.Reply == 3));
            foreach (var record in await runtimeDb.TraceabilityRecords.ToListAsync())
            {
                Assert.False(string.IsNullOrWhiteSpace(record.Sn));
                var values = JsonSerializer.Deserialize<TraceabilityValue[]>(record.ValuesJson, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
                Assert.Equal(9, values.Length);
                Assert.All(values, value => Assert.True(tags.ContainsKey(value.TagId)));
            }
            var signalKeys = DemoSignals.All.Select(x => (x.Area, x.Address)).ToList();
            Assert.Equal(signalKeys.Count, signalKeys.Distinct().Count());
            foreach (var tag in tags.Values)
            {
                var signal = Assert.Single(DemoSignals.All, x => x.Area == tag.Area && x.Address == tag.Address);
                Assert.InRange(signal.ValueAt(-86400), tag.MinValue ?? double.MinValue, tag.MaxValue ?? double.MaxValue);
            }
            await DatabaseInitializer.InitializeAsync(services);
            Assert.Equal(10, await db.Devices.CountAsync());
            Assert.Equal(168, await runtimeDb.TraceabilityRecords.CountAsync());
        }
        finally
        {
            var full = Path.GetFullPath(root);
            if (full.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase)
                && Path.GetFileName(full).StartsWith("scada-seed-test-", StringComparison.Ordinal)) Directory.Delete(full, true);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task DemoInitializationRespectsDisabledFlagAndExistingDevices(bool seedDemoData, bool existingDevice)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var factory = new Factory(connection);
        await using var runtimeConnection = TestRuntime.Open(); var runtime = TestRuntime.Factory(runtimeConnection);
        await using var db = factory.CreateDbContext();
        await db.Database.MigrateAsync();
        if (existingDevice)
        {
            db.Devices.Add(new Device { Name = "customer-owned", Enabled = false });
            await db.SaveChangesAsync();
        }
        var root = Path.Combine(Path.GetTempPath(), "scada-seed-test-" + Guid.NewGuid().ToString("N"));
        using var services = new ServiceCollection()
            .AddSingleton<IDbContextFactory<ConfigDbContext>>(factory)
            .AddSingleton<IDbContextFactory<RuntimeDbContext>>(runtime)
            .AddSingleton<IConfigSnapshot, ConfigSnapshot>()
            .AddSingleton<IOptions<ScadaSettings>>(Options.Create(new ScadaSettings
            {
                SeedDemoData = seedDemoData, ConfigDbPath = Path.Combine(root, "config.db"),
                HistoryRoot = Path.Combine(root, "history"), BackupRoot = Path.Combine(root, "backups")
            })).BuildServiceProvider();
        try
        {
            await DatabaseInitializer.InitializeAsync(services);
            await using var runtimeDb = runtime.CreateDbContext();
            Assert.Equal(existingDevice ? 1 : 0, await db.Devices.CountAsync());
            Assert.Empty(await db.Tags.ToListAsync());
            Assert.Empty(await runtimeDb.TraceabilityRecords.ToListAsync());
            Assert.Empty(await db.ProductionLines.ToListAsync());
            if (existingDevice) Assert.Equal("customer-owned", (await db.Devices.SingleAsync()).Name);
        }
        finally
        {
            if (Path.GetFullPath(root).StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase)
                && Path.GetFileName(root).StartsWith("scada-seed-test-", StringComparison.Ordinal)) Directory.Delete(root, true);
        }
    }

    private sealed class Factory(SqliteConnection connection) : IDbContextFactory<ConfigDbContext>
    {
        public ConfigDbContext CreateDbContext() => new(new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite(connection).Options);
    }

    private sealed class FileFactory(string path) : IDbContextFactory<ConfigDbContext>
    {
        private readonly DbContextOptions<ConfigDbContext> _options =
            new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite($"Data Source={path};Pooling=False").Options;
        public ConfigDbContext CreateDbContext() => new(_options);
    }
}
