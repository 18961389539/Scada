using System.Text.Json;
using Scada.Collector.Iec104;
using Scada.Protocols.Iec104;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Protocols;
using static Scada.Protocols.Iec104.Iec104Types;
using ProtocolType = Scada.Core.Enums.ProtocolType;

namespace Scada.Collector.Tests;

public class Iec104Tests
{
    private static Tag T(int id, string address, TagDataType type, bool writable = false) =>
        new() { Id = id, DeviceId = 1, Name = $"t{id}", Area = TagArea.Address, NodeId = address, DataType = type, Writable = writable };

    private static Device D(int port, object? options = null) => new()
    {
        Id = 1, Name = "rtu", Protocol = ProtocolType.Iec104, Host = "127.0.0.1", Port = port, TimeoutMs = 1500,
        ProtocolOptions = JsonSerializer.Serialize(options ?? new { commonAddress = 7 })
    };

    private static async Task<T> Eventually<T>(Func<Task<T>> read, Func<T, bool> ok, int timeoutMs = 3000)
    {
        var until = Environment.TickCount64 + timeoutMs; T last;
        do { last = await read(); if (ok(last)) return last; await Task.Delay(30); } while (Environment.TickCount64 < until);
        return last;
    }

    [Fact]
    public void AddressAndDeviceValidation()
    {
        Assert.True(Iec104Address.TryParse("M_SP:1001;cmd=C_SC:5001;sbo=0", out var a, out _));
        Assert.Equal(Iec104Monitor.SP, a.Monitor); Assert.Equal(Iec104Command.SC, a.Command); Assert.Equal(5001, a.CommandIoa); Assert.False(a.SelectBeforeOperate);
        Assert.False(Iec104Address.TryParse("M_XX:1", out _, out _));
        Assert.False(Iec104Address.TryParse("M_SP:0", out _, out _));
        Assert.False(Iec104Address.TryParse("M_SP:1;sbo=1", out _, out _));
        var device = new Device { Name = "r", Protocol = ProtocolType.Iec104, Host = "h", Port = 2404 };
        Assert.Null(ConfigurationValidator.Device(device));
        device.ProtocolOptions = "{\"t2Sec\":20}"; Assert.Contains("t2", ConfigurationValidator.Device(device));
        device.ProtocolOptions = "{\"commonAddress\":65535}"; Assert.Contains("公共地址", ConfigurationValidator.Device(device));
        device.ProtocolOptions = "";
        Assert.Contains("Bool", ConfigurationValidator.Tag(T(1, "M_SP:1", TagDataType.Float), device));
        Assert.Contains("cmd", ConfigurationValidator.Tag(T(1, "M_ME_NC:1", TagDataType.Float, true), device));
        Assert.Contains("可写", ConfigurationValidator.Tag(T(1, "M_ME_NC:1;cmd=C_SE_NC:2", TagDataType.Float), device));
        Assert.Contains("Bool", ConfigurationValidator.Tag(T(1, "M_DP:1;cmd=C_DC:2", TagDataType.Int16, true), device));
        Assert.Null(ConfigurationValidator.Tag(T(1, "M_DP:1;cmd=C_DC:2", TagDataType.Bool, true), device));
    }

    [Fact]
    public void Cp56RoundTripAndInvalidFlag()
    {
        var t = new DateTime(2026, 10, 25, 3, 4, 5, 678, DateTimeKind.Utc);
        var bytes = Iec104Codec.Cp56(t);
        Assert.Equal(new DateTimeOffset(t).ToUnixTimeMilliseconds(), Iec104Codec.Cp56Ms(bytes, true));
        bytes[2] |= 0x80; Assert.Null(Iec104Codec.Cp56Ms(bytes, true));
    }

    [Fact]
    public async Task StartupInterrogatesSyncsClockAndMapsQualityAndTimestamps()
    {
        await using var rtu = new Iec104Simulator();
        var ts = new DateTime(2026, 1, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        rtu.Image.AddRange([
            (M_SP_NA, 1001, [0x01]),
            (M_DP_NA, 2001, [0x02]),
            (M_DP_NA, 2002, [0x00]),
            (M_ME_NA, 3001, [0x00, 0x40, 0x00]),             // 0.5
            (M_ME_NB, 3002, Iec104Simulator.Scaled(-123, 0x40)), // NT → Uncertain
            (M_ME_NC, 3003, Iec104Simulator.Float(12.5f)),
            (M_ME_NC, 3004, Iec104Simulator.Float(1f, 0x80)),     // IV → Bad
            (M_IT_NA, 4001, Iec104Simulator.Counter(123456)),
        ]);
        var device = D(rtu.Port, new { commonAddress = 7, counterIntervalSec = 3600 });
        await using var driver = new Iec104Driver();
        await driver.ConnectAsync(device);
        Assert.Contains(U_StartDtAct, rtu.UFrames);
        var plan = new ReadPlan { Tags = [T(1, "M_SP:1001", TagDataType.Bool), T(2, "M_DP:2001", TagDataType.Bool), T(3, "M_DP:2002", TagDataType.Bool),
            T(4, "M_ME_NA:3001", TagDataType.Float), T(5, "M_ME_NB:3002", TagDataType.Int16), T(6, "M_ME_NC:3003", TagDataType.Float),
            T(7, "M_ME_NC:3004", TagDataType.Float), T(8, "M_IT:4001", TagDataType.Int32), T(9, "M_SP:9999", TagDataType.Bool), T(10, "M_DP:2001", TagDataType.UInt16)] };
        var v = (await Eventually(() => driver.ReadAsync(device, plan), _ => driver.GeneralInterrogationComplete)).ToDictionary(x => x.TagId);
        var received = rtu.Received.ToArray();
        Assert.Equal(C_CS_NA, received[0].TypeId); Assert.Equal(C_IC_NA, received[1].TypeId); Assert.Equal(20, received[1].Objects[0].Element[0]);
        Assert.Contains(received, x => x.TypeId == C_CI_NA && x.Objects[0].Element[0] == 5);
        Assert.Equal(1, v[1].Value); Assert.Equal(1, v[2].Value);
        Assert.Equal(TagQuality.Bad, v[3].Quality); Assert.Contains("中间", v[3].Error);
        Assert.Equal(0.5, v[4].Value); Assert.Equal(-123, v[5].Value); Assert.Equal(TagQuality.Uncertain, v[5].Quality);
        Assert.Equal(12.5, v[6].Value); Assert.Equal(TagQuality.Bad, v[7].Quality);
        Assert.Equal(123456, v[8].Value);
        Assert.Equal(TagQuality.Bad, v[9].Quality); Assert.Contains("未上送", v[9].Error);
        Assert.Equal(2, v[10].Value); // 非 Bool 的双点测点给出原始 DPI
        // 自发上送带时标（M_ME_TF）与 SQ=1 顺序信息体
        await rtu.Send(M_ME_TF, CotSpont, 3003, [.. Iec104Simulator.Float(99f)[..5], .. Iec104Codec.Cp56(ts)]);
        await rtu.SendSequence(M_SP_NA, CotSpont, 1001, [0x00], [0x01]);
        v = (await Eventually(() => driver.ReadAsync(device, plan), x => x.Single(y => y.TagId == 6).Value == 99 && x.Single(y => y.TagId == 1).Value == 0)).ToDictionary(x => x.TagId);
        Assert.Equal(new DateTimeOffset(ts).ToUnixTimeMilliseconds(), v[6].SourceTs);
        Assert.Equal(0, v[1].Value);
        // 其他公共地址的数据忽略
        await rtu.Send(M_ME_NC, CotSpont, 3003, Iec104Simulator.Float(-1f), ca: 8);
        await Task.Delay(100);
        Assert.Equal(99, (await driver.ReadAsync(device, plan)).Single(x => x.TagId == 6).Value);
    }

    [Fact]
    public async Task SelectBeforeOperateCommandsAndRejections()
    {
        await using var rtu = new Iec104Simulator();
        rtu.Image.Add((M_SP_NA, 1001, [0x00]));
        rtu.OnExecute = (type, ioa, e) => { if (type == C_SC_NA) _ = rtu.Send(M_SP_NA, CotSpont, 1001, [(byte)(e[0] & 1)]); };
        var device = D(rtu.Port);
        await using var driver = new Iec104Driver();
        await driver.ConnectAsync(device);
        var breaker = T(1, "M_SP:1001;cmd=C_SC:5001", TagDataType.Bool, true);
        await driver.WriteAsync(device, breaker, 1);
        var commands = rtu.Received.Where(x => x.TypeId == C_SC_NA).ToArray();
        Assert.Equal(2, commands.Length);
        Assert.Equal(0x81, commands[0].Objects[0].Element[0]); // SELECT, SCS=1
        Assert.Equal(0x01, commands[1].Objects[0].Element[0]); // EXECUTE
        Assert.Equal(5001, commands[1].Objects[0].Ioa);
        Assert.Equal(1, (await Eventually(() => driver.ReadAsync(device, new ReadPlan { Tags = [breaker] }), x => x[0].Value == 1))[0].Value);

        // 直接执行（sbo=0）设定值
        float? setpoint = null;
        rtu.OnExecute = (type, _, e) => { if (type == C_SE_NC) setpoint = BitConverter.ToSingle(e, 0); };
        await driver.WriteAsync(device, T(2, "M_ME_NC:3001;cmd=C_SE_NC:6001;sbo=0", TagDataType.Float, true), 42.5);
        Assert.Equal(42.5f, setpoint);
        Assert.Single(rtu.Received, x => x.TypeId == C_SE_NC);

        // 子站否定选择 → 不执行
        rtu.RejectSelect = true;
        var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() => driver.WriteAsync(device, breaker, 0));
        Assert.Contains("未执行", rejected.Message);
        Assert.Equal(3, rtu.Received.Count(x => x.TypeId == C_SC_NA));
        rtu.RejectSelect = false;

        // 无 ACTTERM → 结果未知
        rtu.DropActTerm = true;
        var unknown = await Assert.ThrowsAsync<IOException>(() => driver.WriteAsync(device, T(3, "M_DP:2001;cmd=C_DC:5002", TagDataType.Bool, true), 1));
        Assert.Contains("结果未知", unknown.Message);
        Assert.Equal(0x82, rtu.Received.Last(x => x.TypeId == C_DC_NA).Objects[0].Element[0] | 0x80); // DCO=2 (ON)

        // 执行无 ACTCON → 结果未知（TimeoutException）
        rtu.DropActTerm = false; rtu.DropExecuteCon = true;
        await Assert.ThrowsAsync<TimeoutException>(() => driver.WriteAsync(device, breaker, 1));

// SELECT 超时（子站不回 ACTCON）→ 撤销帧确实发出，消息应如实说"已发送撤销"。
        rtu.DropSelectCon = true;
        var notSelected = await Assert.ThrowsAsync<IOException>(() => driver.WriteAsync(device, breaker, 1));
        Assert.Contains("已发送撤销", notSelected.Message);
        // 撤销帧写入 socket 后由 simulator 的读循环异步处理，断言前必须等它真的收到，否则并行跑会输在时序上。
        Assert.True(await Eventually(() => Task.FromResult(rtu.Received.Any(x => x.TypeId == C_SC_NA && x.Cause == CotDeact && (x.Objects[0].Element[^1] & 0x80) != 0)), x => x));
        rtu.DropSelectCon = false;
        Assert.Throws<InvalidOperationException>(() => Iec104Driver.Encode(Iec104Command.SE_NA, 1.5));
    }

    [Fact]
    public async Task AcknowledgesWithSFramesAndDetectsDeadLinkViaTestFrame()
    {
        await using var rtu = new Iec104Simulator();
        var device = D(rtu.Port, new { commonAddress = 7, w = 2, k = 12, t1Sec = 2, t2Sec = 1, t3Sec = 1, clockSync = false });
        await using var driver = new Iec104Driver();
        await driver.ConnectAsync(device);
        for (var i = 0; i < 4; i++) await rtu.Send(M_SP_NA, CotSpont, 1, [0x01]);
        await Eventually(() => Task.FromResult(rtu.SFrames), x => x >= 2);
        Assert.True(rtu.SFrames >= 2); // w=2：每两个 I 帧确认一次（GI 的 ACTCON/ACTTERM 也计入）
        await Eventually(() => Task.FromResult(rtu.UFrames.Contains(U_TestFrAct)), x => x, 3000);
        Assert.Contains(U_TestFrAct, rtu.UFrames);
        Assert.True(driver.IsConnected);
        rtu.IgnoreTestFr = true;
        Assert.False(await Eventually(() => Task.FromResult(driver.IsConnected), x => !x, 6000));
        Assert.Contains("TESTFR", driver.LastError);
    }

    [Fact]
    public async Task SequenceErrorClosesConnectionAndReconnectRestartsInterrogation()
    {
        await using var rtu = new Iec104Simulator();
        var device = D(rtu.Port);
        await using var driver = new Iec104Driver();
        await driver.ConnectAsync(device);
        rtu.SkipSendSequence();
        await rtu.Send(M_SP_NA, CotSpont, 1, [0x01]);
        Assert.False(await Eventually(() => Task.FromResult(driver.IsConnected), x => !x));
        Assert.Contains("序号", driver.LastError);
        await Assert.ThrowsAsync<IOException>(() => driver.ReadAsync(device, new ReadPlan { Tags = [T(1, "M_SP:1", TagDataType.Bool)] }));
        // 序号错误后驱动会立刻断开，子站缓冲里尚未处理的帧可能随 RST 一起丢掉——
        // 第一次总召是否被计入不可靠。这里只断言"重连后又发了一次总召"。
        var before = rtu.Received.Count(x => x.TypeId == C_IC_NA);
        await driver.ConnectAsync(device);
        Assert.True(driver.IsConnected);
        var interrogations = await Eventually(() => Task.FromResult(rtu.Received.Count(x => x.TypeId == C_IC_NA)), x => x > before);
        Assert.True(interrogations > before,
            $"重连后未重新总召：C_IC_NA={interrogations}（重连前 {before}），connected={driver.IsConnected}，lastError={driver.LastError}，" +
            $"received=[{string.Join(",", rtu.Received.Select(x => x.TypeId))}]，uframes=[{string.Join(",", rtu.UFrames)}]");
    }

    [Fact]
    public async Task RegulatingStepUsesSelectBeforeOperateAndTheSameTimeout()
    {
        Assert.True(Iec104Address.TryParse("M_ST:7;cmd=C_RC:9", out var address, out _));
        Assert.Equal(Iec104Command.RC, address.Command);
        Assert.Equal(9, address.CommandIoa);
        Assert.False(Iec104Address.TryParse("M_ST:7;cmd=C_RD:9", out _, out var error));
        Assert.Contains("C_RC", error);
        Assert.Contains("Bool", ConfigurationValidator.Tag(T(1, "M_ST:7;cmd=C_RC:9", TagDataType.Int16, true), D(1)));
        Assert.Null(ConfigurationValidator.Tag(T(1, "M_ST:7;cmd=C_RC:9", TagDataType.Bool, true), D(1)));

        var (type, lower) = Iec104Driver.Encode(Iec104Command.RC, 0);
        var (_, higher) = Iec104Driver.Encode(Iec104Command.RC, 1);
        Assert.Equal(C_RC_NA, type);
        Assert.Equal(1, lower[0]);
        Assert.Equal(2, higher[0]);

        await using var rtu = new Iec104Simulator();
        var device = D(rtu.Port);
        await using var driver = new Iec104Driver();
        await driver.ConnectAsync(device);
        var step = T(1, "M_ST:7;cmd=C_RC:9", TagDataType.Bool, true);
        await driver.WriteAsync(device, step, 1);
        var commands = rtu.Received.Where(x => x.TypeId == C_RC_NA).ToArray();
        Assert.Equal(2, commands.Length);
        Assert.Equal(0x82, commands[0].Objects[0].Element[0]);
        Assert.Equal(0x02, commands[1].Objects[0].Element[0]);
        Assert.Equal(9, commands[1].Objects[0].Ioa);

        rtu.DropActTerm = true;
        var unknown = await Assert.ThrowsAsync<IOException>(() => driver.WriteAsync(device, step, 0));
        Assert.Contains("结果未知", unknown.Message);
    }

    [Fact]
    public async Task LargeBatchAtMaximumIoaRefreshesAfterLinkDropAndReconnect()
    {
        // 最大 24 位信息对象地址 16777215 可配置，16777216 越界。
        Assert.True(Iec104Address.TryParse("M_SP:16777215;cmd=C_SC:16777215", out var maxAddress, out var addrError), addrError);
        Assert.Equal(16_777_215, maxAddress.Ioa);
        Assert.Equal(16_777_215, maxAddress.CommandIoa);
        Assert.False(Iec104Address.TryParse("M_SP:16777216", out _, out var tooLarge));
        Assert.Contains("16777215", tooLarge);

        await using var rtu = new Iec104Simulator();
        const int batch = 260;
        const int maxIoa = 16_777_215;
        for (var i = 1; i <= batch; i++) rtu.Image.Add((M_SP_NA, i, [(byte)(i % 2)]));
        rtu.Image.Add((M_ME_NC, maxIoa, Iec104Simulator.Float(1.25f)));
        rtu.Image.Add((M_SP_NA, maxIoa, [0x01]));
        var ts = new DateTime(2026, 3, 4, 5, 6, 7, 890, DateTimeKind.Utc);
        var device = D(rtu.Port);
        await using var driver = new Iec104Driver();
        var beforeConnectMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await driver.ConnectAsync(device);

        var tags = new List<Tag>();
        for (var i = 1; i <= batch; i++) tags.Add(T(i, $"M_SP:{i}", TagDataType.Bool));
        tags.Add(T(9001, $"M_ME_NC:{maxIoa}", TagDataType.Float));
        tags.Add(T(9002, $"M_SP:{maxIoa}", TagDataType.Bool));
        var plan = new ReadPlan { Tags = tags };

        // 冷启动总召：260 个遥信 + 最大地址遥测/遥信全部进入缓存。
        var v = (await Eventually(() => driver.ReadAsync(device, plan), _ => driver.GeneralInterrogationComplete)).ToDictionary(x => x.TagId);
        Assert.All(Enumerable.Range(1, batch), i =>
        {
            Assert.Equal(i % 2, v[i].Value);
            Assert.Equal(TagQuality.Good, v[i].Quality);
            // 不带时标的 M_SP_NA 由采集层打本地接收时间，而不是留空。
            Assert.InRange(v[i].SourceTs!.Value, beforeConnectMs - 2000, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 2000);
        });
        Assert.Equal(1.25, v[9001].Value);
        Assert.Equal(TagQuality.Good, v[9001].Quality);
        Assert.Equal(1, v[9002].Value);

        // 最大 IOA 的带时标自发上送（CP56Time2a）+ SQ=1 顺序信息体一次刷新 50 个遥信。
        await rtu.Send(M_ME_TF, CotSpont, maxIoa, [.. Iec104Simulator.Float(7.5f)[..5], .. Iec104Codec.Cp56(ts)]);
        await rtu.SendSequence(M_SP_NA, CotSpont, 1, [.. Enumerable.Range(1, 50).Select(i => new byte[] { (byte)((i + 1) % 2) })]);
        v = (await Eventually(() => driver.ReadAsync(device, plan),
            x => x.Single(y => y.TagId == 9001).Value == 7.5 && x.Single(y => y.TagId == 1).Value == 0)).ToDictionary(x => x.TagId);
        Assert.Equal(new DateTimeOffset(ts).ToUnixTimeMilliseconds(), v[9001].SourceTs);
        Assert.All(Enumerable.Range(1, 50), i => Assert.Equal((i + 1) % 2, v[i].Value));

        // 最大 IOA 的遥控命令：SBO 选择/执行都带 16777215。
        await driver.WriteAsync(device, T(9003, $"M_SP:{maxIoa};cmd=C_SC:{maxIoa}", TagDataType.Bool, true), 1);
        var maxCommands = rtu.Received.Where(x => x.TypeId == C_SC_NA && x.Objects[0].Ioa == maxIoa).ToArray();
        Assert.Equal(2, maxCommands.Length);
        Assert.Equal(0x81, maxCommands[0].Objects[0].Element[0]);
        Assert.Equal(0x01, maxCommands[1].Objects[0].Element[0]);

        // 链路断开：驱动由接收循环判离线，断线期间读取直接报错。
        var interrogationsBefore = rtu.Received.Count(x => x.TypeId == C_IC_NA);
        rtu.Image.Clear();
        for (var i = 1; i <= batch; i++) rtu.Image.Add((M_SP_NA, i, [0x01]));
        rtu.Image.Add((M_ME_NC, maxIoa, Iec104Simulator.Float(9.5f)));
        rtu.Image.Add((M_SP_NA, maxIoa, [0x00]));
        rtu.Drop();
        Assert.False(await Eventually(() => Task.FromResult(driver.IsConnected), x => !x, 5000));
        await Assert.ThrowsAsync<IOException>(() => driver.ReadAsync(device, plan));

        // 重连：STARTDT 后重新总召，缓存整体刷新为新一代数值，最大 IOA 同样刷新。
        await driver.ConnectAsync(device);
        Assert.True(driver.IsConnected);
        v = (await Eventually(() => driver.ReadAsync(device, plan),
            x => driver.GeneralInterrogationComplete && x.Single(y => y.TagId == 9001).Value == 9.5)).ToDictionary(x => x.TagId);
        Assert.All(Enumerable.Range(1, batch), i => Assert.Equal(1, v[i].Value));
        Assert.Equal(9.5, v[9001].Value);
        Assert.Equal(TagQuality.Good, v[9001].Quality);
        Assert.Equal(0, v[9002].Value);
        Assert.True(rtu.Received.Count(x => x.TypeId == C_IC_NA) > interrogationsBefore);
    }
}
