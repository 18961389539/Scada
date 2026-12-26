using Scada.Tests;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Opc.Ua;
using Opc.Ua.Client;
using Scada.Collector.Opc;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using ProtocolType = Scada.Core.Enums.ProtocolType;

namespace Scada.Collector.Tests;

public class OpcUaIntegrationTests
{
    [Fact]
    public async Task RealOpcServerSupportsNumericAndBitReadsWritesAndPerNodeBadQuality()
    {
        var root = Path.Combine(Path.GetTempPath(), "scada-opc-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        TempCleanup.Track(root);
        using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); var port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop();
        var endpoint = $"opc.tcp://localhost:{port}/scada-test";
        string realAddress = "", runAddress = "";
        var builder = Host.CreateApplicationBuilder(); builder.Logging.ClearProviders(); builder.Logging.AddConsole().SetMinimumLevel(LogLevel.Warning);
        builder.Services.AddOpcUa().AddServer(options =>
        {
            options.ApplicationName = "ScadaTestServer"; options.ApplicationUri = "urn:localhost:scada:test"; options.ProductUri = "urn:scada:test";
            options.EndpointUrls.Add(endpoint); options.PkiRoot = Path.Combine(root, "server"); options.IncludeUnsecurePolicyNone = true;
        }).AddNodeManager("urn:scada:test:variables", nodes =>
        {
            var folder = nodes.AddFolder("Scada");
            var real = nodes.AddVariable<float>("Real", folder.Node.NodeId); real.Node.Value = 12.5f;
            realAddress = NodeId.ToExpandedNodeId(real.Node.NodeId, nodes.Context.NamespaceUris).ToString();
            real.Node.AccessLevel = AccessLevels.CurrentReadOrWrite; real.Node.UserAccessLevel = AccessLevels.CurrentReadOrWrite;
            var bit = nodes.AddVariable<bool>("Run", folder.Node.NodeId); bit.Node.Value = false;
            runAddress = NodeId.ToExpandedNodeId(bit.Node.NodeId, nodes.Context.NamespaceUris).ToString();
            bit.Node.AccessLevel = AccessLevels.CurrentReadOrWrite; bit.Node.UserAccessLevel = AccessLevels.CurrentReadOrWrite;
        });
        var server = builder.Build(); await using var serverLifetime = (IAsyncDisposable)server;
        var services = new ServiceCollection().AddLogging();
        services.AddOpcUa().AddClient(options => { options.ApplicationName = "ScadaTestClient"; options.ApplicationUri = "urn:localhost:scada:test-client"; options.ProductUri = "urn:scada:test-client"; options.PkiRoot = Path.Combine(root, "client"); options.AutoAcceptUntrustedCertificates = false; });
        services.AddSingleton<IDeviceCredentials, Credentials>(); services.AddSingleton<OpcUaRuntime>();
        await using var provider = services.BuildServiceProvider();
        try
        {
            await server.StartAsync();
            var device = new Device { Id = 1, Name = "opc-test", Protocol = ProtocolType.OpcUa, OpcEndpointUrl = endpoint,
                OpcSecurityMode = OpcSecurityMode.None, OpcSecurityPolicy = OpcSecurityPolicy.None, TimeoutMs = 15000 };
            await using var driver = new OpcUaDriver(provider.GetRequiredService<OpcUaRuntime>());
            using var ready = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            // 服务端 StartAsync 返回时监听端口可能尚未绑定（连接被拒）或仍在初始化（BadServerHalted），在 20 秒内重试。
            while (true)
            {
                try { await driver.ConnectAsync(device, ready.Token); break; }
                catch (ServiceResultException ex) when (ex.StatusCode == StatusCodes.BadServerHalted || ex.InnerResult?.StatusCode == StatusCodes.BadNotConnected || ex.InnerException is System.Net.Sockets.SocketException) { await Task.Delay(100, ready.Token); }
            }
            var real = new Tag { Id = 1, DeviceId = 1, Name = "Real", Area = TagArea.OpcNode, NodeId = realAddress, DataType = TagDataType.Float, Writable = true };
            var run = new Tag { Id = 2, DeviceId = 1, Name = "Run", Area = TagArea.OpcNode, NodeId = runAddress, DataType = TagDataType.Bool, Writable = true };
            var unknown = real.Clone(); unknown.Id = 3; unknown.NodeId = "nsu=urn:scada:test:variables;s=missing";
            var plan = new ReadPlanBuilder().Build(device, [real, run, unknown]);
            var values = await driver.ReadAsync(device, plan);
            Assert.True(values[0].Quality == TagQuality.Good, values[0].Error); Assert.Equal(12.5, values[0].Value);
            Assert.Equal(TagQuality.Good, values[1].Quality); Assert.Equal(0, values[1].Value);
            Assert.Equal(TagQuality.Bad, values[2].Quality); Assert.True(driver.IsConnected);
            await driver.WriteAsync(device, real, 25.25); await driver.WriteAsync(device, run, 1);
            values = await driver.ReadAsync(device, plan); Assert.Equal(25.25, values[0].Value); Assert.Equal(1, values[1].Value);
            var runtime = provider.GetRequiredService<OpcUaRuntime>();
            await using var catalog = new OpcCatalogSession(runtime, await runtime.ConnectAsync(device, default));
            var objects = await catalog.BrowseAsync("i=85", 100, default, default);
            var folder = Assert.Single(objects.Nodes, x => x.DisplayName == "Scada");
            var page = await catalog.BrowseAsync(folder.NodeId, 1, default, default);
            Assert.Single(page.Nodes); Assert.False(page.Continuation.IsEmpty);
            var next = await catalog.BrowseAsync(folder.NodeId, 1, page.Continuation, default);
            Assert.Single(next.Nodes); Assert.NotEqual(page.Nodes[0].NodeId, next.Nodes[0].NodeId);
            Assert.All(page.Nodes.Concat(next.Nodes), x => Assert.True(x.Readable && x.Writable && x.DataType is not null, x.Error));
        }
        finally { await server.StopAsync(); }
    }
    [Fact]
    public async Task RealOpcServerSupportsLargeBatchAndRecoversAfterServerRestart()
    {
        var root = Path.Combine(Path.GetTempPath(), "scada-opc-restart-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        TempCleanup.Track(root);
        using var probe = new TcpListener(IPAddress.Loopback, 0); probe.Start(); var port = ((IPEndPoint)probe.LocalEndpoint).Port; probe.Stop();
        var endpoint = $"opc.tcp://localhost:{port}/scada-test";
        const int batch = 150;

        IHost CreateServer(int generation, List<string> registers, Action<string, string> onRealRun)
        {
            var builder = Host.CreateApplicationBuilder();
            builder.Logging.ClearProviders();
            builder.Logging.AddConsole().SetMinimumLevel(LogLevel.Error);
            builder.Services.AddOpcUa().AddServer(options =>
            {
                options.ApplicationName = "ScadaTestServer"; options.ApplicationUri = "urn:localhost:scada:test"; options.ProductUri = "urn:scada:test";
                options.EndpointUrls.Add(endpoint); options.PkiRoot = Path.Combine(root, "server"); options.IncludeUnsecurePolicyNone = true;
            }).AddNodeManager("urn:scada:test:variables", nodes =>
            {
                var folder = nodes.AddFolder("Scada");
                for (var i = 0; i < batch; i++)
                {
                    var reg = nodes.AddVariable<ushort>($"Reg{i}", folder.Node.NodeId);
                    reg.Node.Value = (ushort)(i + (generation - 1) * 1000);
                    registers.Add(NodeId.ToExpandedNodeId(reg.Node.NodeId, nodes.Context.NamespaceUris).ToString());
                }
                var real = nodes.AddVariable<float>("Real", folder.Node.NodeId);
                real.Node.Value = generation == 1 ? 12.5f : 20.5f;
                real.Node.AccessLevel = AccessLevels.CurrentReadOrWrite; real.Node.UserAccessLevel = AccessLevels.CurrentReadOrWrite;
                var run = nodes.AddVariable<bool>("Run", folder.Node.NodeId);
                run.Node.Value = generation == 2;
                run.Node.AccessLevel = AccessLevels.CurrentReadOrWrite; run.Node.UserAccessLevel = AccessLevels.CurrentReadOrWrite;
                onRealRun(
                    NodeId.ToExpandedNodeId(real.Node.NodeId, nodes.Context.NamespaceUris).ToString(),
                    NodeId.ToExpandedNodeId(run.Node.NodeId, nodes.Context.NamespaceUris).ToString());
            });
            return builder.Build();
        }

        static async Task ConnectWithRetryAsync(OpcUaDriver driver, Device device, CancellationToken ct)
        {
            while (true)
            {
                try { await driver.ConnectAsync(device, ct); return; }
                catch (Exception ex) when (ex is ServiceResultException or SocketException or TimeoutException or IOException) { await Task.Delay(150, ct); }
            }
        }

        static async Task StopAndDisposeAsync(IHost host)
        {
            try { await host.StopAsync(); } catch { }
            await ((IAsyncDisposable)host).DisposeAsync();
        }

        var services = new ServiceCollection().AddLogging();
        services.AddOpcUa().AddClient(options =>
        {
            options.ApplicationName = "ScadaTestClient"; options.ApplicationUri = "urn:localhost:scada:test-client"; options.ProductUri = "urn:scada:test-client";
            options.PkiRoot = Path.Combine(root, "client"); options.AutoAcceptUntrustedCertificates = false;
        });
        services.AddSingleton<IDeviceCredentials, Credentials>(); services.AddSingleton<OpcUaRuntime>();
        await using var provider = services.BuildServiceProvider();
        var device = new Device
        {
            Id = 1, Name = "opc-restart", Protocol = ProtocolType.OpcUa, OpcEndpointUrl = endpoint,
            OpcSecurityMode = OpcSecurityMode.None, OpcSecurityPolicy = OpcSecurityPolicy.None, TimeoutMs = 8000
        };
        await using var driver = new OpcUaDriver(provider.GetRequiredService<OpcUaRuntime>());
        using var ready = new CancellationTokenSource(TimeSpan.FromSeconds(40));

        var regs1 = new List<string>(); string real1 = "", run1 = "";
        var server1 = CreateServer(1, regs1, (real, run) => { real1 = real; run1 = run; });
        await server1.StartAsync();
        try
        {
            await ConnectWithRetryAsync(driver, device, ready.Token);
            Assert.True(driver.IsConnected);
            Assert.Equal(batch, regs1.Count);

            var regTags = Enumerable.Range(0, batch).Select(i => new Tag
            {
                Id = 100 + i, DeviceId = 1, Name = $"Reg{i}", Area = TagArea.OpcNode, NodeId = regs1[i], DataType = TagDataType.UInt16
            }).ToList();
            var real = new Tag { Id = 1, DeviceId = 1, Name = "Real", Area = TagArea.OpcNode, NodeId = real1, DataType = TagDataType.Float, Writable = true };
            var run = new Tag { Id = 2, DeviceId = 1, Name = "Run", Area = TagArea.OpcNode, NodeId = run1, DataType = TagDataType.Bool, Writable = true };
            var unknown = real.Clone(); unknown.Id = 3; unknown.Writable = false; unknown.NodeId = "nsu=urn:scada:test:variables;s=missing";
            var tags = new List<Tag> { real, run, unknown };
            tags.AddRange(regTags);
            var plan = new ReadPlanBuilder().Build(device, tags);
            var readStartedMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            // 153 个节点：超过单次 100 节点分块上限，验证分块读取不丢点且每点值/质量/源时标正确。
            var values = (await driver.ReadAsync(device, plan)).ToDictionary(x => x.TagId);
            Assert.Equal(12.5, values[1].Value);
            Assert.Equal(0, values[2].Value);
            Assert.Equal(TagQuality.Bad, values[3].Quality);
            for (var i = 0; i < batch; i++)
            {
                var value = values[100 + i];
                Assert.True(value.Quality == TagQuality.Good, $"Reg{i}: {value.Error}");
                Assert.Equal(i, value.Value);
                Assert.NotNull(value.SourceTs);
                Assert.InRange(value.SourceTs!.Value, readStartedMs - 60_000, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 60_000);
            }
            Assert.True(driver.IsConnected);

            // 读写正常，写入后立即读回新值。
            await driver.WriteAsync(device, real, 25.25);
            await driver.WriteAsync(device, run, 1);
            values = (await driver.ReadAsync(device, plan)).ToDictionary(x => x.TagId);
            Assert.Equal(25.25, values[1].Value);
            Assert.Equal(1, values[2].Value);
        }
        finally
        {
            await StopAndDisposeAsync(server1);
        }

        // 服务端停机：在途/下一次读取失败，驱动标记断开（不保留假在线状态）。
        var drop = await Assert.ThrowsAnyAsync<Exception>(() => driver.ReadAsync(device, plan: new ReadPlanBuilder().Build(device, [new Tag
        {
            Id = 1, DeviceId = 1, Name = "Real", Area = TagArea.OpcNode, NodeId = real1, DataType = TagDataType.Float, Writable = true
        }])));
        Assert.False(driver.IsConnected);
        Assert.False(string.IsNullOrWhiteSpace(drop.Message));

        // 同一端点重启新的真实 OPC UA 服务端（新进程等价物：新 Host + 同一证书目录）。
        var regs2 = new List<string>(); string real2 = "", run2 = "";
        var server2 = CreateServer(2, regs2, (real, run) => { real2 = real; run2 = run; });
        await server2.StartAsync();
        try
        {
            await ConnectWithRetryAsync(driver, device, ready.Token);
            Assert.True(driver.IsConnected);
            var real = new Tag { Id = 1, DeviceId = 1, Name = "Real", Area = TagArea.OpcNode, NodeId = real2, DataType = TagDataType.Float, Writable = true };
            var run = new Tag { Id = 2, DeviceId = 1, Name = "Run", Area = TagArea.OpcNode, NodeId = run2, DataType = TagDataType.Bool, Writable = true };
            var unknown = real.Clone(); unknown.Id = 3; unknown.Writable = false; unknown.NodeId = "nsu=urn:scada:test:variables;s=missing";
            var tags = new List<Tag> { real, run, unknown };
            for (var i = 0; i < batch; i++) tags.Add(new Tag
            {
                Id = 100 + i, DeviceId = 1, Name = $"Reg{i}", Area = TagArea.OpcNode, NodeId = regs2[i], DataType = TagDataType.UInt16
            });
            var plan = new ReadPlanBuilder().Build(device, tags);
            var values = (await driver.ReadAsync(device, plan)).ToDictionary(x => x.TagId);
            Assert.Equal(20.5, values[1].Value);
            Assert.Equal(1, values[2].Value);
            Assert.Equal(TagQuality.Bad, values[3].Quality);
            for (var i = 0; i < batch; i++)
            {
                var value = values[100 + i];
                Assert.True(value.Quality == TagQuality.Good, $"重启后 Reg{i}: {value.Error}");
                Assert.Equal(i + 1000, value.Value);
                Assert.NotNull(value.SourceTs);
            }
            Assert.True(driver.IsConnected);
            // 重启后写入同样恢复。
            await driver.WriteAsync(device, real, 33.5);
            Assert.Equal(33.5, (await driver.ReadAsync(device, plan)).Single(x => x.TagId == 1).Value);
        }
        finally
        {
            await StopAndDisposeAsync(server2);
        }
    }

    private sealed class Credentials : IDeviceCredentials
    { public string Protect(string password) => password; public string Unprotect(string protectedPassword) => protectedPassword; }
}
