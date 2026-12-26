using Scada.Collector.EtherNetIp;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;

namespace Scada.Collector.Tests;

public sealed class EtherNetIpWireTests
{
    private static Device Device(string plcType = "ControlLogix", int timeoutMs = 1200) => new()
    {
        Id = 1, Name = "eip-wire", Protocol = ProtocolType.EtherNetIp, Host = "127.0.0.1", Port = 44818,
        TimeoutMs = timeoutMs, ProtocolOptions = $$"""{"plcType":"{{plcType}}"}"""
    };

    private static Tag T(int id, string address, TagDataType type, bool writable = false) => new()
    {
        Id = id, DeviceId = 1, Name = $"t{id}", Area = TagArea.Address, NodeId = address, DataType = type, Writable = writable
    };

    [Fact]
    public async Task ControlLogixCipCoversColdStartIdentityBatchReadWriteBadQualityDropAndRecovery()
    {
        await using var sim = new EtherNetIpSimulator();
        sim.AddCipTag("MyDint", EtherNetIpSimulator.CipDataType.Int32, 42);
        sim.AddCipTag("MyReal", EtherNetIpSimulator.CipDataType.Float, 12.5);
        sim.AddCipTag("MyBool", EtherNetIpSimulator.CipDataType.Bool, 0);
        for (var i = 0; i < 96; i++) sim.AddCipTag($"Batch{i}", EtherNetIpSimulator.CipDataType.Int16, i - 40);
        var device = Device();
        await using var driver = new EtherNetIpDriver();

        await driver.ConnectAsync(device);
        Assert.True(driver.IsConnected);
        Assert.NotNull(driver.Identity);
        Assert.Equal("TestPLC", driver.Identity!.ProductName);
        Assert.Equal((ushort)1, driver.Identity.VendorId);

        var tags = new List<Tag>
        {
            T(1, "MyDint", TagDataType.Int32, true),
            T(2, "MyReal", TagDataType.Float, true),
            T(3, "MyBool", TagDataType.Bool, true)
        };
        tags.AddRange(Enumerable.Range(0, 96).Select(i => T(10 + i, $"Batch{i}", TagDataType.Int16)));
        var plan = new ReadPlan { DeviceId = 1, Tags = tags };
        var values = (await driver.ReadAsync(device, plan)).ToDictionary(x => x.TagId);
        Assert.Equal(42, values[1].Value);
        Assert.Equal(12.5, values[2].Value);
        Assert.Equal(0, values[3].Value);
        Assert.All(Enumerable.Range(0, 96), i => Assert.Equal(i - 40, values[10 + i].Value));
        Assert.All(values.Values, v => Assert.Equal(TagQuality.Good, v.Quality));

        try
        {
            await driver.WriteAsync(device, tags[0], 1234);
            await driver.WriteAsync(device, tags[1], 25.25);
            await driver.WriteAsync(device, tags[2], 1);
        }
        catch (Exception ex) { Assert.Fail(ex.Message + "\n" + sim.TraceText); }
        Assert.Equal(1234, sim.ReadCipNumber("MyDint"));
        Assert.Equal(25.25, sim.ReadCipNumber("MyReal"));
        Assert.Equal(1, sim.ReadCipNumber("MyBool"));
        values = (await driver.ReadAsync(device, plan)).ToDictionary(x => x.TagId);
        Assert.Equal(1234, values[1].Value);
        Assert.Equal(25.25, values[2].Value);
        Assert.Equal(1, values[3].Value);

        // 单点不存在只影响该点，连接保持；全部失败且为设备级故障才断开。
        var withMissing = await driver.ReadAsync(device, new ReadPlan { DeviceId = 1, Tags = [T(1, "MyDint", TagDataType.Int32), T(99, "NoSuchTag", TagDataType.Int32)] });
        Assert.Equal(TagQuality.Good, withMissing.Single(x => x.TagId == 1).Quality);
        Assert.Equal(TagQuality.Bad, withMissing.Single(x => x.TagId == 99).Quality);
        Assert.True(driver.IsConnected);

        sim.Silent = true;
        sim.DropClients();
        await Assert.ThrowsAnyAsync<Exception>(() => driver.ReadAsync(device, plan));
        Assert.False(driver.IsConnected);
        sim.Silent = false;
        values = (await PollUntilRecoveredAsync(sim, driver, device, plan)).ToDictionary(x => x.TagId);
        Assert.Equal(1234, values[1].Value);
        Assert.Equal(25.25, values[2].Value);
        Assert.Equal(1, values[3].Value);
        Assert.All(Enumerable.Range(0, 96), i => Assert.Equal(i - 40, values[10 + i].Value));
        Assert.True(driver.IsConnected);

        // 无响应超时：设备级超时断开，恢复响应后重新连接可继续采集。
        sim.Silent = true;
        await Assert.ThrowsAnyAsync<Exception>(() => driver.ReadAsync(device, plan));
        Assert.False(driver.IsConnected);
        sim.Silent = false;
        values = (await PollUntilRecoveredAsync(sim, driver, device, plan)).ToDictionary(x => x.TagId);
        Assert.Equal(1234, values[1].Value);
        Assert.True(driver.IsConnected);
    }

    // libplctag 的会话在断线/无响应后会先做内部退避或等待会话线程释放被中止的请求，期间读取以 Timeout/Abort 失败
    // 并使驱动断开。采集器按轮询周期重新 Connect，这里同样按轮询方式重试，验证最终自动恢复且值/质量完整。
    private static async Task<IReadOnlyList<RawTagValue>> PollUntilRecoveredAsync(
        EtherNetIpSimulator sim, EtherNetIpDriver driver, Device device, ReadPlan plan)
    {
        Exception? lastError = null;
        var deadline = Environment.TickCount64 + 20_000;
        while (Environment.TickCount64 < deadline)
        {
            try
            {
                await driver.ConnectAsync(device);
                var attempt = await driver.ReadAsync(device, plan);
                if (attempt.All(v => v.Quality == TagQuality.Good)) return attempt;
                lastError = new IOException($"仍有 {attempt.Count(v => v.Quality != TagQuality.Good)} 个坏点");
            }
            catch (Exception ex) { lastError = ex; }
            await Task.Delay(250);
        }
        Assert.Fail($"EtherNet/IP 20s 内未恢复：{lastError?.Message}\n{sim.TraceText}");
        return [];
    }

    [Theory]
    [InlineData("Slc500")]
    [InlineData("MicroLogix")]
    public async Task PcccReadsWritesMaximumAddressAndRecoversAfterDrop(string plcType)
    {
        await using var sim = new EtherNetIpSimulator();
        sim.SetSlcWord(7, 0, 1234);
        sim.SetSlcWord(7, 255, -123);
        sim.SetSlcFloat(8, 0, 12.5f);
        sim.SetSlcFloat(8, 255, 99.25f);
        var device = Device(plcType);
        await using var driver = new EtherNetIpDriver();
        await driver.ConnectAsync(device);

        var word = T(1, "N7:0", TagDataType.Int16, true);
        var maximumWord = T(2, "N7:255", TagDataType.Int16);
        var real = T(3, "F8:0", TagDataType.Float, true);
        var maximumReal = T(4, "F8:255", TagDataType.Float);
        var plan = new ReadPlan { DeviceId = 1, Tags = [word, maximumWord, real, maximumReal] };
        var values = (await driver.ReadAsync(device, plan)).ToDictionary(x => x.TagId);
        Assert.True(values[1].Value == 1234, $"N7:0={values[1].Value} {values[1].Quality} {values[1].Error} trace:\n{sim.TraceText}");
        Assert.True(values[2].Value == -123, $"N7:255={values[2].Value}");
        Assert.True(values[3].Value == 12.5, $"F8:0={values[3].Value}");
        Assert.True(values[4].Value == 99.25, $"F8:255={values[4].Value}");
        Assert.All(values.Values, v => Assert.Equal(TagQuality.Good, v.Quality));

        await driver.WriteAsync(device, word, 4321);
        await driver.WriteAsync(device, real, 25.25);
        Assert.Equal(4321, sim.GetSlcWord(7, 0));
        Assert.Equal(25.25f, sim.GetSlcFloat(8, 0));
        values = (await driver.ReadAsync(device, plan)).ToDictionary(x => x.TagId);
        Assert.Equal(4321, values[1].Value);
        Assert.Equal(25.25, values[3].Value);

        // 不存在的元素只使该点坏质量，不拆链路。
        var partial = await driver.ReadAsync(device, new ReadPlan { DeviceId = 1, Tags = [word, T(98, "N7:200", TagDataType.Int16), T(99, "F8:200", TagDataType.Float)] });
        Assert.Equal(TagQuality.Good, partial.Single(x => x.TagId == 1).Quality);
        Assert.Equal(TagQuality.Bad, partial.Single(x => x.TagId == 98).Quality);
        Assert.Equal(TagQuality.Bad, partial.Single(x => x.TagId == 99).Quality);
        Assert.True(driver.IsConnected);

        sim.Silent = true;
        sim.DropClients();
        await Assert.ThrowsAnyAsync<Exception>(() => driver.ReadAsync(device, plan));
        Assert.False(driver.IsConnected);
        sim.Silent = false;
        await driver.ConnectAsync(device);
        Assert.Equal(4321, (await driver.ReadAsync(device, new ReadPlan { DeviceId = 1, Tags = [word] })).Single().Value);
    }

    [Fact]
    public async Task ListIdentityAcceptsRealOdvaItemTypeAndRejectsMalformedPayload()
    {
        var sim = new EtherNetIpSimulator();
        await using (sim)
        {
            var identity = await EtherNetIpIdentityReader.ReadAsync("127.0.0.1", 44818, 2000);
            Assert.NotNull(identity);
            Assert.Equal("TestPLC", identity!.ProductName);
            Assert.Equal((ushort)1, identity.VendorId);
        }
        Assert.Null(EtherNetIpIdentityReader.Parse([0, 0, 0x0C, 0, 10, 0, 1, 2]));
    }
}
