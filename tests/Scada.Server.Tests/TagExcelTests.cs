using ClosedXML.Excel;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Configuration;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Data;
using Scada.Engine.Control;
using Scada.Server.Services;
using System.Text.Json;

namespace Scada.Server.Tests;

public class TagExcelTests
{
    [Fact]
    public async Task ImportRejectsWorkbookAboveConfiguredRowLimit()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync(); var factory = new Factory(connection);
        await using var db = factory.CreateDbContext(); await db.Database.MigrateAsync();
        await using var runtimeConnection = TestRuntime.Open(); var runtimeFactory = TestRuntime.Factory(runtimeConnection);
        var device = new Device { Name = "plc", Enabled = false }; db.Devices.Add(device); await db.SaveChangesAsync();
        var service = new TagExcelService(Microsoft.Extensions.Options.Options.Create(new Scada.Core.Options.ScadaSettings { TagImportMaxRows = 2 }));
        var tags = Enumerable.Range(1, 3).Select(i => new Tag { DeviceId = device.Id, Name = $"t{i}", Address = i }).ToArray();
        using var stream = new MemoryStream(service.Export([device], tags));
        var result = await service.ImportAsync(stream, factory, runtimeFactory, default);
        Assert.Equal(0, result.Created); Assert.Contains(result.Errors, x => x.Contains("行上限"));
        db.ChangeTracker.Clear(); Assert.Empty(await db.Tags.ToListAsync());
    }

    [Fact]
    public async Task CalculationsRoundTripAcrossDifferentIdsPreservesDependenciesDisabledStateAndAudit()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync(); var factory = new Factory(connection);
        await using var db = factory.CreateDbContext(); await db.Database.MigrateAsync();
        await using var runtimeConnection = TestRuntime.Open(); var runtimeFactory = TestRuntime.Factory(runtimeConnection); await using var runtime = runtimeFactory.CreateDbContext();
        var device = new Device { Name = "plc", Enabled = false }; db.Devices.Add(device); await db.SaveChangesAsync();
        db.Tags.Add(new() { Id = 100, DeviceId = device.Id, Name = "unrelated" }); await db.SaveChangesAsync();
        var physical = new Tag { Id = 1, DeviceId = device.Id, Name = "source", Address = 32 };
        var first = new Tag { Id = 2, Kind = TagKind.Calculated, Name = "first", Expression = "#1 * 2", DataType = TagDataType.Double };
        var second = new Tag { Id = 3, Kind = TagKind.Calculated, Name = "second", Expression = "#2 + #1", DataType = TagDataType.Double, CalculationEnabled = false, CalculationIntervalMs = 250, InputMaxAgeMs = 3000, Unit = "kW" };
        var service = new TagExcelService(); using var stream = new MemoryStream(service.Export([device], [physical, first, second]));
        var result = await service.ImportAsync(stream, factory, runtimeFactory, default, 42, "engineer"); Assert.Empty(result.Errors); Assert.Equal(3, result.Created);
        db.ChangeTracker.Clear(); var source = await db.Tags.SingleAsync(x => x.Name == "source"); var a = await db.Tags.SingleAsync(x => x.Name == "first"); var b = await db.Tags.SingleAsync(x => x.Name == "second");
        Assert.True(source.Id > 100); Assert.Equal($"#{source.Id} * 2", a.Expression); Assert.Equal($"#{a.Id} + #{source.Id}", b.Expression);
        Assert.Null(b.DeviceId); Assert.False(b.CalculationEnabled); Assert.False(b.Writable); Assert.Equal(250, b.CalculationIntervalMs); Assert.Equal("kW", b.Unit);
        Assert.Equal(3, await db.TagDependencies.CountAsync());
        var logs = await runtime.OperationLogs.AsNoTracking().OrderBy(x => x.Id).ToListAsync();
        Assert.Equal(3, logs.Count);
        Assert.Equal(2, logs.Count(x => x.Action.StartsWith("导入计算测点：")));
        Assert.All(logs, x => { Assert.Equal(42, x.UserId); Assert.Equal("engineer", x.UserName); });
        var summary = logs.Single(x => x.Action == "导入测点 Excel");
        Assert.Equal("成功", summary.Result);
        Assert.Equal("Tag", summary.TargetType);
        Assert.Null(summary.TagId);
        Assert.Contains("\"Created\":3", summary.Details);
        Assert.Contains("\"calculationRowLogs\":2", summary.Details);
        Assert.Contains("计算测点已按行记录，本条仅为整表汇总", summary.Details);
        using var again = new MemoryStream(service.Export([device], await db.Tags.AsNoTracking().ToListAsync()));
        var update = await service.ImportAsync(again, factory, runtimeFactory, default); Assert.Empty(update.Errors); Assert.Equal(4, update.Updated);
        db.ChangeTracker.Clear(); Assert.Equal(2, (await db.Tags.FindAsync(a.Id))!.CalculationRevision); Assert.Equal(3, await db.TagDependencies.CountAsync());
    }

    [Theory]
    [InlineData("missing")][InlineData("cycle")][InlineData("invalid-enable")][InlineData("fraction-id")][InlineData("duplicate-id")][InlineData("physical-error")]
    public async Task InvalidCalculationWorkbookRollsBackPhysicalAndCalculatedChangesTogether(string fault)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync(); var factory = new Factory(connection);
        await using var db = factory.CreateDbContext(); await db.Database.MigrateAsync();
        await using var runtimeConnection = TestRuntime.Open(); var runtimeFactory = TestRuntime.Factory(runtimeConnection); await using var runtime = runtimeFactory.CreateDbContext();
        var device = new Device { Name = "plc", Enabled = false }; db.Devices.Add(device); await db.SaveChangesAsync();
        var physical = new Tag { Id = 1, DeviceId = device.Id, Name = "source", Address = 12 }; db.Tags.Add(physical); await db.SaveChangesAsync();
        var calculated = new Tag { Id = 2, Kind = TagKind.Calculated, Name = "computed", Expression = "#1+1", DataType = TagDataType.Double };
        var service = new TagExcelService(); using var exported = new MemoryStream(service.Export([device], [physical, calculated])); using var book = new XLWorkbook(exported);
        book.Worksheet(1).Cell(2, 5).Value = 99; var sheet = book.Worksheet("计算测点");
        switch (fault)
        {
            case "missing": sheet.Cell(2, 3).Value = "#999"; break;
            case "cycle": sheet.Cell(2, 3).Value = "#2"; break;
            case "invalid-enable": sheet.Cell(2, 6).Value = "maybe"; break;
            case "fraction-id": sheet.Cell(2, 1).Value = 2.5; break;
            case "duplicate-id": sheet.Cell(2, 1).Value = 1; break;
            case "physical-error": book.Worksheet(1).Cell(2, 4).Value = "unknown"; break;
        }
        using var stream = new MemoryStream(); book.SaveAs(stream); stream.Position = 0;
        var result = await service.ImportAsync(stream, factory, runtimeFactory, default); Assert.NotEmpty(result.Errors); Assert.Equal(0, result.Created); Assert.Equal(0, result.Updated);
        db.ChangeTracker.Clear(); Assert.Equal(12, (await db.Tags.SingleAsync()).Address); Assert.Empty(await db.TagDependencies.ToListAsync()); Assert.Empty(await runtime.OperationLogs.ToListAsync());
    }

    [Fact]
    public async Task S7ExcelRoundTripPreservesDbAndBitOffsets()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        var factory = new Factory(connection); await using var db = factory.CreateDbContext(); await db.Database.MigrateAsync();
        await using var runtimeConnection = TestRuntime.Open(); var runtimeFactory = TestRuntime.Factory(runtimeConnection); await using var runtime = runtimeFactory.CreateDbContext();
        var device = new Device { Name = "S7", Protocol = ProtocolType.SiemensS7, Enabled = false }; db.Devices.Add(device); await db.SaveChangesAsync();
        var tag = new Tag { DeviceId = device.Id, Name = "bit", Area = TagArea.DataBlock, Address = 100, DbNumber = 17, BitOffset = 6, DataType = TagDataType.Bool, Writable = true };
        db.Tags.Add(tag); await db.SaveChangesAsync();
        var service = new TagExcelService(); var bytes = service.Export([device], [tag]);
        using var stream = new MemoryStream(bytes); var result = await service.ImportAsync(stream, factory, runtimeFactory, default);
        Assert.Equal(1, result.Updated); Assert.Empty(result.Errors);
        db.ChangeTracker.Clear(); var read = await db.Tags.SingleAsync(); Assert.Equal(17, read.DbNumber); Assert.Equal(6, read.BitOffset); Assert.Equal(100, read.Address);
    }

    [Fact]
    public async Task InvalidImportedUpdateCannotMutateExistingTrackedTag()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        var factory = new Factory(connection); await using var db = factory.CreateDbContext(); await db.Database.MigrateAsync();
        await using var runtimeConnection = TestRuntime.Open(); var runtimeFactory = TestRuntime.Factory(runtimeConnection); await using var runtime = runtimeFactory.CreateDbContext();
        var device = new Device { Name = "S7", Protocol = ProtocolType.SiemensS7, Enabled = false }; db.Devices.Add(device); await db.SaveChangesAsync();
        var tag = new Tag { DeviceId = device.Id, Name = "bit", Area = TagArea.DataBlock, Address = 100, DbNumber = 17, BitOffset = 6, DataType = TagDataType.Bool };
        db.Tags.Add(tag); await db.SaveChangesAsync(); var service = new TagExcelService();
        using var source = new MemoryStream(service.Export([device], [tag])); using var book = new XLWorkbook(source);
        var sheet = book.Worksheet(1); sheet.Cell(2, 17).Value = 99; sheet.Cell(2, 3).Value = "invalid edit must not persist";
        sheet.Row(2).CopyTo(sheet.Row(3)); sheet.Cell(3, 2).Value = "new-valid"; sheet.Cell(3, 17).Value = 1;
        using var stream = new MemoryStream(); book.SaveAs(stream); stream.Position = 0;
        var result = await service.ImportAsync(stream, factory, runtimeFactory, default);
        Assert.Equal(1, result.Created); Assert.Equal(0, result.Updated); Assert.Equal(1, result.Skipped); Assert.Single(result.Errors);
        db.ChangeTracker.Clear(); var read = await db.Tags.SingleAsync(x => x.Name == "bit"); Assert.Equal(6, read.BitOffset); Assert.Null(read.Description);
        Assert.Equal(1, (await db.Tags.SingleAsync(x => x.Name == "new-valid")).BitOffset);
    }

    [Fact]
    public async Task LegacyFifteenColumnExcelStillImportsModbusTags()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        var factory = new Factory(connection); await using var db = factory.CreateDbContext(); await db.Database.MigrateAsync();
        await using var runtimeConnection = TestRuntime.Open(); var runtimeFactory = TestRuntime.Factory(runtimeConnection); await using var runtime = runtimeFactory.CreateDbContext();
        var device = new Device { Name = "modbus", Enabled = false }; db.Devices.Add(device); await db.SaveChangesAsync();
        using var source = new MemoryStream(new TagExcelService().Export([device], [new Tag { DeviceId = device.Id, Name = "legacy", Address = 123 }]));
        using var book = new XLWorkbook(source); book.Worksheet(1).Columns(16, 18).Delete();
        using var stream = new MemoryStream(); book.SaveAs(stream); stream.Position = 0;
        var result = await new TagExcelService().ImportAsync(stream, factory, runtimeFactory, default);
        Assert.Equal(1, result.Created); Assert.Empty(result.Errors);
        var tag = await db.Tags.SingleAsync(); Assert.Equal(123, tag.Address); Assert.Equal(1, tag.DbNumber); Assert.Equal(0, tag.BitOffset);
    }

    [Fact]
    public async Task OpcNodeIdsSurviveExcelRoundTrip()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        var factory = new Factory(connection); await using var db = factory.CreateDbContext(); await db.Database.MigrateAsync();
        await using var runtimeConnection = TestRuntime.Open(); var runtimeFactory = TestRuntime.Factory(runtimeConnection); await using var runtime = runtimeFactory.CreateDbContext();
        var device = new Device { Name = "opc", Protocol = ProtocolType.OpcUa, Enabled = false }; db.Devices.Add(device); await db.SaveChangesAsync();
        var tag = new Tag { DeviceId = device.Id, Name = "Temperature", Area = TagArea.OpcNode, NodeId = "nsu=urn:plant;s=Boiler.Temperature", DataType = TagDataType.Float };
        var service = new TagExcelService(); using var stream = new MemoryStream(service.Export([device], [tag]));
        var result = await service.ImportAsync(stream, factory, runtimeFactory, default); Assert.Equal(1, result.Created); Assert.Empty(result.Errors);
        Assert.Equal(tag.NodeId, (await db.Tags.SingleAsync()).NodeId);
    }

    [Fact]
    public async Task ImportRejectsFiveEffectiveLanesIncludingDeviceDefault()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        var factory = new Factory(connection); await using var db = factory.CreateDbContext(); await db.Database.MigrateAsync();
        await using var runtimeConnection = TestRuntime.Open(); var runtimeFactory = TestRuntime.Factory(runtimeConnection); await using var runtime = runtimeFactory.CreateDbContext();
        var device = new Device { Name = "档位泵", PollIntervalMs = 1000, Enabled = false }; db.Devices.Add(device); await db.SaveChangesAsync();
        db.Tags.AddRange(Physical(device.Id, "a", 1, 100), Physical(device.Id, "b", 2, 200), Physical(device.Id, "c", 3, 300), Physical(device.Id, "d", 4, 400));
        await db.SaveChangesAsync();

        var service = new TagExcelService();
        using var stream = new MemoryStream(service.Export([device], [
            Physical(device.Id, "a", 1, 100), Physical(device.Id, "b", 2, 200), Physical(device.Id, "c", 3, 300), Physical(device.Id, "d", 4, 400),
            Physical(device.Id, "follow", 5, null)
        ]));
        var result = await service.ImportAsync(stream, factory, runtimeFactory, default);
        Assert.Equal(0, result.Created); Assert.Equal(0, result.Updated); Assert.NotEmpty(result.Errors);
        Assert.Contains(result.Errors, x => x.Contains("档位泵") && x.Contains("1000ms（设备默认）") && x.Contains("5 档"));
        db.ChangeTracker.Clear();
        Assert.Equal(4, await db.Tags.CountAsync());
        Assert.False(await db.Tags.AnyAsync(x => x.Name == "follow"));
        Assert.Empty(await runtime.OperationLogs.ToListAsync());
    }

    [Fact]
    public async Task ImportAllowsFourEffectiveLanesIncludingDeviceDefault()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        var factory = new Factory(connection); await using var db = factory.CreateDbContext(); await db.Database.MigrateAsync();
        await using var runtimeConnection = TestRuntime.Open(); var runtimeFactory = TestRuntime.Factory(runtimeConnection); await using var runtime = runtimeFactory.CreateDbContext();
        var device = new Device { Name = "四档泵", PollIntervalMs = 1000, Enabled = false }; db.Devices.Add(device); await db.SaveChangesAsync();
        var service = new TagExcelService();
        using var stream = new MemoryStream(service.Export([device], [
            Physical(device.Id, "a", 1, 100), Physical(device.Id, "b", 2, 200), Physical(device.Id, "c", 3, 300), Physical(device.Id, "follow", 4, null)
        ]));
        var result = await service.ImportAsync(stream, factory, runtimeFactory, default);
        Assert.Equal(4, result.Created); Assert.Empty(result.Errors);
        db.ChangeTracker.Clear();
        Assert.Equal(4, await db.Tags.CountAsync());
        Assert.Null((await db.Tags.SingleAsync(x => x.Name == "follow")).ScanRateMs);
    }

    [Fact]
    public async Task PhysicalImportWritesOneSummaryAuditWithoutPerRowLogs()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        var factory = new Factory(connection); await using var db = factory.CreateDbContext(); await db.Database.MigrateAsync();
        await using var runtimeConnection = TestRuntime.Open(); var runtimeFactory = TestRuntime.Factory(runtimeConnection); await using var runtime = runtimeFactory.CreateDbContext();
        var device = new Device { Name = "modbus", Enabled = false }; db.Devices.Add(device); await db.SaveChangesAsync();
        db.Tags.Add(new Tag { DeviceId = device.Id, Name = "temp", Area = TagArea.HoldingRegister, Address = 1, DataType = TagDataType.UInt16 });
        await db.SaveChangesAsync();
        var service = new TagExcelService();
        using var source = new MemoryStream(service.Export([device], [
            new Tag { DeviceId = device.Id, Name = "temp", Area = TagArea.HoldingRegister, Address = 2, DataType = TagDataType.UInt16 },
            new Tag { DeviceId = device.Id, Name = "flow", Area = TagArea.HoldingRegister, Address = 3, DataType = TagDataType.UInt16 }
        ]));
        using var book = new XLWorkbook(source);
        var sheet = book.Worksheet(1);
        sheet.Row(3).CopyTo(sheet.Row(4));
        sheet.Cell(4, 1).Value = "missing-device";
        sheet.Cell(4, 2).Value = "orphan";
        using var stream = new MemoryStream(); book.SaveAs(stream); stream.Position = 0;
        var result = await service.ImportAsync(stream, factory, runtimeFactory, default, 7, "operator", "tags-plant.xlsx");
        Assert.Equal(1, result.Created); Assert.Equal(1, result.Updated); Assert.Equal(1, result.Skipped); Assert.Single(result.Errors);
        var logs = await runtime.OperationLogs.AsNoTracking().ToListAsync();
        var summary = Assert.Single(logs);
        Assert.Equal("导入测点 Excel", summary.Action);
        Assert.Equal(7, summary.UserId);
        Assert.Equal("operator", summary.UserName);
        Assert.Equal("成功", summary.Result);
        Assert.Equal("Tag", summary.TargetType);
        Assert.Null(summary.TagId);
        Assert.Contains("\"file\":\"tags-plant.xlsx\"", summary.Details);
        Assert.Contains("\"Created\":1", summary.Details);
        Assert.Contains("\"Updated\":1", summary.Details);
        Assert.Contains("\"Skipped\":1", summary.Details);
        Assert.Contains("missing-device", summary.Details);
        Assert.DoesNotContain("calculationRowLogs", summary.Details);
        Assert.DoesNotContain("计算测点已按行记录", summary.Details);
        Assert.DoesNotContain(logs, x => x.Action.StartsWith("导入计算测点："));
    }

    [Fact]
    public async Task PreviewDoesNotWriteAndApplyPersistsAfterConfirm()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        var factory = new Factory(connection); await using var db = factory.CreateDbContext(); await db.Database.MigrateAsync();
        await using var runtimeConnection = TestRuntime.Open(); var runtimeFactory = TestRuntime.Factory(runtimeConnection);
        var device = new Device { Name = "modbus", Enabled = false }; db.Devices.Add(device); await db.SaveChangesAsync();
        var service = new TagExcelService();
        using var source = new MemoryStream(service.Export([device], [
            new Tag { DeviceId = device.Id, Name = "flow", Area = TagArea.HoldingRegister, Address = 3, DataType = TagDataType.UInt16 }
        ]));
        var preview = await service.PreviewAsync(source, "tags.xlsx", owner: 7, factory, runtimeFactory, default);
        Assert.Equal(1, preview.Created);
        Assert.Equal(0, preview.Updated);
        Assert.True(preview.CanApply);
        Assert.Contains(ExcelImportImpact.ReloadWarning, preview.Warnings);
        db.ChangeTracker.Clear();
        Assert.Empty(await db.Tags.ToListAsync());
        Assert.Empty(await runtimeFactory.CreateDbContext().OperationLogs.ToListAsync());

        var applied = await service.ApplyPreviewAsync(7, preview.Id, factory, runtimeFactory, 7, "engineer", default);
        Assert.Equal(1, applied.Created);
        db.ChangeTracker.Clear();
        Assert.Single(await db.Tags.ToListAsync());
    }

    [Fact]
    public async Task ApplyPreviewRejectsWhenRevisionChangedAfterPreview()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        var factory = new Factory(connection); await using var db = factory.CreateDbContext(); await db.Database.MigrateAsync();
        await using var runtimeConnection = TestRuntime.Open(); var runtimeFactory = TestRuntime.Factory(runtimeConnection);
        var device = new Device { Name = "modbus", Enabled = false }; db.Devices.Add(device); await db.SaveChangesAsync();
        var tag = new Tag { DeviceId = device.Id, Name = "flow", Area = TagArea.HoldingRegister, Address = 3, DataType = TagDataType.UInt16, CalculationRevision = 1 };
        db.Tags.Add(tag); await db.SaveChangesAsync();
        var service = new TagExcelService();
        using var source = new MemoryStream(service.Export([device], [
            new Tag { Id = tag.Id, DeviceId = device.Id, Name = "flow", Area = TagArea.HoldingRegister, Address = 5, DataType = TagDataType.UInt16, CalculationRevision = 1 }
        ]));
        var preview = await service.PreviewAsync(source, "tags.xlsx", owner: 7, factory, runtimeFactory, default);
        Assert.True(preview.Updated >= 1);
        tag.CalculationRevision = 2;
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<ConfigRevisionConflictException>(() =>
            service.ApplyPreviewAsync(7, preview.Id, factory, runtimeFactory, 7, "engineer", default));
        db.ChangeTracker.Clear();
        Assert.Equal(3, (await db.Tags.SingleAsync(x => x.Id == tag.Id)).Address);
    }

    [Fact]
    public async Task ApplyPreviewRejectsWhenTagTableChangedAfterPreview()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        var factory = new Factory(connection); await using var db = factory.CreateDbContext(); await db.Database.MigrateAsync();
        await using var runtimeConnection = TestRuntime.Open(); var runtimeFactory = TestRuntime.Factory(runtimeConnection);
        var device = new Device { Name = "modbus", Enabled = false }; db.Devices.Add(device); await db.SaveChangesAsync();
        var service = new TagExcelService();
        using var source = new MemoryStream(service.Export([device], [
            new Tag { DeviceId = device.Id, Name = "flow", Area = TagArea.HoldingRegister, Address = 3, DataType = TagDataType.UInt16 }
        ]));
        var preview = await service.PreviewAsync(source, "tags.xlsx", owner: 7, factory, runtimeFactory, default);
        db.Tags.Add(new Tag { DeviceId = device.Id, Name = "temp", Area = TagArea.HoldingRegister, Address = 1, DataType = TagDataType.UInt16 });
        await db.SaveChangesAsync();
        // 预览时没有已有测点令牌；新增无关测点不构成修订冲突，确认后仍应写入 flow。
        var applied = await service.ApplyPreviewAsync(7, preview.Id, factory, runtimeFactory, 7, "engineer", default);
        Assert.Equal(1, applied.Created);
        db.ChangeTracker.Clear();
        Assert.Contains(await db.Tags.ToListAsync(), x => x.Name == "flow");
        Assert.Contains(await db.Tags.ToListAsync(), x => x.Name == "temp");
    }

    [Fact]
    public async Task ImportFaultsPinpointRowAndFieldAndBatchFailureLeavesNoRecords()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        var factory = new Factory(connection); await using var db = factory.CreateDbContext(); await db.Database.MigrateAsync();
        await using var runtimeConnection = TestRuntime.Open(); var runtimeFactory = TestRuntime.Factory(runtimeConnection);
        var device = new Device { Name = "plc", PollIntervalMs = 1000, Enabled = false };
        db.Devices.Add(device); await db.SaveChangesAsync();
        var existing = new Tag { DeviceId = device.Id, Name = "temp", Area = TagArea.HoldingRegister, Address = 10, DataType = TagDataType.UInt16, Unit = "℃", Scale = 1, Writable = false };
        db.Tags.Add(existing); await db.SaveChangesAsync();

        using var book = EmptyWorkbook(device);
        var sheet = book.Worksheet(1);
        PutRow(sheet, 2, device.Name, "ok", address: 100);
        PutRow(sheet, 3, device.Name, "dup-a", address: 200, writable: "是");
        PutRow(sheet, 4, device.Name, "dup-b", address: 200, writable: "是");
        PutRow(sheet, 5, device.Name, "cross", address: 65535, dataType: "Float");
        PutRow(sheet, 6, device.Name, "long-text", address: 300, dataType: "String", textLength: 251, unit: new string('温', 33));
        sheet.Cell(6, 3).Value = new string('长', 501);
        PutRow(sheet, 7, device.Name, "temp", address: 10, scale: 0.1, unit: "m", writable: "是");
        var bytes = Save(book);

        using var previewStream = new MemoryStream(bytes);
        var preview = await new TagExcelService().PreviewAsync(previewStream, "faults.xlsx", owner: 1, factory, runtimeFactory, default);
        Assert.False(preview.CanApply);
        Assert.Equal(0, preview.Created);
        Assert.Equal(0, preview.Updated);

        using var stream = new MemoryStream(bytes);
        var result = await new TagExcelService().ImportAsync(stream, factory, runtimeFactory, default);
        Assert.Equal(0, result.Created);
        Assert.Equal(0, result.Updated);
        Assert.NotEmpty(result.Errors);

        var issues = preview.Issues!;
        Assert.Contains(issues, x => x.Row == 3 && x.Field == "地址" && x.Code == "tag.address.overlap" && x.Message.Contains("第 4 行"));
        Assert.Contains(issues, x => x.Row == 4 && x.Field == "地址" && x.Code == "tag.address.overlap" && x.Message.Contains("第 3 行"));
        Assert.Contains(issues, x => x.Row == 5 && x.Field == "地址" && x.Code == "tag.address.range");
        Assert.Contains(issues, x => x.Row == 6 && x.Field == "文本长度(字节)" && x.Code == "tag.text.length");
        Assert.Contains(issues, x => x.Row == 6 && x.Field == "单位" && x.Code == "tag.unit.tooLong");
        Assert.Contains(issues, x => x.Row == 6 && x.Field == "描述" && x.Code == "tag.description.tooLong");
        Assert.Contains(preview.Errors, x => x.Contains("第 5 行「地址」") && x.Contains("65535"));
        Assert.Contains(preview.Errors, x => x.Contains("第 6 行「文本长度(字节)」"));

        db.ChangeTracker.Clear();
        var stored = Assert.Single(await db.Tags.ToListAsync());
        Assert.Equal(existing.Id, stored.Id);
        Assert.Equal(1, stored.Scale);
        Assert.Equal("℃", stored.Unit);
        Assert.False(stored.Writable);
        Assert.Empty(await runtimeFactory.CreateDbContext().OperationLogs.ToListAsync());
    }

    [Fact]
    public async Task PreviewReportsMeaningChangesRangeImpactsSamplesAndAppliesByteOrder()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        var factory = new Factory(connection); await using var db = factory.CreateDbContext(); await db.Database.MigrateAsync();
        await using var runtimeConnection = TestRuntime.Open(); var runtimeFactory = TestRuntime.Factory(runtimeConnection);
        var device = new Device { Name = "plc", PollIntervalMs = 1000, Enabled = false, ByteOrder = ByteOrder.ABCD };
        db.Devices.Add(device); await db.SaveChangesAsync();
        var flow = new Tag
        {
            DeviceId = device.Id, Name = "flow", Area = TagArea.HoldingRegister, Address = 10, DataType = TagDataType.UInt16,
            Scale = 1, Offset = 0, Unit = "L/h", Writable = false, MinValue = 0, MaxValue = 100
        };
        db.Tags.Add(flow); await db.SaveChangesAsync();

        db.AlarmRules.AddRange(
            new AlarmRule { TagId = flow.Id, Key = "high", Type = AlarmRuleType.High, Level = AlarmLevel.Warning, Threshold = 90 },
            new AlarmRule { TagId = flow.Id, Key = "low", Type = AlarmRuleType.Low, Level = AlarmLevel.Warning, Threshold = 5 });
        var parameters = new List<RecipeParameter>
        {
            new() { Key = "target", Name = "目标流量", TagId = flow.Id, Min = 0, Max = 100, DefaultValue = 80, Unit = "L/h" }
        };
        var template = new RecipeTemplate { Name = "配液", ParametersJson = JsonSerializer.Serialize(parameters, RecipeService.Json) };
        db.RecipeTemplates.Add(template); await db.SaveChangesAsync();
        var recipe = new Recipe { TemplateId = template.Id, Name = "标准配方", CurrentVersion = 1, PublishedVersion = 1 };
        db.Recipes.Add(recipe); await db.SaveChangesAsync();
        db.RecipeVersions.Add(new RecipeVersion
        {
            RecipeId = recipe.Id, Version = 1, Status = RecipeVersionStatus.Published,
            ValuesJson = JsonSerializer.Serialize(new List<RecipeValue> { new() { Key = "target", Value = 80 } }, RecipeService.Json),
            ParametersJson = JsonSerializer.Serialize(parameters, RecipeService.Json)
        });
        var screenDocument = new ScreenDocument
        {
            Nodes =
            [
                new ScreenNode
                {
                    Id = "trend-1", Type = "chart-line", Tags = [flow.Id],
                    ChartOptions = new ScreenChartOptions { TargetLines = [new ScreenTargetLine(90, "#ef4444", "上限")] }
                }
            ]
        };
        db.ProcessScreens.Add(new ProcessScreen
        {
            Name = "主画面",
            DraftJson = JsonSerializer.Serialize(screenDocument, new JsonSerializerOptions(JsonSerializerDefaults.Web))
        });
        await db.SaveChangesAsync();

        var service = new TagExcelService();
        using var source = new MemoryStream(service.Export([device], [flow]));
        using var book = new XLWorkbook(source);
        var sheet = book.Worksheet(1);
        sheet.Cell(2, 5).Value = 12;
        sheet.Cell(2, 7).Value = 0.1;
        sheet.Cell(2, 9).Value = "m³/h";
        sheet.Cell(2, 10).Value = "是";
        sheet.Cell(2, 15).Value = 50;
        sheet.Cell(2, 22).Value = "CDAB";
        var bytes = Save(book);

        using var previewStream = new MemoryStream(bytes);
        var preview = await service.PreviewAsync(previewStream, "flow.xlsx", owner: 7, factory, runtimeFactory, default);
        Assert.True(preview.CanApply);
        Assert.Equal(1, preview.Updated);
        Assert.Empty(preview.Errors);
        Assert.NotNull(preview.Issues);

        var change = Assert.Single(preview.Changes!);
        Assert.Equal(2, change.Row);
        Assert.Equal("updated", change.Action);
        var fields = change.Fields.ToDictionary(x => x.Field);
        Assert.Equal(("10", "12"), (fields["地址"].Before, fields["地址"].After));
        Assert.True(fields["地址"].MeaningChange);
        Assert.Equal(("1", "0.1"), (fields["系数"].Before, fields["系数"].After));
        Assert.Equal(("L/h", "m³/h"), (fields["单位"].Before, fields["单位"].After));
        Assert.Equal(("否", "是"), (fields["可写"].Before, fields["可写"].After));
        Assert.True(fields["可写"].ReadOnlyToWritable);
        Assert.Equal(("ABCD", "CDAB"), (fields["字节序"].Before, fields["字节序"].After));
        Assert.Equal(("100", "50"), (fields["最大值"].Before, fields["最大值"].After));
        Assert.Equal(("L/h", "m³/h"), (fields["单位"].Before, fields["单位"].After));

        var deviceChange = Assert.Single(preview.DeviceChanges!);
        Assert.Equal(2, deviceChange.Row);
        Assert.Equal("字节序", deviceChange.Field);
        Assert.Equal("ABCD", deviceChange.Before);
        Assert.Equal("CDAB", deviceChange.After);

        var impacts = preview.Impacts!;
        Assert.Contains(impacts, x => x.Category == "alarm" && x.Detail.Contains("报警阈值 90") && x.Detail.Contains("0～50"));
        Assert.DoesNotContain(impacts, x => x.Category == "alarm" && x.Detail.Contains("报警阈值 5 "));
        Assert.Contains(impacts, x => x.Category == "recipe" && x.Detail.Contains("模板上下限 0～100"));
        Assert.Contains(impacts, x => x.Category == "recipe" && x.Detail.Contains("默认目标 80"));
        Assert.Contains(impacts, x => x.Category == "recipe" && x.Detail.Contains("目标值 80"));
        Assert.Contains(impacts, x => x.Category == "trend" && x.Name == "趋势上下限" && x.Detail.Contains("0～100 → 0～50"));
        Assert.Contains(impacts, x => x.Category == "trend" && x.Detail.Contains("趋势目标线 90"));

        var sample = Assert.Single(preview.Samples!);
        Assert.Equal("UInt16", sample.DataType);
        Assert.Equal("100", sample.RawValue);
        Assert.Equal("10", sample.ConvertedValue);
        Assert.Equal("m³/h", sample.Unit);
        Assert.True(sample.WriteBackOk);
        Assert.Contains("100", sample.WriteBack);
        Assert.Contains("CDAB", sample.WriteBack);

        db.ChangeTracker.Clear();
        Assert.Equal(ByteOrder.ABCD, (await db.Devices.SingleAsync()).ByteOrder);
        Assert.Equal(1, (await db.Tags.SingleAsync()).Scale);
        Assert.Equal(100, (await db.Tags.SingleAsync()).MaxValue);

        var applied = await service.ApplyPreviewAsync(7, preview.Id, factory, runtimeFactory, 7, "engineer", default);
        Assert.Equal(1, applied.Updated);
        Assert.Empty(applied.Errors);
        db.ChangeTracker.Clear();
        var savedDevice = await db.Devices.SingleAsync();
        var savedFlow = await db.Tags.SingleAsync();
        Assert.Equal(ByteOrder.CDAB, savedDevice.ByteOrder);
        Assert.Equal(12, savedFlow.Address);
        Assert.Equal(0.1, savedFlow.Scale);
        Assert.Equal("m³/h", savedFlow.Unit);
        Assert.True(savedFlow.Writable);
        Assert.Equal(50, savedFlow.MaxValue);
        // 量程影响只提示，不自动改报警阈值和配方目标。
        Assert.Equal(90, (await db.AlarmRules.SingleAsync(x => x.Type == AlarmRuleType.High)).Threshold);
        var storedTemplate = await db.RecipeTemplates.SingleAsync();
        Assert.Equal(80, RecipeService.Parameters(storedTemplate).Single().DefaultValue);
    }

    [Fact]
    public async Task StringSamplesShowReadOnlyAndUtf8Truncation()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        var factory = new Factory(connection); await using var db = factory.CreateDbContext(); await db.Database.MigrateAsync();
        await using var runtimeConnection = TestRuntime.Open(); var runtimeFactory = TestRuntime.Factory(runtimeConnection);
        var device = new Device { Name = "plc", PollIntervalMs = 1000, Enabled = false };
        db.Devices.Add(device); await db.SaveChangesAsync();

        using var book = EmptyWorkbook(device);
        var sheet = book.Worksheet(1);
        PutRow(sheet, 2, device.Name, "note-ro", address: 20, dataType: "String", textLength: 16, writable: "否");
        PutRow(sheet, 3, device.Name, "note-short", address: 40, dataType: "String", textLength: 7, writable: "是");
        using var stream = new MemoryStream(Save(book));
        var service = new TagExcelService();
        var preview = await service.PreviewAsync(stream, "strings.xlsx", owner: 1, factory, runtimeFactory, default);
        Assert.Equal(2, preview.Created);
        Assert.Empty(preview.Errors);
        Assert.Equal(2, preview.Samples!.Count);
        var readOnly = preview.Samples!.Single(x => x.Name == "note-ro");
        Assert.Equal("中文样例（12 字节）", readOnly.RawValue);
        Assert.Equal("中文样例", readOnly.ConvertedValue);
        Assert.Equal("只读，不写回", readOnly.WriteBack);
        Assert.False(readOnly.WriteBackOk);
        var shortTag = preview.Samples!.Single(x => x.Name == "note-short");
        Assert.False(shortTag.WriteBackOk);
        Assert.Contains("截断", shortTag.WriteBack);
        Assert.Contains("6 字节", shortTag.WriteBack);
        Assert.Contains("7 字节", shortTag.WriteBack);
        var created = preview.Changes!.Single(x => x.Name == "note-short");
        Assert.Equal("created", created.Action);
        Assert.Contains(created.Fields, x => x.Field == "文本长度(字节)" && x.After == "7" && x.MeaningChange);
        Assert.Contains(created.Fields, x => x.Field == "可写" && x.After == "是" && x.MeaningChange);
    }

    [Fact]
    public async Task LegacyValidWorkbookRoundTripsBusinessFieldsAndByteOrder()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        var factory = new Factory(connection); await using var db = factory.CreateDbContext(); await db.Database.MigrateAsync();
        await using var runtimeConnection = TestRuntime.Open(); var runtimeFactory = TestRuntime.Factory(runtimeConnection);
        var device = new Device { Name = "modbus", Enabled = false, ByteOrder = ByteOrder.CDAB };
        db.Devices.Add(device); await db.SaveChangesAsync();

        using var book = new XLWorkbook();
        var sheet = book.Worksheets.Add("测点");
        string[] headers = ["设备名称", "测点名称", "描述", "区域", "地址", "数据类型", "系数", "偏移", "单位", "可写", "存储方式", "死区", "存储周期(秒)", "最小值", "最大值"];
        for (var i = 0; i < headers.Length; i++) sheet.Cell(1, i + 1).Value = headers[i];
        sheet.Cell(2, 1).Value = "modbus"; sheet.Cell(2, 2).Value = "温度"; sheet.Cell(2, 3).Value = "反应釜温度（中文描述）";
        sheet.Cell(2, 4).Value = "HoldingRegister"; sheet.Cell(2, 5).Value = 10; sheet.Cell(2, 6).Value = "Float";
        sheet.Cell(2, 7).Value = 0.1; sheet.Cell(2, 8).Value = -5; sheet.Cell(2, 9).Value = "℃"; sheet.Cell(2, 10).Value = "是";
        sheet.Cell(2, 11).Value = "Periodic"; sheet.Cell(2, 12).Value = 0.25; sheet.Cell(2, 13).Value = 30;
        sheet.Cell(2, 14).Value = -10; sheet.Cell(2, 15).Value = 120;
        sheet.Cell(3, 1).Value = "modbus"; sheet.Cell(3, 2).Value = "流量"; sheet.Cell(3, 3).Value = "进料流量";
        sheet.Cell(3, 4).Value = "HoldingRegister"; sheet.Cell(3, 5).Value = 20; sheet.Cell(3, 6).Value = "UInt16";
        sheet.Cell(3, 7).Value = 0.01; sheet.Cell(3, 8).Value = 0; sheet.Cell(3, 9).Value = "m³/h"; sheet.Cell(3, 10).Value = "否";
        sheet.Cell(3, 11).Value = "OnChange"; sheet.Cell(3, 12).Value = 0; sheet.Cell(3, 13).Value = 600;
        sheet.Cell(3, 14).Value = 0; sheet.Cell(3, 15).Value = 500;
        var legacyBytes = Save(book);

        var service = new TagExcelService();
        using var stream = new MemoryStream(legacyBytes);
        var imported = await service.ImportAsync(stream, factory, runtimeFactory, default);
        Assert.Equal(2, imported.Created);
        Assert.Empty(imported.Errors);
        db.ChangeTracker.Clear();
        var tags = await db.Tags.AsNoTracking().OrderBy(x => x.Address).ToListAsync();
        var temperature = tags[0];
        Assert.Equal("温度", temperature.Name);
        Assert.Equal("反应釜温度（中文描述）", temperature.Description);
        Assert.Equal(TagArea.HoldingRegister, temperature.Area);
        Assert.Equal(10, temperature.Address);
        Assert.Equal(TagDataType.Float, temperature.DataType);
        Assert.Equal(0.1, temperature.Scale);
        Assert.Equal(-5, temperature.Offset);
        Assert.Equal("℃", temperature.Unit);
        Assert.True(temperature.Writable);
        Assert.Equal(ArchiveMode.Periodic, temperature.ArchiveMode);
        Assert.Equal(0.25, temperature.Deadband);
        Assert.Equal(30, temperature.ArchivePeriodSec);
        Assert.Equal(-10, temperature.MinValue);
        Assert.Equal(120, temperature.MaxValue);
        Assert.Equal(1, temperature.DbNumber);
        Assert.Equal(0, temperature.BitOffset);
        Assert.Equal(0, temperature.TextLength);
        Assert.Null(temperature.ScanRateMs);
        Assert.Equal(ByteOrder.CDAB, (await db.Devices.AsNoTracking().SingleAsync()).ByteOrder);

        var exported = service.Export(await db.Devices.AsNoTracking().ToListAsync(), tags);
        using var exportedBook = new XLWorkbook(new MemoryStream(exported));
        var outSheet = exportedBook.Worksheet(1);
        Assert.Equal("字节序", outSheet.Cell(1, 22).GetString());
        Assert.Equal(3, outSheet.LastRowUsed()!.RowNumber());
        Assert.Equal("温度", outSheet.Cell(2, 2).GetString());
        Assert.Equal("反应釜温度（中文描述）", outSheet.Cell(2, 3).GetString());
        Assert.Equal("HoldingRegister", outSheet.Cell(2, 4).GetString());
        Assert.Equal(10, outSheet.Cell(2, 5).GetValue<int>());
        Assert.Equal("Float", outSheet.Cell(2, 6).GetString());
        Assert.Equal(0.1, outSheet.Cell(2, 7).GetValue<double>(), 10);
        Assert.Equal(-5, outSheet.Cell(2, 8).GetValue<double>(), 10);
        Assert.Equal("℃", outSheet.Cell(2, 9).GetString());
        Assert.Equal("是", outSheet.Cell(2, 10).GetString());
        Assert.Equal("Periodic", outSheet.Cell(2, 11).GetString());
        Assert.Equal(0.25, outSheet.Cell(2, 12).GetValue<double>(), 10);
        Assert.Equal(30, outSheet.Cell(2, 13).GetValue<int>());
        Assert.Equal(-10, outSheet.Cell(2, 14).GetValue<double>(), 10);
        Assert.Equal(120, outSheet.Cell(2, 15).GetValue<double>(), 10);
        Assert.Equal(1, outSheet.Cell(2, 16).GetValue<int>());
        Assert.Equal(0, outSheet.Cell(2, 17).GetValue<int>());
        Assert.Equal("CDAB", outSheet.Cell(2, 22).GetString());
        Assert.Equal("流量", outSheet.Cell(3, 2).GetString());
        Assert.Equal("m³/h", outSheet.Cell(3, 9).GetString());
        Assert.Equal("CDAB", outSheet.Cell(3, 22).GetString());

        // 导出后再导入：业务字段完全一致，不应产生字段差异或设备字节序变更。
        using var again = new MemoryStream(exported);
        var preview = await service.PreviewAsync(again, "roundtrip.xlsx", owner: 1, factory, runtimeFactory, default);
        Assert.Equal(2, preview.Updated);
        Assert.Empty(preview.Changes!);
        Assert.Empty(preview.DeviceChanges!);
        using var againApply = new MemoryStream(exported);
        var reimported = await service.ImportAsync(againApply, factory, runtimeFactory, default);
        Assert.Equal(2, reimported.Updated);
        Assert.Empty(reimported.Errors);
        db.ChangeTracker.Clear();
        var roundTripped = await db.Tags.AsNoTracking().OrderBy(x => x.Address).ToListAsync();
        Assert.Equal(tags.Select(x => (x.Name, x.Description, x.Address, x.DataType, x.Scale, x.Offset, x.Unit, x.Writable, x.ArchiveMode, x.Deadband, x.ArchivePeriodSec, x.MinValue, x.MaxValue, x.TextLength, x.ScanRateMs)),
            roundTripped.Select(x => (x.Name, x.Description, x.Address, x.DataType, x.Scale, x.Offset, x.Unit, x.Writable, x.ArchiveMode, x.Deadband, x.ArchivePeriodSec, x.MinValue, x.MaxValue, x.TextLength, x.ScanRateMs)));
        Assert.Equal(ByteOrder.CDAB, (await db.Devices.AsNoTracking().SingleAsync()).ByteOrder);
    }

    [Fact]
    public async Task ByteOrderColumnReportsDeviceChangeAndRejectsConflictingRows()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        var factory = new Factory(connection); await using var db = factory.CreateDbContext(); await db.Database.MigrateAsync();
        await using var runtimeConnection = TestRuntime.Open(); var runtimeFactory = TestRuntime.Factory(runtimeConnection);
        var device = new Device { Name = "plc", PollIntervalMs = 1000, Enabled = false, ByteOrder = ByteOrder.ABCD };
        db.Devices.Add(device); await db.SaveChangesAsync();
        var existing = new Tag { DeviceId = device.Id, Name = "unchanged", Area = TagArea.HoldingRegister, Address = 30, DataType = TagDataType.UInt16 };
        db.Tags.Add(existing); await db.SaveChangesAsync();
        var service = new TagExcelService();

        using var source = new MemoryStream(service.Export([device], [existing]));
        using var book = new XLWorkbook(source);
        book.Worksheet(1).Cell(2, 22).Value = "CDAB";
        var bytes = Save(book);
        using var previewStream = new MemoryStream(bytes);
        var preview = await service.PreviewAsync(previewStream, "byteorder.xlsx", owner: 1, factory, runtimeFactory, default);
        Assert.Equal(1, preview.Updated);
        var change = Assert.Single(preview.Changes!);
        var field = Assert.Single(change.Fields);
        Assert.Equal("字节序", field.Field);
        Assert.Equal(("ABCD", "CDAB"), (field.Before, field.After));
        Assert.True(field.MeaningChange);
        var deviceChange = Assert.Single(preview.DeviceChanges!);
        Assert.Equal("ABCD", deviceChange.Before);
        Assert.Equal("CDAB", deviceChange.After);
        Assert.Equal(ByteOrder.ABCD, (await db.Devices.AsNoTracking().SingleAsync()).ByteOrder);

        using var applyStream = new MemoryStream(bytes);
        var applied = await service.ImportAsync(applyStream, factory, runtimeFactory, default);
        Assert.Equal(1, applied.Updated);
        db.ChangeTracker.Clear();
        Assert.Equal(ByteOrder.CDAB, (await db.Devices.SingleAsync()).ByteOrder);
        var exported = service.Export(await db.Devices.AsNoTracking().ToListAsync(), await db.Tags.AsNoTracking().ToListAsync());
        using (var exportedBook = new XLWorkbook(new MemoryStream(exported)))
            Assert.Equal("CDAB", exportedBook.Worksheet(1).Cell(2, 22).GetString());

        // 同一设备两行指定不同字节序：后一行精确报错到行与字段，前一行仍按整批规则生效前先校验。
        using var conflictBook = EmptyWorkbook(device);
        var conflictSheet = conflictBook.Worksheet(1);
        PutRow(conflictSheet, 2, device.Name, "a", address: 50, byteOrder: "CDAB");
        PutRow(conflictSheet, 3, device.Name, "b", address: 60, byteOrder: "BADC");
        PutRow(conflictSheet, 4, device.Name, "c", address: 70, byteOrder: "NOPE");
        using var conflictStream = new MemoryStream(Save(conflictBook));
        var conflictResult = await service.ImportAsync(conflictStream, factory, runtimeFactory, default);
        Assert.Equal(1, conflictResult.Created);
        Assert.Equal(2, conflictResult.Skipped);
        Assert.Contains(conflictResult.Errors, x => x.Contains("第 3 行「字节序」") && x.Contains("第 2 行"));
        Assert.Contains(conflictResult.Errors, x => x.Contains("第 4 行「字节序」"));
        db.ChangeTracker.Clear();
        Assert.Equal(ByteOrder.CDAB, (await db.Devices.SingleAsync()).ByteOrder);
        Assert.False(await db.Tags.AnyAsync(x => x.Name == "b"));
        Assert.False(await db.Tags.AnyAsync(x => x.Name == "c"));
    }

    [Fact]
    public async Task InvalidNumericCellsAreReportedWithExactFieldName()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        var factory = new Factory(connection); await using var db = factory.CreateDbContext(); await db.Database.MigrateAsync();
        await using var runtimeConnection = TestRuntime.Open(); var runtimeFactory = TestRuntime.Factory(runtimeConnection);
        var device = new Device { Name = "plc", PollIntervalMs = 1000, Enabled = false };
        db.Devices.Add(device); await db.SaveChangesAsync();
        var existing = new Tag { DeviceId = device.Id, Name = "temp", Area = TagArea.HoldingRegister, Address = 10, DataType = TagDataType.UInt16, Scale = 1 };
        db.Tags.Add(existing); await db.SaveChangesAsync();
        var service = new TagExcelService();
        using var source = new MemoryStream(service.Export([device], [existing]));
        using var book = new XLWorkbook(source);
        var sheet = book.Worksheet(1);
        sheet.Cell(2, 7).Value = "abc";
        sheet.Cell(2, 3).Value = "mutation must be skipped";
        PutRow(sheet, 3, device.Name, "new-tag", address: 20, writable: "maybe");
        using var stream = new MemoryStream(Save(book));
        var preview = await service.PreviewAsync(stream, "badcells.xlsx", owner: 1, factory, runtimeFactory, default);
        Assert.Equal(0, preview.Created);
        Assert.Equal(0, preview.Updated);
        Assert.Contains(preview.Issues!, x => x.Row == 2 && x.Field == "系数" && x.Code == "tag.import.number");
        Assert.Contains(preview.Issues!, x => x.Row == 3 && x.Field == "可写" && x.Code == "tag.import.bool");
        Assert.Contains(preview.Errors, x => x.Contains("第 2 行「系数」"));
        Assert.Contains(preview.Errors, x => x.Contains("第 3 行「可写」"));
        db.ChangeTracker.Clear();
        var stored = Assert.Single(await db.Tags.ToListAsync());
        Assert.Equal(1, stored.Scale);
        Assert.Null(stored.Description);
    }

    private static XLWorkbook EmptyWorkbook(params Device[] devices)
    {
        var service = new TagExcelService();
        var book = new XLWorkbook(new MemoryStream(service.Export(devices, [])));
        return book;
    }

    private static void PutRow(IXLWorksheet sheet, int row, string device, string name, string area = "HoldingRegister", int address = 1,
        string dataType = "UInt16", double scale = 1, double offset = 0, string? unit = null, string writable = "否",
        string archive = "OnChange", double deadband = 0, int period = 600, double? min = null, double? max = null,
        int dbNumber = 1, int bitOffset = 0, string? nodeId = null, int? scanRate = null, int? textLength = null, string? byteOrder = null)
    {
        sheet.Cell(row, 1).Value = device;
        sheet.Cell(row, 2).Value = name;
        sheet.Cell(row, 4).Value = area;
        sheet.Cell(row, 5).Value = address;
        sheet.Cell(row, 6).Value = dataType;
        sheet.Cell(row, 7).Value = scale;
        sheet.Cell(row, 8).Value = offset;
        if (unit is not null) sheet.Cell(row, 9).Value = unit;
        sheet.Cell(row, 10).Value = writable;
        sheet.Cell(row, 11).Value = archive;
        sheet.Cell(row, 12).Value = deadband;
        sheet.Cell(row, 13).Value = period;
        if (min is double minValue) sheet.Cell(row, 14).Value = minValue;
        if (max is double maxValue) sheet.Cell(row, 15).Value = maxValue;
        sheet.Cell(row, 16).Value = dbNumber;
        sheet.Cell(row, 17).Value = bitOffset;
        if (nodeId is not null) sheet.Cell(row, 18).Value = nodeId;
        if (scanRate is int rate) sheet.Cell(row, 20).Value = rate;
        if (textLength is int length) sheet.Cell(row, 21).Value = length;
        if (byteOrder is not null) sheet.Cell(row, 22).Value = byteOrder;
    }

    private static byte[] Save(XLWorkbook book)
    {
        using var stream = new MemoryStream();
        book.SaveAs(stream);
        return stream.ToArray();
    }

    private static Tag Physical(int deviceId, string name, int address, int? scanRateMs) => new()
    {
        DeviceId = deviceId, Name = name, Area = TagArea.HoldingRegister, Address = address,
        DataType = TagDataType.UInt16, ScanRateMs = scanRateMs
    };

    private sealed class Factory(SqliteConnection connection) : IDbContextFactory<ConfigDbContext>
    {
        public ConfigDbContext CreateDbContext() => new(new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite(connection).Options);
    }
}
