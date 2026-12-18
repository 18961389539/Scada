using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Data;
using Scada.Engine.Templates;

namespace Scada.Engine.Tests;

public class ObjectTemplateTests
{
    [Fact]
    public void PumpDefinitionIsValidAndUsesSymbolicBindings()
    {
        var doc = ObjectTemplateExamples.Pump();
        Assert.Empty(ObjectTemplateValidator.Validate(doc));
        Assert.All(doc.Panel.Nodes, n => { Assert.Null(n.TagId); Assert.Null(n.Action.TagId); });
        doc.Bindings["pump"] = "missing";
        Assert.Contains(ObjectTemplateValidator.Validate(doc), x => x.Contains("输入逻辑键不存在"));
    }

    [Fact]
    public void ValidatorRejectsDuplicateKeysAndUnsafeCommandValues()
    {
        var doc = ObjectTemplateExamples.Pump(); doc.Tags[1].Key = "run";
        Assert.Contains(ObjectTemplateValidator.Validate(doc), x => x.Contains("重复"));
        doc = ObjectTemplateExamples.Pump(); doc.Panel.Nodes.Single(x => x.Id == "start").Action.Value = .5;
        Assert.Contains(ObjectTemplateValidator.Validate(doc), x => x.Contains("开关量"));
        doc = ObjectTemplateExamples.Pump(); doc.Tags[1].AddressOffset = 65535;
        Assert.Contains(ObjectTemplateValidator.Validate(doc), x => x.Contains("地址"));
    }

    [Fact]
    public async Task SoftElementTemplateExpandsTheAddressIntoTheNodeId()
    {
        var doc = new ObjectTemplateDocument
        {
            Tags =
            [
                new()
                {
                    Key = "speed", AddressOffset = 4,
                    Properties = new Tag { Name = "速度", Area = TagArea.Address, NodeId = "D{address}", DataType = TagDataType.Float, MinValue = 0, MaxValue = 100 }
                }
            ]
        };
        Assert.Empty(ObjectTemplateValidator.Validate(doc));

        await using var rig = await Rig.CreateAsync();
        int templateId;
        await using (var db = rig.Factory.CreateDbContext())
        {
            db.Devices.Add(new Device
            {
                Id = 2, Name = "H3U", Protocol = ProtocolType.Inovance, Host = "127.0.0.1", Port = 502,
                StationNumber = 1, ByteOrder = ByteOrder.CDAB, Enabled = false,
                ProtocolOptions = "{\"series\":\"H3U\",\"transport\":\"Tcp\"}"
            });
            var template = new DeviceObjectTemplate { Name = "Soft", DraftJson = ObjectTemplateJson.Write(doc), LatestVersion = 1, UpdatedBy = "test" };
            db.ObjectTemplates.Add(template);
            await db.SaveChangesAsync();
            db.ObjectTemplateVersions.Add(new DeviceObjectTemplateVersion { TemplateId = template.Id, Version = 1, DocumentJson = template.DraftJson, CreatedBy = "test" });
            await db.SaveChangesAsync();
            templateId = template.Id;
        }
        var preview = await rig.Service.PreviewCreateAsync(templateId, new(1, [new("Line01", 2, 10)]), default);
        Assert.True(preview.CanApply, ObjectTemplateJson.Write(preview));
        await rig.Service.CreateAsync(templateId, new(1, [new("Line01", 2, 10)]), null, "test", default);
        await using var check = rig.Factory.CreateDbContext();
        var tag = Assert.Single(await check.Tags.ToListAsync());
        Assert.Equal("D14", tag.NodeId);
        Assert.Equal(0, tag.Address);
    }

    [Fact]
    public void AddressOriginRejectsADifferentElementAndALetterOnRegisters()
    {
        var mixed = new ObjectTemplateDocument
        {
            Tags =
            [
                new() { Key = "speed", Properties = new Tag { Name = "速度", Area = TagArea.Address, NodeId = "D{address}", DataType = TagDataType.Float } },
                new() { Key = "run", Properties = new Tag { Name = "运行", Area = TagArea.Address, NodeId = "M{address}", DataType = TagDataType.Bool } }
            ]
        };
        Assert.Contains("不是同一软元件", ObjectTemplateValidator.ResolveOrigin(mixed, "D10", 10, out _)!);
        var registers = new ObjectTemplateDocument
        {
            Tags = [new() { Key = "speed", Properties = new Tag { Name = "速度", Area = TagArea.HoldingRegister, DataType = TagDataType.Float } }]
        };
        Assert.Contains("寄存器", ObjectTemplateValidator.ResolveOrigin(registers, "D1000", 0, out _)!);
        var shared = new ObjectTemplateDocument
        {
            Tags = [new() { Key = "speed", AddressOffset = 4, Properties = new Tag { Name = "速度", Area = TagArea.Address, NodeId = "D{address}", DataType = TagDataType.Float } }]
        };
        Assert.Null(ObjectTemplateValidator.ResolveOrigin(shared, null, 10, out var origin));
        Assert.Equal("D10", origin.Text);
    }

    [Fact]
    public async Task BatchCreatesTagsAlarmsAndIndependentDraftPanelsWithResolvedIds()
    {
        await using var rig = await Rig.CreateAsync();
        var request = new ObjectBatchRequest(1, [new("P01", 1, 100), new("P02", 1, 200)]);
        var preview = await rig.Service.PreviewCreateAsync(rig.TemplateId, request, default);
        Assert.True(preview.CanApply, ObjectTemplateJson.Write(preview));
        await rig.Service.CreateAsync(rig.TemplateId, request, null, "test", default);
        await using var db = rig.Factory.CreateDbContext();
        var instances = await db.ObjectInstances.OrderBy(x => x.Id).ToListAsync();
        Assert.Equal(2, instances.Count); Assert.Equal(6, await db.Tags.CountAsync()); Assert.Equal(2, await db.AlarmRules.CountAsync());
        foreach (var instance in instances)
        {
            var baseline = ObjectTemplateJson.Read<ObjectInstanceBaseline>(instance.BaselineJson);
            Assert.Equal(instance.BaseAddress + 2, baseline.Tags["fault"].Address);
            Assert.All(baseline.Tags.Values, t => Assert.StartsWith(instance.Name + ".", t.Name));
            var panel = await db.ProcessScreens.FindAsync(instance.ScreenId);
            Assert.NotNull(panel!.PublishedJson);
            Assert.Equal(panel.DraftJson, panel.PublishedJson);
            var document = ObjectTemplateJson.Read<ScreenDocument>(panel.DraftJson);
            Assert.Equal(baseline.Tags["frequency"].Id, document.Nodes.Single(n => n.Id == "frequency").TagId);
            Assert.Equal(baseline.Tags["run"].Id, document.Nodes.Single(n => n.Id == "start").Action.TagId);
            Assert.Equal(baseline.Tags["fault"].Id, baseline.Alarms["fault"].TagId);
        }
    }

    [Fact]
    public async Task InvalidBatchDoesNotPartiallyCreateValidObjects()
    {
        await using var rig = await Rig.CreateAsync();
        var request = new ObjectBatchRequest(1, [new("valid", 1, 0), new("overflow", 1, 65535)]);
        var preview = await rig.Service.PreviewCreateAsync(rig.TemplateId, request, default);
        Assert.False(preview.CanApply);
        await Assert.ThrowsAsync<TemplateOperationException>(() => rig.Service.CreateAsync(rig.TemplateId, request, null, "test", default));
        await using var db = rig.Factory.CreateDbContext();
        Assert.Empty(await db.ObjectInstances.ToListAsync()); Assert.Empty(await db.Tags.ToListAsync()); Assert.Empty(await db.ProcessScreens.ToListAsync());
        var duplicate = new ObjectBatchRequest(1, [new("same", 1, 0), new("same", 1, 100)]);
        Assert.False((await rig.Service.PreviewCreateAsync(rig.TemplateId, duplicate, default)).CanApply);
    }

    [Fact]
    public async Task UpgradePreservesLocalOverrideAndAppliesIndependentTemplateChanges()
    {
        await using var rig = await Rig.CreateAsync(); var instance = await rig.CreateInstanceAsync();
        var baseline = ObjectTemplateJson.Read<ObjectInstanceBaseline>(instance.BaselineJson);
        await using (var db = rig.Factory.CreateDbContext())
        {
            var tag = await db.Tags.FindAsync(baseline.Tags["frequency"].Id); tag!.Unit = "rpm"; await db.SaveChangesAsync();
        }
        var updated = ObjectTemplateExamples.Pump(); updated.Tags.Single(t => t.Key == "frequency").Properties.Description = "新版描述";
        await rig.PublishAsync(2, updated);
        var preview = await rig.Service.PreviewUpgradeAsync(instance.Id, new(2, instance.Revision, null, null), default);
        Assert.True(preview.CanApply, ObjectTemplateJson.Write(preview));
        await rig.ApplyAsync(instance, preview);
        await using var result = rig.Factory.CreateDbContext();
        var merged = await result.Tags.FindAsync(baseline.Tags["frequency"].Id);
        Assert.Equal("rpm", merged!.Unit); Assert.Equal("新版描述", merged.Description);
        Assert.Equal(2, (await result.ObjectInstances.FindAsync(instance.Id))!.AppliedVersion);
    }

    [Fact]
    public async Task DivergentFieldsRequireResolutionAndStalePreviewCannotApply()
    {
        await using var rig = await Rig.CreateAsync(); var instance = await rig.CreateInstanceAsync();
        var baseline = ObjectTemplateJson.Read<ObjectInstanceBaseline>(instance.BaselineJson);
        await using (var db = rig.Factory.CreateDbContext()) { var tag = await db.Tags.FindAsync(baseline.Tags["frequency"].Id); tag!.MaxValue = 60; await db.SaveChangesAsync(); }
        var updated = ObjectTemplateExamples.Pump(); updated.Tags.Single(t => t.Key == "frequency").Properties.MaxValue = 80;
        await rig.PublishAsync(2, updated);
        var pending = await rig.Service.PreviewUpgradeAsync(instance.Id, new(2, instance.Revision, null, null), default);
        Assert.False(pending.CanApply); Assert.Contains(pending.Conflicts, x => x.Key == "tag.frequency.MaxValue");
        var resolutions = new Dictionary<string, string> { ["tag.frequency.MaxValue"] = "keepLocal" };
        var ready = await rig.Service.PreviewUpgradeAsync(instance.Id, new(2, instance.Revision, null, resolutions), default);
        Assert.True(ready.CanApply);
        await using (var db = rig.Factory.CreateDbContext()) { var tag = await db.Tags.FindAsync(baseline.Tags["frequency"].Id); tag!.Unit = "changed after preview"; await db.SaveChangesAsync(); }
        var ex = await Assert.ThrowsAsync<TemplateOperationException>(() => rig.ApplyAsync(instance, ready, resolutions)); Assert.Equal(409, ex.Status);
        var refreshed = await rig.Service.PreviewUpgradeAsync(instance.Id, new(2, instance.Revision, null, resolutions), default);
        await rig.ApplyAsync(instance, refreshed, resolutions);
        await using var final = rig.Factory.CreateDbContext(); Assert.Equal(60, (await final.Tags.FindAsync(baseline.Tags["frequency"].Id))!.MaxValue);
    }

    [Fact]
    public async Task MissingMembersAreRegeneratedWithDistinctIdsAndBindings()
    {
        await using var rig = await Rig.CreateAsync(); var instance = await rig.CreateInstanceAsync();
        var before = ObjectTemplateJson.Read<ObjectInstanceBaseline>(instance.BaselineJson);
        await using (var db = rig.Factory.CreateDbContext()) { await db.Tags.Where(x => x.Id == before.Tags["run"].Id || x.Id == before.Tags["frequency"].Id).ExecuteDeleteAsync(); }
        await rig.PublishAsync(2, ObjectTemplateExamples.Pump());
        var resolutions = new Dictionary<string, string> { ["tag.run.$missing"] = "useTemplate", ["tag.frequency.$missing"] = "useTemplate" };
        var plan = await rig.Service.PreviewUpgradeAsync(instance.Id, new(2, instance.Revision, null, resolutions), default);
        Assert.True(plan.CanApply, ObjectTemplateJson.Write(plan)); await rig.ApplyAsync(instance, plan, resolutions);
        await using var result = rig.Factory.CreateDbContext();
        var updated = ObjectTemplateJson.Read<ObjectInstanceBaseline>((await result.ObjectInstances.FindAsync(instance.Id))!.BaselineJson);
        Assert.NotEqual(updated.Tags["run"].Id, updated.Tags["frequency"].Id);
        Assert.Equal(3, await result.Tags.CountAsync());
        var panel = ObjectTemplateJson.Read<ScreenDocument>((await result.ProcessScreens.FindAsync(instance.ScreenId))!.DraftJson);
        Assert.Equal(updated.Tags["run"].Id, panel.Nodes.Single(x => x.Id == "start").Action.TagId);
    }

    [Fact]
    public async Task RemovalProtectsPublishedBindingsAndClosesRemovedActiveAlarm()
    {
        await using var rig = await Rig.CreateAsync(); var instance = await rig.CreateInstanceAsync();
        var before = ObjectTemplateJson.Read<ObjectInstanceBaseline>(instance.BaselineJson);
        await using (var db = rig.Factory.CreateDbContext())
        {
            var panel = await db.ProcessScreens.FindAsync(instance.ScreenId); panel!.PublishedJson = panel.DraftJson; panel.PublishedRevision = panel.Revision; panel.PublishedName = panel.Name;
            await db.SaveChangesAsync();
        }
        await using (var db = rig.Runtime.CreateDbContext())
        {
            db.AlarmEvents.Add(new AlarmEvent { RuleId = before.Alarms["fault"].Id, TagId = before.Tags["fault"].Id, StartTs = 1, Message = "active" }); await db.SaveChangesAsync();
        }
        var updated = ObjectTemplateExamples.Pump(); updated.Tags.RemoveAll(x => x.Key == "fault"); updated.Alarms.Clear(); updated.Bindings.Remove("fault"); updated.Panel.Nodes.RemoveAll(x => x.Id == "fault");
        await rig.PublishAsync(2, updated);
        var resolutions = new Dictionary<string, string> { ["tag.fault.$remove"] = "useTemplate", ["alarm.fault.$remove"] = "useTemplate" };
        var blocked = await rig.Service.PreviewUpgradeAsync(instance.Id, new(2, instance.Revision, null, resolutions), default);
        Assert.False(blocked.CanApply); Assert.Contains(blocked.Errors, e => e.Contains("运行版"));
        resolutions["tag.fault.$remove"] = "keepLocal";
        var ready = await rig.Service.PreviewUpgradeAsync(instance.Id, new(2, instance.Revision, null, resolutions), default);
        Assert.True(ready.CanApply, ObjectTemplateJson.Write(ready)); await rig.ApplyAsync(instance, ready, resolutions);
        await using var result = rig.Factory.CreateDbContext(); Assert.NotNull(await result.Tags.FindAsync(before.Tags["fault"].Id));
        Assert.Empty(await result.AlarmRules.ToListAsync());
        await using var runtimeResult = rig.Runtime.CreateDbContext();
        Assert.NotNull((await runtimeResult.AlarmEvents.SingleAsync()).EndTs);
        var screen = await result.ProcessScreens.FindAsync(instance.ScreenId);
        Assert.Equal(screen!.DraftJson, screen.PublishedJson);
    }

    [Fact]
    public async Task UpgradeAddsNewTagsAlarmsAndPanelBindingsUsingAllocatedIds()
    {
        await using var rig = await Rig.CreateAsync(); var instance = await rig.CreateInstanceAsync();
        var updated = ObjectTemplateExamples.Pump();
        updated.Tags.Add(new() { Key = "pressure", AddressOffset = 4, Properties = new Tag { Name = "压力", DeviceId = 1, DataType = TagDataType.Float, Area = TagArea.HoldingRegister } });
        updated.Alarms.Add(new() { Key = "pressureHigh", TagKey = "pressure", Properties = new AlarmRule { TagId = 1, Type = AlarmRuleType.High, Threshold = 5 } });
        updated.Panel.Nodes.Add(new() { Id = "pressureValue", Type = "value", X = 500, Y = 380, Width = 200, Height = 40 }); updated.Bindings["pressureValue"] = "pressure";
        await rig.PublishAsync(2, updated);
        var plan = await rig.Service.PreviewUpgradeAsync(instance.Id, new(2, instance.Revision, null, null), default);
        Assert.True(plan.CanApply, ObjectTemplateJson.Write(plan)); await rig.ApplyAsync(instance, plan);
        await using var db = rig.Factory.CreateDbContext();
        var baseline = ObjectTemplateJson.Read<ObjectInstanceBaseline>((await db.ObjectInstances.FindAsync(instance.Id))!.BaselineJson);
        var tag = await db.Tags.FindAsync(baseline.Tags["pressure"].Id);
        Assert.NotNull(tag); Assert.Equal(tag.Id, (await db.AlarmRules.FindAsync(baseline.Alarms["pressureHigh"].Id))!.TagId);
        var panel = ObjectTemplateJson.Read<ScreenDocument>((await db.ProcessScreens.FindAsync(instance.ScreenId))!.DraftJson);
        Assert.Equal(tag.Id, panel.Nodes.Single(x => x.Id == "pressureValue").TagId);
    }

    [Fact]
    public async Task UpgradeCanSwapMemberNamesWithoutUniqueConstraintFailure()
    {
        await using var rig = await Rig.CreateAsync(); var instance = await rig.CreateInstanceAsync();
        var updated = ObjectTemplateExamples.Pump();
        (updated.Tags[1].Properties.Name, updated.Tags[2].Properties.Name) = (updated.Tags[2].Properties.Name, updated.Tags[1].Properties.Name);
        await rig.PublishAsync(2, updated);
        var preview = await rig.Service.PreviewUpgradeAsync(instance.Id, new(2, 1, null, null), default);
        Assert.True(preview.CanApply, ObjectTemplateJson.Write(preview)); await rig.ApplyAsync(instance, preview);
        await using var db = rig.Factory.CreateDbContext();
        var baseline = ObjectTemplateJson.Read<ObjectInstanceBaseline>((await db.ObjectInstances.FindAsync(instance.Id))!.BaselineJson);
        Assert.Equal("P01.故障代码", (await db.Tags.FindAsync(baseline.Tags["frequency"].Id))!.Name);
        Assert.Equal("P01.频率", (await db.Tags.FindAsync(baseline.Tags["fault"].Id))!.Name);
    }

    [Fact]
    public async Task MaximumObjectBatchCreatesOneHundredIndependentlyBoundPanels()
    {
        await using var rig = await Rig.CreateAsync();
        var parameters = Enumerable.Range(0, 100).Select(i => new ObjectInstanceParameters($"P{i:000}", 1, i * 10)).ToList();
        await rig.Service.CreateAsync(rig.TemplateId, new(1, parameters), null, "test", default);
        await using var db = rig.Factory.CreateDbContext();
        Assert.Equal(100, await db.ObjectInstances.CountAsync()); Assert.Equal(300, await db.Tags.CountAsync());
        var instances = await db.ObjectInstances.ToListAsync();
        Assert.Equal(100, instances.Select(i => ObjectTemplateJson.Read<ObjectInstanceBaseline>(i.BaselineJson).Tags["run"].Id).Distinct().Count());
    }

    [Fact]
    public async Task BatchUpgradeWithOneConflictLeavesAllInstancesUnchanged()
    {
        await using var rig = await Rig.CreateAsync(); var a = await rig.CreateInstanceAsync("A"); var b = await rig.CreateInstanceAsync("B", 10);
        var baseline = ObjectTemplateJson.Read<ObjectInstanceBaseline>(b.BaselineJson);
        await using (var db = rig.Factory.CreateDbContext()) { var tag = await db.Tags.FindAsync(baseline.Tags["frequency"].Id); tag!.MaxValue = 60; await db.SaveChangesAsync(); }
        var updated = ObjectTemplateExamples.Pump(); updated.Tags.Single(x => x.Key == "frequency").Properties.MaxValue = 80;
        await rig.PublishAsync(2, updated);
        var pa = await rig.Service.PreviewUpgradeAsync(a.Id, new(2, 1, null, null), default); var pb = await rig.Service.PreviewUpgradeAsync(b.Id, new(2, 1, null, null), default);
        await Assert.ThrowsAsync<TemplateOperationException>(() => rig.Service.UpgradeAsync(new([new(a.Id, 2, 1, pa.State, []), new(b.Id, 2, 1, pb.State, [])]), null, "test", default));
        await using var result = rig.Factory.CreateDbContext(); Assert.All(await result.ObjectInstances.ToListAsync(), i => Assert.Equal(1, i.AppliedVersion));
    }

    [Fact]
    public async Task InstantiateRejectsFiveEffectiveLanesIncludingDeviceDefault()
    {
        await using var rig = await Rig.CreateAsync();
        await using (var db = rig.Factory.CreateDbContext())
        {
            db.Tags.AddRange(RateTag(100), RateTag(200), RateTag(300), RateTag(400));
            await db.SaveChangesAsync();
        }
        var request = new ObjectBatchRequest(1, [new("P01", 1, 20)]);
        var preview = await rig.Service.PreviewCreateAsync(rig.TemplateId, request, default);
        Assert.False(preview.CanApply);
        Assert.Contains(preview.Plans[0].Errors, error => error.Contains("PLC") && error.Contains("5 档") && error.Contains("1000ms（设备默认）"));
        await Assert.ThrowsAsync<TemplateOperationException>(() => rig.Service.CreateAsync(rig.TemplateId, request, null, "test", default));
        await using var check = rig.Factory.CreateDbContext();
        Assert.Empty(await check.ObjectInstances.ToListAsync());
        Assert.Equal(4, await check.Tags.CountAsync());
    }

    [Fact]
    public async Task InstantiateAllowsFourEffectiveLanesIncludingDeviceDefault()
    {
        await using var rig = await Rig.CreateAsync();
        await using (var db = rig.Factory.CreateDbContext())
        {
            db.Tags.AddRange(RateTag(100), RateTag(200), RateTag(300));
            await db.SaveChangesAsync();
        }
        var request = new ObjectBatchRequest(1, [new("P01", 1, 20)]);
        var preview = await rig.Service.PreviewCreateAsync(rig.TemplateId, request, default);
        Assert.True(preview.CanApply, ObjectTemplateJson.Write(preview));
        await rig.Service.CreateAsync(rig.TemplateId, request, null, "test", default);
        await using var check = rig.Factory.CreateDbContext();
        Assert.Single(await check.ObjectInstances.ToListAsync());
    }

    [Fact]
    public void SignalContractRejectsWriteOnReadonlyAndMissingRequiredFeedback()
    {
        var doc = ObjectTemplateExamples.Pump();
        doc.Tags.Single(x => x.Key == "frequency").Direction = "write";
        doc.Tags.Single(x => x.Key == "frequency").Properties.Writable = false;
        Assert.Contains(ObjectTemplateValidator.Validate(doc), x => x.Contains("必须允许写入"));
        doc = ObjectTemplateExamples.Pump();
        doc.Tags.Single(x => x.Key == "fault").Required = true;
        doc.Tags.Single(x => x.Key == "fault").Direction = "read";
        Assert.DoesNotContain(ObjectTemplateValidator.Validate(doc), x => x.Contains("必须允许写入"));
    }

    [Fact]
    public async Task BindDeviceReusesExistingTagsInsteadOfCreatingDuplicates()
    {
        await using var rig = await Rig.CreateAsync();
        await using (var db = rig.Factory.CreateDbContext())
        {
            db.Devices.Add(new Device { Id = 2, Name = "PumpPLC", Enabled = false });
            db.Tags.AddRange(
                new Tag { DeviceId = 2, Name = "P01.运行", Area = TagArea.Coil, DataType = TagDataType.Bool, Writable = true, Address = 0 },
                new Tag { DeviceId = 2, Name = "P01.频率", Area = TagArea.HoldingRegister, DataType = TagDataType.Float, Writable = true, Address = 100 },
                new Tag { DeviceId = 2, Name = "P01.故障代码", Area = TagArea.HoldingRegister, DataType = TagDataType.UInt16, Writable = false, Address = 102 });
            await db.SaveChangesAsync();
        }
        var preview = await rig.Service.PreviewBindDeviceAsync(rig.TemplateId, 1, new("P01", 2, 100), default);
        var previewJson = ObjectTemplateJson.Write(preview);
        Assert.DoesNotContain("\"status\":\"create\"", previewJson);
        Assert.Contains("\"status\":\"reuse\"", previewJson);
        Assert.Contains("\"canApply\":true", previewJson);
        await rig.Service.CreateAsync(rig.TemplateId, new ObjectBatchRequest(1, [new("P01", 2, 100)], ReuseExistingTags: true), null, "test", default);
        await using var check = rig.Factory.CreateDbContext();
        Assert.Equal(3, await check.Tags.CountAsync());
        Assert.Single(await check.ObjectInstances.ToListAsync());
        Assert.Equal(2, (await check.ObjectInstances.SingleAsync()).DeviceId);
    }

    [Fact]
    public async Task PreviewCreateSeparatesReusedTagsFromNewOnesWithAddressDetails()
    {
        await using var rig = await Rig.CreateAsync();
        await using (var db = rig.Factory.CreateDbContext())
        {
            db.Devices.Add(new Device { Id = 2, Name = "PumpPLC", Enabled = false });
            db.Tags.AddRange(
                new Tag { DeviceId = 2, Name = "P01.运行", Area = TagArea.Coil, DataType = TagDataType.Bool, Writable = true, Address = 0 },
                new Tag { DeviceId = 2, Name = "P01.频率", Area = TagArea.HoldingRegister, DataType = TagDataType.Float, Writable = true, Address = 100 },
                new Tag { DeviceId = 2, Name = "P01.故障代码", Area = TagArea.HoldingRegister, DataType = TagDataType.UInt16, Writable = false, Address = 102 });
            await db.SaveChangesAsync();
        }
        var preview = await rig.Service.PreviewCreateAsync(rig.TemplateId,
            new ObjectBatchRequest(1, [new("P01", 2, 100)], ReuseExistingTags: true), default);
        Assert.True(preview.CanApply, ObjectTemplateJson.Write(preview));
        var reused = preview.Plans.Single(x => x.Name == "P01");
        Assert.All(reused.TagLinks, link => Assert.Equal("reuse", link.Status));
        var frequency = reused.TagLinks.Single(x => x.Key == "frequency");
        Assert.Equal("P01.频率", frequency.TagName);
        Assert.True(frequency.TagId > 0);
        Assert.Equal("100", frequency.Address);
        Assert.True(frequency.Writable);
        Assert.False(reused.TagLinks.Single(x => x.Key == "fault").Writable);
        var fresh = await rig.Service.PreviewCreateAsync(rig.TemplateId,
            new ObjectBatchRequest(1, [new("P02", 2, 200)]), default);
        Assert.True(fresh.CanApply, ObjectTemplateJson.Write(fresh));
        var created = fresh.Plans.Single(x => x.Name == "P02");
        Assert.All(created.TagLinks, link => Assert.Equal("create", link.Status));
        Assert.All(created.TagLinks, link => Assert.Null(link.TagId));
    }

    private static Tag RateTag(int rate) => new()
    {
        DeviceId = 1, Name = "r" + rate, Area = TagArea.HoldingRegister, Address = rate,
        DataType = TagDataType.UInt16, ScanRateMs = rate
    };

    private sealed class Rig : IAsyncDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "scada-objects-" + Guid.NewGuid().ToString("N"));
        private readonly IAsyncDisposable _runtimeConnection;
        public Factory Factory { get; }
        public IDbContextFactory<RuntimeDbContext> Runtime { get; }
        public ObjectTemplateService Service { get; }
        public int TemplateId { get; private set; }
        private Rig()
        {
            Directory.CreateDirectory(_root);
            Factory = new Factory(Path.Combine(_root, "test.db"));
            _runtimeConnection = TestRuntime.Open();
            Runtime = TestRuntime.Factory((Microsoft.Data.Sqlite.SqliteConnection)_runtimeConnection);
            Service = new ObjectTemplateService(Factory, Runtime);
        }
        public static async Task<Rig> CreateAsync()
        {
            var rig = new Rig(); await using var db = rig.Factory.CreateDbContext(); await db.Database.EnsureCreatedAsync();
            db.Devices.Add(new Device { Id = 1, Name = "PLC", Enabled = false });
            var template = new DeviceObjectTemplate { Name = "Pump", DraftJson = ObjectTemplateJson.Write(ObjectTemplateExamples.Pump()), LatestVersion = 1, UpdatedBy = "test" };
            db.ObjectTemplates.Add(template); await db.SaveChangesAsync(); rig.TemplateId = template.Id;
            db.ObjectTemplateVersions.Add(new DeviceObjectTemplateVersion { TemplateId = template.Id, Version = 1, DocumentJson = template.DraftJson, CreatedBy = "test" }); await db.SaveChangesAsync(); return rig;
        }
        public async Task<DeviceObjectInstance> CreateInstanceAsync(string name = "P01", int baseAddress = 0) { await Service.CreateAsync(TemplateId, new(1, [new(name, 1, baseAddress)]), null, "test", default); await using var db = Factory.CreateDbContext(); return await db.ObjectInstances.AsNoTracking().SingleAsync(x => x.Name == name); }
        public async Task PublishAsync(int version, ObjectTemplateDocument doc) { Assert.Empty(ObjectTemplateValidator.Validate(doc)); await using var db = Factory.CreateDbContext(); db.ObjectTemplateVersions.Add(new DeviceObjectTemplateVersion { TemplateId = TemplateId, Version = version, DocumentJson = ObjectTemplateJson.Write(doc), CreatedBy = "test" }); await db.SaveChangesAsync(); }
        public Task<IReadOnlyList<object>> ApplyAsync(DeviceObjectInstance i, ObjectPlanPreview plan, Dictionary<string, string>? resolutions = null) => Service.UpgradeAsync(new([new(i.Id, plan.Version, i.Revision, plan.State, resolutions ?? [])]), null, "test", default);
        public async ValueTask DisposeAsync()
        {
            await _runtimeConnection.DisposeAsync();
            var target = Path.GetFullPath(_root);
            if (target.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) && Path.GetFileName(target).StartsWith("scada-objects-", StringComparison.Ordinal)) Directory.Delete(target, true);
        }
    }
    public sealed class Factory(string path) : IDbContextFactory<ConfigDbContext>
    {
        public ConfigDbContext CreateDbContext() => new(new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite($"Data Source={path};Pooling=False").Options);
    }
}
