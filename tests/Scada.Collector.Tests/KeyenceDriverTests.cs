using System.Net;
using System.Net.Sockets;
using System.Text;
using Scada.Collector.Keyence;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Protocols;

namespace Scada.Collector.Tests;

public class KeyenceDriverTests
{
    [Fact]
    public async Task ReadsConsecutiveWordsInOneRdsAndKeepsADeviceErrorOnThatPoint()
    {
        var plc = new HostLinkPlc();
        plc.Set("DM", 100, "U", "12");
        plc.Set("DM", 101, "U", "34");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var (port, serving) = Listen(plc, cts.Token);
        await using var driver = new KeyenceDriver();
        var device = Device(port);
        await driver.ConnectAsync(device, cts.Token);
        var values = await driver.ReadAsync(device, Plan(
            Tag(1, "DM100", TagDataType.UInt16),
            Tag(2, "DM101", TagDataType.UInt16),
            Tag(3, "DM9000000", TagDataType.UInt16)), cts.Token);

        Assert.Contains("RDS DM100.U 2", plc.Commands);
        Assert.Equal(12, values.Single(x => x.TagId == 1).Value);
        Assert.Equal(34, values.Single(x => x.TagId == 2).Value);
        var failed = values.Single(x => x.TagId == 3);
        Assert.Equal(TagQuality.Bad, failed.Quality);
        Assert.Contains("E0", failed.Error);
        Assert.True(driver.IsConnected);
        cts.Cancel();
        await serving;
    }

    [Fact]
    public async Task WritesAWordBitWithoutClearingTheOtherBits()
    {
        var plc = new HostLinkPlc();
        plc.Set("DM", 100, "U", "1");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var (port, serving) = Listen(plc, cts.Token);
        await using var driver = new KeyenceDriver();
        var device = Device(port);
        await driver.ConnectAsync(device, cts.Token);
        await driver.WriteAsync(device, Tag(1, "DM100.1", TagDataType.Bool, writable: true), 1, cts.Token);

        Assert.Contains("RD DM100.U", plc.Commands);
        Assert.Contains("WR DM100.U 3", plc.Commands);
        Assert.Equal("3", plc.Get("DM", 100, "U"));
        cts.Cancel();
        await serving;
    }

    [Fact]
    public async Task DisconnectAndReconnectRecoverWhileDeviceErrorIsPointScoped()
    {
        var plc = new HostLinkPlc();
        plc.Set("DM", 100, "U", "7");
        await using var server = new HostLinkServer(plc);
        await using var driver = new KeyenceDriver();
        var device = Device(server.Port);
        await driver.ConnectAsync(device);
        var plan = Plan(Tag(1, "DM100", TagDataType.UInt16), Tag(2, "DM9000000", TagDataType.UInt16));

        // 正常 + 异常质量：设备错误码只让该测点变 Bad，链路与其它测点保持正常。
        var normal = await driver.ReadAsync(device, plan);
        Assert.Equal(7, normal.Single(x => x.TagId == 1).Value);
        Assert.Equal(TagQuality.Good, normal.Single(x => x.TagId == 1).Quality);
        Assert.Equal(TagQuality.Bad, normal.Single(x => x.TagId == 2).Quality);
        Assert.True(driver.IsConnected);

        // 断线：对端关闭连接后读取抛 IO 异常并标记未连接。
        server.DropClients();
        await Assert.ThrowsAsync<IOException>(() => driver.ReadAsync(device, plan));
        Assert.False(driver.IsConnected);
        Assert.False(string.IsNullOrWhiteSpace(driver.LastError));

        // 重连：重新 Connect 后恢复采集。
        await driver.ConnectAsync(device);
        var recovered = await driver.ReadAsync(device, plan);
        Assert.True(driver.IsConnected);
        Assert.Equal(7, recovered.Single(x => x.TagId == 1).Value);
        Assert.Equal(TagQuality.Bad, recovered.Single(x => x.TagId == 2).Quality);
    }

    private static Device Device(int port) => new()
    {
        Id = 1, Name = "kv", Protocol = Scada.Core.Enums.ProtocolType.Keyence, Host = "127.0.0.1", Port = port, TimeoutMs = 2000
    };

    private static Tag Tag(int id, string node, TagDataType type, bool writable = false) =>
        new() { Id = id, Area = TagArea.Address, NodeId = node, DataType = type, Writable = writable };

    private static ReadPlan Plan(params Tag[] tags) => new() { DeviceId = 1, Tags = tags };

    private static (int Port, Task Serving) Listen(HostLinkPlc plc, CancellationToken ct)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        return (port, ServeAsync(listener, plc, ct));
    }

    private static async Task ServeAsync(TcpListener listener, HostLinkPlc plc, CancellationToken ct)
    {
        try
        {
            using var client = await listener.AcceptTcpClientAsync(ct);
            using var stream = client.GetStream();
            var buffer = new byte[4096];
            var count = 0;
            while (!ct.IsCancellationRequested)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(count), ct);
                if (read == 0) return;
                count += read;
                while (true)
                {
                    var end = Array.IndexOf(buffer, (byte)'\r', 0, count);
                    if (end < 0) break;
                    var command = Encoding.ASCII.GetString(buffer, 0, end);
                    var reply = Encoding.ASCII.GetBytes(plc.Handle(command) + "\r");
                    await stream.WriteAsync(reply, ct);
                    var rest = count - (end + 1);
                    Buffer.BlockCopy(buffer, end + 1, buffer, 0, rest);
                    count = rest;
                }
            }
        }
        catch (OperationCanceledException) { }
        finally { listener.Stop(); }
    }

    private sealed class HostLinkServer : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _cts = new();
        private readonly HostLinkPlc _plc;
        private readonly List<TcpClient> _clients = new();

        public HostLinkServer(HostLinkPlc plc)
        {
            _plc = plc;
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(AcceptAsync);
        }

        public int Port { get; }

        public void DropClients()
        {
            lock (_clients)
            {
                foreach (var client in _clients) { try { client.Close(); } catch { } }
                _clients.Clear();
            }
        }

        private async Task AcceptAsync()
        {
            try
            {
                while (!_cts.IsCancellationRequested)
                {
                    var client = await _listener.AcceptTcpClientAsync(_cts.Token);
                    lock (_clients) _clients.Add(client);
                    _ = Task.Run(() => ServeAsync(client));
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
        }

        private async Task ServeAsync(TcpClient client)
        {
            try
            {
                using var _ = client;
                var stream = client.GetStream();
                var buffer = new byte[4096];
                var count = 0;
                while (!_cts.IsCancellationRequested)
                {
                    var read = await stream.ReadAsync(buffer.AsMemory(count), _cts.Token);
                    if (read == 0) return;
                    count += read;
                    while (true)
                    {
                        var end = Array.IndexOf(buffer, (byte)'\r', 0, count);
                        if (end < 0) break;
                        var command = Encoding.ASCII.GetString(buffer, 0, end);
                        var reply = Encoding.ASCII.GetBytes(_plc.Handle(command) + "\r");
                        await stream.WriteAsync(reply, _cts.Token);
                        var rest = count - (end + 1);
                        Buffer.BlockCopy(buffer, end + 1, buffer, 0, rest);
                        count = rest;
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
        }

        public ValueTask DisposeAsync()
        {
            _cts.Cancel();
            DropClients();
            _listener.Stop();
            _cts.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class HostLinkPlc
    {
        private readonly Dictionary<string, string> _cells = new(StringComparer.Ordinal);
        public List<string> Commands { get; } = new();

        public void Set(string device, int number, string format, string value) => _cells[Key(device, number, format)] = value;
        public string Get(string device, int number, string format) => _cells[Key(device, number, format)];

        public string Handle(string command)
        {
            Commands.Add(command);
            var parts = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || !TryOperand(parts[1], out var device, out var number, out var format, out var stride)) return "E1";
            if (number >= 9_000_000) return "E0";
            return parts[0] switch
            {
                "RD" => Cell(device, number, format),
                "RDS" => string.Join(' ', Enumerable.Range(0, int.Parse(parts[2])).Select(i => Cell(device, number + i * stride, format))),
                "WR" => Store(device, number, format, parts[2]),
                "WRS" => StoreMany(device, number, format, stride, parts),
                _ => "E1"
            };
        }

        private string StoreMany(string device, int number, string format, int stride, string[] parts)
        {
            var count = int.Parse(parts[2]);
            for (var i = 0; i < count; i++) _cells[Key(device, number + i * stride, format)] = parts[3 + i];
            return "OK";
        }

        private string Store(string device, int number, string format, string value)
        {
            _cells[Key(device, number, format)] = value;
            return "OK";
        }

        private string Cell(string device, int number, string format) =>
            _cells.TryGetValue(Key(device, number, format), out var value) ? value : "0";

        private static string Key(string device, int number, string format) => $"{device}:{number}:{format}";

        private static bool TryOperand(string operand, out string device, out int number, out string format, out int stride)
        {
            device = ""; number = 0; format = ""; stride = 1;
            var dot = operand.IndexOf('.');
            var head = dot < 0 ? operand : operand[..dot];
            format = dot < 0 ? "" : operand[(dot + 1)..];
            var split = head.TakeWhile(char.IsLetter).Count();
            if (split == 0 || split == head.Length) return false;
            device = head[..split];
            if (!int.TryParse(head[split..], out number)) return false;
            stride = format is "D" or "L" or "F" ? 2 : format == "DF" ? 4 : 1;
            return true;
        }
    }
}
