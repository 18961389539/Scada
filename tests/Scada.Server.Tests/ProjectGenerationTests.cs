using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Data;
using Scada.Server.Generation;

namespace Scada.Server.Tests;

public sealed class ProjectGenerationSite : AuthorizationTests.Site;

public sealed class ProjectGenerationTests(ProjectGenerationSite site) : IClassFixture<ProjectGenerationSite>
{
    private readonly ProjectGenerationSite _site = site;

    private static readonly string BomCsv =
        "设备名称,设备编码,类别,型号,制造商,序列号,位置,协议,IP,端口,站号,保养周期(天),责任人\n" +
        "生成测试-电机,MTR-GEN-001,电机,YE3-132M-4,测试电机厂,SN-GEN-001,1#工位,ModbusTcp,127.0.0.1,502,1,90,张工\n" +
        "生成测试-变频器,VFD-GEN-001,变频器,ED-500,测试变频器厂,SN-GEN-002,1#工位,ModbusTcp,127.0.0.1,502,2,180,李工\n";

    private static readonly string PointCsv =
        "设备名称,测点名称,描述,区域,地址,数据类型,系数,偏移,单位,可写,存储方式,死区,存储周期(秒),最小值,最大值\n" +
        "生成测试-电机,电流,电机电流,HoldingRegister,0,Float,1,0,A,否,OnChange,0.1,600,0,200\n" +
        "生成测试-电机,运行状态,运行反馈,Coil,0,Bool,1,0,,否,OnChange,0,600,0,1\n" +
        "生成测试-电机,累计产量,累计产量,HoldingRegister,2,UInt32,1,0,件,否,OnChange,0,600,0,100000\n" +
        "生成测试-变频器,输出频率,输出频率,HoldingRegister,0,Float,0.01,0,Hz,是,OnChange,0.1,600,0,50\n";

    private static readonly string PlcCsv =
        "设备名称,变量名,数据类型,地址,注释,单位,可写\n" +
        "生成测试-S7,启动信号,Bool,M0.0,启动按钮反馈,,否\n" +
        "生成测试-S7,运行频率,Float,DB1.DBD0,变频器频率,Hz,否\n";

    private static readonly string OpcCsv =
        "设备名称,节点ID,显示名称,数据类型,单位,描述\n" +
        "生成测试-OPC,ns=2;s=Line1.Motor.Current,电机电流,Float,A,OPC 节点\n" +
        "生成测试-OPC,ns=2;s=Line1.Motor.Running,运行状态,Bool,,OPC 运行状态\n";

    private static readonly string IoCsv =
        "设备名称,点位名称,IO类型,IO地址,数据类型,单位,描述,量程下限,量程上限\n" +
        "生成测试-IO,启动按钮,DI,I0.0,Bool,,现场启动按钮,0,1\n" +
        "生成测试-IO,接触器输出,DO,Q0.0,Bool,,接触器线圈,0,1\n" +
        "生成测试-IO,压力传感器,AI,DB2.DBW0,Int16,kPa,气压,0,1000\n";

    private static readonly string AlarmCsv =
        "设备名称,测点名称,报警类型,阈值,等级,报警信息,原因,处置,触发延时(秒),恢复死区,位号,启用\n" +
        "生成测试-电机,电流,High,120,Critical,电机过载：检查负载与散热,负载过大,检查电机负载并复位,0,0.5,,是\n";

    private static readonly string FlowCsv =
        "序号,工序名称,设备名称,关联测点,工艺要求,是否趋势\n" +
        "1,上料检测,生成测试-电机,电流;运行状态,确认物料到位,是\n" +
        "2,输送驱动,生成测试-变频器,输出频率,按配方输出频率,是\n";

    private static MultipartFormDataContent BuildForm(params (string FileName, string Content, string Kind)[] files)
    {
        var form = new MultipartFormDataContent();
        foreach (var file in files)
        {
            var content = new ByteArrayContent(Encoding.UTF8.GetBytes(file.Content));
            content.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
            form.Add(content, "files", file.FileName);
        }
        form.Add(new StringContent(string.Join(",", files.Select(x => x.Kind))), "kinds");
        form.Add(new StringContent("skip"), "strategy");
        form.Add(new StringContent("批量生成集成测试"), "note");
        return form;
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"请求失败：{response.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static string Prop(JsonElement element, string name) => element.GetProperty(name).GetString() ?? "";

    [Fact]
    public async Task PreviewApplyAndRollbackGenerateAllArtifactsFromAllSources()
    {
        var admin = await _site.ClientAsync("admin");
        using var form = BuildForm(
            ("bom.csv", BomCsv, "bom"),
            ("points.csv", PointCsv, "pointTable"),
            ("plc.csv", PlcCsv, "plcVariables"),
            ("opc.csv", OpcCsv, "opcNodes"),
            ("io.csv", IoCsv, "ioList"),
            ("alarms.csv", AlarmCsv, "alarmList"),
            ("flow.csv", FlowCsv, "processFlow"));
        var preview = await ReadJsonAsync(await admin.PostAsync("/api/project-generation/preview", form));
        Assert.True(preview.GetProperty("canApply").GetBoolean(), preview.ToString());
        Assert.Equal(7, preview.GetProperty("sources").GetArrayLength());

        var planned = preview.GetProperty("planned");
        Assert.True(planned.GetProperty("devices").GetInt32() >= 5, planned.ToString());
        Assert.True(planned.GetProperty("tags").GetInt32() >= 11, planned.ToString());
        Assert.Equal(1, planned.GetProperty("alarmRules").GetInt32());
        Assert.True(planned.GetProperty("screens").GetInt32() >= 4, planned.ToString());
        Assert.True(planned.GetProperty("maintenancePlans").GetInt32() >= 2, planned.ToString());
        Assert.True(planned.GetProperty("testCases").GetInt32() >= 6, planned.ToString());

        var conflicts = preview.GetProperty("conflicts").EnumerateArray().ToList();
        Assert.DoesNotContain(conflicts, x => Prop(x, "severity") == "error");

        var sections = preview.GetProperty("sections").EnumerateArray().ToDictionary(x => Prop(x, "section"));
        Assert.True(sections.ContainsKey("devices"));
        Assert.True(sections.ContainsKey("tags"));
        Assert.True(sections.ContainsKey("alarmRules"));
        Assert.True(sections.ContainsKey("screens"));
        Assert.True(sections.ContainsKey("maintenancePlans"));
        Assert.True(sections.ContainsKey("testCases"));
        var tagSection = sections["tags"];
        Assert.True(tagSection.GetProperty("add").GetInt32() >= 11, tagSection.ToString());
        Assert.Contains(tagSection.GetProperty("entries").EnumerateArray(), e =>
            Prop(e, "key").Contains("生成测试-OPC|电机电流", StringComparison.OrdinalIgnoreCase)
            && Prop(e, "action") == "add");

        var token = Prop(preview, "token");
        var applyResponse = await admin.PostAsJsonAsync("/api/project-generation/apply", new { token, reason = "测试应用" });
        var applied = await ReadJsonAsync(applyResponse);
        var batch = applied.GetProperty("batch");
        var batchId = Prop(batch, "id");
        Assert.True(batch.GetProperty("versionBeforeId").GetInt32() > 0);
        Assert.True(batch.GetProperty("versionAfterId").GetInt32() > 0);
        Assert.True(batch.GetProperty("runtimeReloaded").GetBoolean());

        var factory = _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        await using (var db = await factory.CreateDbContextAsync())
        {
            var motor = await db.Devices.SingleOrDefaultAsync(x => x.Name == "生成测试-电机");
            Assert.NotNull(motor);
            Assert.Equal(ProtocolType.ModbusTcp, motor!.Protocol);
            var s7 = await db.Devices.SingleOrDefaultAsync(x => x.Name == "生成测试-S7");
            Assert.NotNull(s7);
            Assert.Equal(ProtocolType.SiemensS7, s7!.Protocol);
            var opc = await db.Devices.SingleOrDefaultAsync(x => x.Name == "生成测试-OPC");
            Assert.Equal(ProtocolType.OpcUa, opc!.Protocol);
            var motorTags = await db.Tags.Where(x => x.DeviceId == motor.Id).ToListAsync();
            Assert.Contains(motorTags, x => x.Name == "电流" && x.Address == 0 && x.Area == TagArea.HoldingRegister && x.DataType == TagDataType.Float && x.Unit == "A");
            Assert.Contains(motorTags, x => x.Name == "运行状态" && x.Area == TagArea.Coil && x.DataType == TagDataType.Bool);
            var opcTag = await db.Tags.FirstOrDefaultAsync(x => x.DeviceId == opc.Id && x.Name == "电机电流");
            Assert.NotNull(opcTag);
            Assert.Equal(TagArea.OpcNode, opcTag!.Area);
            Assert.Equal("ns=2;s=Line1.Motor.Current", opcTag.NodeId);
            var s7Tag = await db.Tags.FirstOrDefaultAsync(x => x.Name == "运行频率");
            Assert.Equal(TagArea.DataBlock, s7Tag!.Area);
            Assert.Equal(1, s7Tag.DbNumber);
            var currentTag = motorTags.First(x => x.Name == "电流");
            var rule = await db.AlarmRules.SingleOrDefaultAsync(x => x.TagId == currentTag.Id);
            Assert.NotNull(rule);
            Assert.Equal(AlarmRuleType.High, rule!.Type);
            Assert.Equal(120, rule.Threshold);
            Assert.Equal(AlarmLevel.Critical, rule.Level);
            Assert.Equal(2, await db.Assets.CountAsync(x => x.Code.StartsWith("MTR-GEN") || x.Code.StartsWith("VFD-GEN")));
            Assert.Equal(2, await db.MaintenancePlans.CountAsync(x => x.Title.EndsWith("定期保养")));
            Assert.True(await db.ProcessScreens.CountAsync(x => x.Name.EndsWith("· 诊断画面")) >= 5);
            Assert.Equal(1, await db.ProcessScreens.CountAsync(x => x.Name == "基础 HMI · 工艺总览"));
            Assert.Equal(1, await db.ProcessScreens.CountAsync(x => x.Name == "趋势曲线总览"));
            var scenario = await db.ProjectBusinessScenarios.FirstOrDefaultAsync(x => x.Name.Contains("报警") && x.Name.Contains("生成测试-电机"));
            Assert.NotNull(scenario);
            Assert.Contains("alarm-raised", scenario!.AssertionsJson);
            var offline = await db.ProjectBusinessScenarios.FirstOrDefaultAsync(x => x.Name.Contains("通信中断") && x.Name.Contains("生成测试-电机"));
            Assert.NotNull(offline);
            Assert.Contains("device-offline", offline!.StepsJson);
        }

        // 生成的报警回归用例可以实际运行通过，验证引用的测点与规则 ID 在应用阶段已正确改写。
        var scenarios = await admin.GetFromJsonAsync<JsonElement>("/api/project-scenarios");
        var generatedAlarmScenario = scenarios.EnumerateArray().First(x =>
            Prop(x, "name").Contains("报警") && Prop(x, "name").Contains("生成测试-电机"));
        var scenarioId = generatedAlarmScenario.GetProperty("id").GetInt32();
        var run = await ReadJsonAsync(await admin.PostAsync($"/api/project-scenarios/{scenarioId}/run", null));
        Assert.True(run.GetProperty("passed").GetBoolean(), run.ToString());

        var batches = await admin.GetFromJsonAsync<JsonElement>("/api/project-generation/batches?limit=10");
        Assert.Contains(batches.EnumerateArray(), x => Prop(x, "id") == batchId);

        var rollback = await ReadJsonAsync(await admin.PostAsync($"/api/project-generation/batches/{batchId}/rollback",
            JsonContent.Create(new { reason = "测试回退" })));
        Assert.True(rollback.GetProperty("rolledBackTs").GetInt64() > 0);
        Assert.True(rollback.GetProperty("rollbackVersionId").GetInt32() > 0);

        await using (var db = await factory.CreateDbContextAsync())
        {
            Assert.Null(await db.Devices.FirstOrDefaultAsync(x => x.Name == "生成测试-电机"));
            Assert.Null(await db.Devices.FirstOrDefaultAsync(x => x.Name == "生成测试-S7"));
            Assert.Null(await db.Devices.FirstOrDefaultAsync(x => x.Name == "生成测试-OPC"));
            Assert.Null(await db.Tags.FirstOrDefaultAsync(x => x.Name == "运行频率"));
            Assert.Null(await db.Assets.FirstOrDefaultAsync(x => x.Code == "MTR-GEN-001"));
            Assert.Null(await db.ProjectBusinessScenarios.FirstOrDefaultAsync(x => x.Name.Contains("生成测试-电机")));
            Assert.Equal(0, await db.ProcessScreens.CountAsync(x => x.Name == "生成测试-电机 · 诊断画面"));
        }
        var again = await admin.PostAsJsonAsync($"/api/project-generation/batches/{batchId}/rollback", new { });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [Fact]
    public async Task DuplicateAddressAndDuplicateTagBlockPreviewAndApplyAndPermissionsAreEnforced()
    {
        var admin = await _site.ClientAsync("admin");
        var badPoint = "设备名称,测点名称,区域,地址,数据类型\n" +
                       "冲突测试-设备,A点,HoldingRegister,10,Float\n" +
                       "冲突测试-设备,B点,HoldingRegister,10,Float\n";
        using var conflictForm = BuildForm(("bad.csv", badPoint, "pointTable"));
        var preview = await ReadJsonAsync(await admin.PostAsync("/api/project-generation/preview", conflictForm));
        Assert.False(preview.GetProperty("canApply").GetBoolean());
        Assert.Contains(preview.GetProperty("conflicts").EnumerateArray(), x => Prop(x, "code") == "duplicate-address" && Prop(x, "severity") == "error");
        var token = Prop(preview, "token");
        var blocked = await admin.PostAsJsonAsync("/api/project-generation/apply", new { token });
        Assert.Equal(HttpStatusCode.BadRequest, blocked.StatusCode);

        var duplicateTag = "设备名称,测点名称,区域,地址,数据类型\n" +
                           "冲突测试-设备,同名点,HoldingRegister,1,Float\n" +
                           "冲突测试-设备,同名点,HoldingRegister,2,Int16\n";
        using var duplicateForm = BuildForm(("dup.csv", duplicateTag, "pointTable"));
        var dupPreview = await ReadJsonAsync(await admin.PostAsync("/api/project-generation/preview", duplicateForm));
        Assert.False(dupPreview.GetProperty("canApply").GetBoolean());
        Assert.Contains(dupPreview.GetProperty("conflicts").EnumerateArray(), x => Prop(x, "code") == "duplicate-tag");

        // 仅具备区域配置权限的账号不能调用批量生成（需要全局配置权限）。
        var cfgA = await _site.ClientAsync("cfgA");
        using var deniedForm = BuildForm(("bom.csv", BomCsv, "bom"));
        var denied = await cfgA.PostAsync("/api/project-generation/preview", deniedForm);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    [Fact]
    public async Task OpcUaXmlAndExistingConflictStrategiesWork()
    {
        var admin = await _site.ClientAsync("admin");
        var xml = """
                  <?xml version="1.0" encoding="utf-8"?>
                  <UANodeSet xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd">
                    <UAVariable NodeId="ns=3;s=Plant.Line1.Pressure" BrowseName="3:Pressure" DataType="i=10">
                      <DisplayName>气压</DisplayName>
                    </UAVariable>
                    <UAVariable NodeId="ns=3;s=Plant.Line1.Running" BrowseName="3:Running" DataType="i=1">
                      <DisplayName>运行</DisplayName>
                    </UAVariable>
                  </UANodeSet>
                  """;
        var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes(xml));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/xml");
        form.Add(content, "files", "opcua-nodes.xml");
        form.Add(new StringContent("auto"), "kinds");
        var preview = await ReadJsonAsync(await admin.PostAsync("/api/project-generation/preview", form));
        Assert.True(preview.GetProperty("canApply").GetBoolean(), preview.ToString());
        var tags = preview.GetProperty("sections").EnumerateArray().First(x => Prop(x, "section") == "tags");
        Assert.Equal(2, tags.GetProperty("add").GetInt32());
        Assert.Contains(tags.GetProperty("entries").EnumerateArray(), e => Prop(e, "key").Contains("气压"));

        // 对已存在的同名测点：skip 保留原配置、overwrite 更新、rename 生成新点。
        var existingCsv = "设备名称,测点名称,区域,地址,数据类型,单位,描述\n生成测试-冲突,温度,HoldingRegister,5,Float,℃,原始描述\n";
        using var first = BuildForm(("existing.csv", existingCsv, "pointTable"));
        var firstPreview = await ReadJsonAsync(await admin.PostAsync("/api/project-generation/preview", first));
        await ReadJsonAsync(await admin.PostAsJsonAsync("/api/project-generation/apply", new { token = Prop(firstPreview, "token") }));

        var changedCsv = "设备名称,测点名称,区域,地址,数据类型,单位,描述\n生成测试-冲突,温度,HoldingRegister,5,Float,℃,修改后的描述\n";
        using var skipForm = BuildForm(("changed.csv", changedCsv, "pointTable"));
        var skipPreview = await ReadJsonAsync(await admin.PostAsync("/api/project-generation/preview", skipForm));
        Assert.Contains(skipPreview.GetProperty("conflicts").EnumerateArray(), x => Prop(x, "code") == "existing-conflict");
        var skipSection = skipPreview.GetProperty("sections").EnumerateArray().First(x => Prop(x, "section") == "tags");
        var skipEntry = skipSection.GetProperty("entries").EnumerateArray().First(x => Prop(x, "key").Contains("生成测试-冲突|温度"));
        Assert.Equal("skip", Prop(skipEntry, "action"));

        var overwriteForm = new MultipartFormDataContent();
        overwriteForm.Add(new ByteArrayContent(Encoding.UTF8.GetBytes(changedCsv)), "files", "changed.csv");
        overwriteForm.Add(new StringContent("pointTable"), "kinds");
        overwriteForm.Add(new StringContent("overwrite"), "strategy");
        var overwritePreview = await ReadJsonAsync(await admin.PostAsync("/api/project-generation/preview", overwriteForm));
        var tagSection = overwritePreview.GetProperty("sections").EnumerateArray().First(x => Prop(x, "section") == "tags");
        var updateEntry = tagSection.GetProperty("entries").EnumerateArray().First(x => Prop(x, "key").Contains("生成测试-冲突|温度"));
        Assert.Equal("update", Prop(updateEntry, "action"));
        Assert.Contains(updateEntry.GetProperty("changes").EnumerateArray(), c => Prop(c, "field") == "描述" && Prop(c, "new") == "修改后的描述");

        var renameForm = new MultipartFormDataContent();
        renameForm.Add(new ByteArrayContent(Encoding.UTF8.GetBytes(changedCsv)), "files", "changed.csv");
        renameForm.Add(new StringContent("pointTable"), "kinds");
        renameForm.Add(new StringContent("rename"), "strategy");
        var renamePreview = await ReadJsonAsync(await admin.PostAsync("/api/project-generation/preview", renameForm));
        var renameSection = renamePreview.GetProperty("sections").EnumerateArray().First(x => Prop(x, "section") == "tags");
        Assert.Contains(renameSection.GetProperty("entries").EnumerateArray(), x => Prop(x, "action") == "rename" && Prop(x, "key").Contains("温度_生成"));
    }

    [Fact]
    public async Task ThousandPointPreviewCompletesAndGeneratesBatchedArtifacts()
    {
        var admin = await _site.ClientAsync("admin");
        var csv = new StringBuilder();
        csv.AppendLine("设备名称,测点名称,区域,地址,数据类型,单位,描述,最小值,最大值");
        for (var device = 1; device <= 10; device++)
        for (var point = 0; point < 100; point++)
            csv.AppendLine($"百万点-设备{device},测点{point:000},HoldingRegister,{point * 2},Float,℃,批量生成测点 {point},0,100");
        using var form = BuildForm(("thousand.csv", csv.ToString(), "pointTable"));
        var started = DateTime.UtcNow;
        var preview = await ReadJsonAsync(await admin.PostAsync("/api/project-generation/preview", form));
        var elapsed = DateTime.UtcNow - started;
        Assert.True(preview.GetProperty("canApply").GetBoolean(), preview.ToString());
        Assert.Equal(1000, preview.GetProperty("planned").GetProperty("tags").GetInt32());
        Assert.Equal(10, preview.GetProperty("planned").GetProperty("devices").GetInt32());
        var tagSection = preview.GetProperty("sections").EnumerateArray().First(x => Prop(x, "section") == "tags");
        Assert.True(tagSection.GetProperty("truncated").GetBoolean());
        Assert.Equal(300, tagSection.GetProperty("entries").GetArrayLength());
        Assert.True(elapsed < TimeSpan.FromSeconds(20), $"1000 点预览耗时过长：{elapsed.TotalSeconds:0.0}s");

        var applied = await ReadJsonAsync(await admin.PostAsJsonAsync("/api/project-generation/apply", new { token = Prop(preview, "token") }));
        var batchId = Prop(applied.GetProperty("batch"), "id");
        var factory = _site.Services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        await using (var db = await factory.CreateDbContextAsync())
        {
            Assert.Equal(1000, await db.Tags.CountAsync(x => x.Name.StartsWith("测点") && x.DeviceId != null && x.Description!.StartsWith("批量生成测点")));
            Assert.Equal(10, await db.Devices.CountAsync(x => x.Name.StartsWith("百万点-设备")));
            Assert.Equal(10, await db.ProcessScreens.CountAsync(x => x.Name.Contains("百万点-设备") && x.Name.EndsWith("诊断画面")));
            Assert.Equal(10, await db.ProjectBusinessScenarios.CountAsync(x => x.Name.Contains("百万点-设备") && x.Name.Contains("通信中断")));
        }
        await ReadJsonAsync(await admin.PostAsync($"/api/project-generation/batches/{batchId}/rollback", JsonContent.Create(new { })));
    }
}
