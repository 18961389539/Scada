using Scada.Collector.Drivers;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Protocols;
using Scada.Protocols;

namespace Scada.Collector.Tests;

/// <summary>
/// P1-3 驱动 SDK 统一一致性测试。同一组用例从适配器入口覆盖正常连接、重连、
/// 连接/读取超时、写入失败、设备重启、地址/类型/字节序/质量码校验、批量/并发上限与取消令牌。
/// </summary>
public sealed class DriverSdkConformanceTests
{
    [Fact]
    public async Task NormalConnectReadWriteAndDisconnectReconnect()
    {
        var plugin = new ReferencePlugin();
        var adapter = Adapter(plugin);
        var device = Device();
        var tags = new[] { Tag(1, address: 10), Tag(2, address: 20) };
        var plan = BlockPlan(tags, startAddress: 10);

        await adapter.ConnectAsync(device);
        Assert.True(adapter.IsConnected);
        Assert.Equal(1, plugin.ConnectCalls);

        var values = await adapter.ReadAsync(device, plan);
        Assert.Equal(new[] { 1, 2 }, values.Select(x => x.TagId));
        Assert.All(values, x => Assert.Equal(TagQuality.Good, x.Quality));

        await adapter.WriteAsync(device, tags[0], 12.5);
        Assert.Equal(1, plugin.WriteCalls);
        Assert.Equal(12.5, Assert.Single(plugin.LastWriteRequests).Value);

        adapter.Disconnect();
        Assert.False(adapter.IsConnected);
        Assert.Equal(1, plugin.DisconnectCalls);

        await adapter.ConnectAsync(device);
        Assert.True(adapter.IsConnected);
        Assert.Equal(2, plugin.ConnectCalls);
        Assert.Equal(2, (await adapter.ReadAsync(device, plan)).Count);
        await adapter.DisposeAsync();
    }

    [Fact]
    public async Task ConnectTimeoutAndReadTimeoutAreStableCodesAndCancellationIsNotTimeout()
    {
        var connectPlugin = new ReferencePlugin { ConnectDelayMs = 500 };
        var connectAdapter = Adapter(connectPlugin, caps => caps with { ConnectTimeoutMs = 40 });
        var connectFailure = await Assert.ThrowsAsync<DriverSdkTimeoutException>(() => connectAdapter.ConnectAsync(Device()));
        Assert.Equal(DriverSdkErrorCodes.ConnectTimeout, connectFailure.Code);
        await connectAdapter.DisposeAsync();

        var readPlugin = new ReferencePlugin { ReadDelayMs = 500 };
        var readAdapter = Adapter(readPlugin, caps => caps with { ReadTimeoutMs = 40 });
        var device = Device();
        await readAdapter.ConnectAsync(device);
        var readFailure = await Assert.ThrowsAsync<DriverSdkTimeoutException>(() =>
            readAdapter.ReadAsync(device, new ReadPlan { DeviceId = 1, Tags = [Tag(1)] }));
        Assert.Equal(DriverSdkErrorCodes.ReadTimeout, readFailure.Code);
        await readAdapter.DisposeAsync();

        var writePlugin = new ReferencePlugin { WriteDelayMs = 500 };
        var writeAdapter = Adapter(writePlugin, caps => caps with { WriteTimeoutMs = 40 });
        await writeAdapter.ConnectAsync(device);
        var writeFailure = await Assert.ThrowsAsync<DriverSdkTimeoutException>(() =>
            writeAdapter.WriteAsync(device, Tag(1), 1));
        Assert.Equal(DriverSdkErrorCodes.WriteTimeout, writeFailure.Code);
        Assert.Equal(GatewayCommandOutcome.Unknown, CommandFailure.Read(writeFailure));
        await writeAdapter.DisposeAsync();

        var cancelledPlugin = new ReferencePlugin { ReadDelayMs = 500 };
        var cancelledAdapter = Adapter(cancelledPlugin, caps => caps with { ReadTimeoutMs = 500 });
        await cancelledAdapter.ConnectAsync(device);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            cancelledAdapter.ReadAsync(device, new ReadPlan { DeviceId = 1, Tags = [Tag(1)] }, cancellation.Token));
        Assert.Equal(0, cancelledPlugin.ReadCalls);
        await cancelledAdapter.DisposeAsync();

        var inFlightPlugin = new ReferencePlugin { ReadDelayMs = 5000 };
        var inFlightAdapter = Adapter(inFlightPlugin, caps => caps with { ReadTimeoutMs = 5000 });
        await inFlightAdapter.ConnectAsync(device);
        using var inFlightCancellation = new CancellationTokenSource();
        var inFlightRead = inFlightAdapter.ReadAsync(device,
            new ReadPlan { DeviceId = 1, Tags = [Tag(1)] }, inFlightCancellation.Token);
        await UntilAsync(() => inFlightPlugin.ReadCalls > 0);
        inFlightCancellation.Cancel();
        var inFlightCancelled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => inFlightRead);
        Assert.IsNotType<DriverSdkTimeoutException>(inFlightCancelled);
        await UntilAsync(() => inFlightPlugin.ReadCancelled);
        Assert.True(inFlightPlugin.ReadCancelled);
        await inFlightAdapter.DisposeAsync();
    }

    [Fact]
    public async Task DeviceTimeoutIsEnforcedAndCannotExceedCapabilityTimeout()
    {
        var readPlugin = new ReferencePlugin { ReadDelayMs = 500 };
        var readAdapter = Adapter(readPlugin, caps => caps with { ReadTimeoutMs = 5000 });
        var shortTimeoutDevice = Device();
        shortTimeoutDevice.TimeoutMs = 40;
        await readAdapter.ConnectAsync(shortTimeoutDevice);
        var readTimeout = await Assert.ThrowsAsync<DriverSdkTimeoutException>(() =>
            readAdapter.ReadAsync(shortTimeoutDevice, new ReadPlan { DeviceId = 1, Tags = [Tag(1)] }));
        Assert.Equal(DriverSdkErrorCodes.ReadTimeout, readTimeout.Code);
        await readAdapter.DisposeAsync();

        var writePlugin = new ReferencePlugin { WriteDelayMs = 500 };
        var writeAdapter = Adapter(writePlugin, caps => caps with { WriteTimeoutMs = 5000 });
        await writeAdapter.ConnectAsync(shortTimeoutDevice);
        var writeTimeout = await Assert.ThrowsAsync<DriverSdkTimeoutException>(() =>
            writeAdapter.WriteAsync(shortTimeoutDevice, Tag(1), 1));
        Assert.Equal(DriverSdkErrorCodes.WriteTimeout, writeTimeout.Code);
        Assert.Equal(GatewayCommandOutcome.Unknown, CommandFailure.Read(writeTimeout));
        await writeAdapter.DisposeAsync();

        var cappedPlugin = new ReferencePlugin { ReadDelayMs = 500 };
        var cappedAdapter = Adapter(cappedPlugin, caps => caps with { ReadTimeoutMs = 40 });
        await cappedAdapter.ConnectAsync(Device());
        var cappedTimeout = await Assert.ThrowsAsync<DriverSdkTimeoutException>(() =>
            cappedAdapter.ReadAsync(Device(), new ReadPlan { DeviceId = 1, Tags = [Tag(1)] }));
        Assert.Equal(DriverSdkErrorCodes.ReadTimeout, cappedTimeout.Code);
        await cappedAdapter.DisposeAsync();
    }

    [Fact]
    public async Task WriteFailureDeviceRestartAndInvalidAddressAreReportedWithoutBlindRetry()
    {
        var plugin = new ReferencePlugin { WriteFailure = true };
        var adapter = Adapter(plugin);
        var device = Device();
        await adapter.ConnectAsync(device);

        var writeFailure = await Assert.ThrowsAsync<DriverSdkException>(() => adapter.WriteAsync(device, Tag(1), 1));
        Assert.Equal(DriverSdkErrorCodes.WriteFailed, writeFailure.Code);
        Assert.Equal(GatewayCommandOutcome.Failed, CommandFailure.Read(writeFailure));

        var badAddress = await adapter.ReadAsync(device, new ReadPlan { DeviceId = 1, Tags = [Tag(2, address: 1001)] });
        var bad = Assert.Single(badAddress);
        Assert.Equal(TagQuality.Bad, bad.Quality);
        Assert.Contains(DriverSdkErrorCodes.AddressInvalid, bad.Error);
        Assert.Equal(0, plugin.ReadCalls);

        plugin.SimulateRestart = true;
        await Assert.ThrowsAsync<DriverSdkException>(() =>
            adapter.ReadAsync(device, new ReadPlan { DeviceId = 1, Tags = [Tag(1)] }));
        Assert.False(adapter.IsConnected);
        await adapter.ConnectAsync(device);
        Assert.Equal(2, plugin.ConnectCalls);
        var recovered = await adapter.ReadAsync(device, new ReadPlan { DeviceId = 1, Tags = [Tag(1)] });
        Assert.Equal(TagQuality.Good, Assert.Single(recovered).Quality);
        await adapter.DisposeAsync();
    }

    [Fact]
    public async Task DataTypeByteOrderAndQualityMappingAreValidatedAtTheBoundary()
    {
        var plugin = new ReferencePlugin { QualitySequence = [TagQuality.Good, TagQuality.Uncertain, TagQuality.Bad] };
        var adapter = Adapter(plugin, caps => caps with
        {
            SupportedDataTypes = [TagDataType.UInt16],
            SupportedByteOrders = [ByteOrder.ABCD]
        });
        var device = Device();
        await adapter.ConnectAsync(device);

        var badType = Assert.Single(await adapter.ReadAsync(device,
            new ReadPlan { DeviceId = 1, Tags = [Tag(1, type: TagDataType.Float)] }));
        Assert.Equal(TagQuality.Bad, badType.Quality);
        Assert.Contains(DriverSdkErrorCodes.DataTypeUnsupported, badType.Error);

        var badOrder = DriverDataMapper.ValidateReadRequest(
            new ReadRequest(1, 10, TagDataType.UInt16, (ByteOrder)99), Capabilities());
        Assert.Equal(DriverSdkErrorCodes.ByteOrderInvalid, badOrder?.Code);
        var invalidDevice = await Assert.ThrowsAsync<DriverSdkException>(() => Adapter(new ReferencePlugin()).ConnectAsync(
            Device((ByteOrder)99)));
        Assert.Equal(DriverSdkErrorCodes.ByteOrderInvalid, invalidDevice.Code);

        var plan = new ReadPlan { DeviceId = 1, Tags = [Tag(1)] };
        Assert.Equal(TagQuality.Good, (await adapter.ReadAsync(device, plan)).Single().Quality);
        Assert.Equal(TagQuality.Uncertain, (await adapter.ReadAsync(device, plan)).Single().Quality);
        Assert.Equal(TagQuality.Bad, (await adapter.ReadAsync(device, plan)).Single().Quality);
        await adapter.DisposeAsync();
    }

    [Fact]
    public async Task BatchLimitAndConcurrencyLimitAreEnforcedByTheAdapter()
    {
        var plugin = new ReferencePlugin { ReadDelayMs = 25 };
        var adapter = Adapter(plugin, caps => caps with
        {
            MaxBatchPoints = 2,
            MaxBatchSize = 2,
            MaxConcurrency = 2,
            ReadTimeoutMs = 500
        });
        var device = Device();
        await adapter.ConnectAsync(device);

        var tags = Enumerable.Range(1, 5).Select(i => Tag(i, address: i * 10)).ToArray();
        var values = await adapter.ReadAsync(device, new ReadPlan { DeviceId = 1, Tags = tags });
        Assert.Equal(5, values.Count);
        Assert.All(plugin.ReadBatchSizes, size => Assert.InRange(size, 1, 2));
        Assert.Equal(3, plugin.ReadBatchSizes.Count);

        plugin.ReadBatchSizes.Clear();
        plugin.MaxActiveReads = 0;
        await Task.WhenAll(Enumerable.Range(1, 4).Select(i =>
            adapter.ReadAsync(device, new ReadPlan { DeviceId = 1, Tags = [Tag(i)] })));
        Assert.InRange(plugin.MaxActiveReads, 1, 2);
        await adapter.DisposeAsync();
    }

    [Fact]
    public void EveryBuiltInProtocolDeclaresValidSdkRuntimeConstraints()
    {
        foreach (var protocol in Enum.GetValues<ProtocolType>())
        {
            var capabilities = DriverCapabilityCatalog.For(protocol);
            Assert.Empty(DriverCapabilityCatalog.Validate(capabilities));
            Assert.NotEmpty(capabilities.SupportedDataTypes);
            Assert.NotEmpty(capabilities.SupportedByteOrders);
            Assert.InRange(capabilities.MaxConcurrency, 1, DriverSdkContract.MaxConcurrencyLimit);
            Assert.InRange(capabilities.MaxBatchSize, 1, DriverSdkContract.MaxBatchSizeLimit);
            Assert.InRange(capabilities.ConnectTimeoutMs, 1, DriverSdkContract.MaxTimeoutMs);
            Assert.InRange(capabilities.ReadTimeoutMs, 1, DriverSdkContract.MaxTimeoutMs);
            Assert.InRange(capabilities.WriteTimeoutMs, 1, DriverSdkContract.MaxTimeoutMs);
            Assert.NotNull(capabilities.Reconnect);
        }
    }

    private static DriverCapabilities Capabilities() => new()
    {
        MaxAddressRange = 1000,
        MaxBatchPoints = 2,
        MaxBatchSize = 2,
        MaxConcurrency = 2,
        ConnectTimeoutMs = 200,
        ReadTimeoutMs = 200,
        WriteTimeoutMs = 200,
        SupportsText = true,
        SupportedDataTypes = [TagDataType.Bool, TagDataType.Int16, TagDataType.UInt16, TagDataType.Int32, TagDataType.UInt32, TagDataType.Float, TagDataType.Double, TagDataType.String],
        SupportedByteOrders = DriverCapabilities.DefaultByteOrders
    };

    private static ScadaDriverPluginAdapter Adapter(ReferencePlugin plugin,
        Func<DriverCapabilities, DriverCapabilities>? configure = null) =>
        new(new ConfiguredPlugin(plugin) { Capabilities = configure?.Invoke(plugin.Capabilities) ?? plugin.Capabilities },
            new DriverHostContext(new DummyCredentials(), new NullDriverLogger()));

    private static Device Device(ByteOrder byteOrder = ByteOrder.ABCD) => new()
    {
        Id = 1, Name = "conformance", Protocol = ProtocolType.Iec61850, Host = "127.0.0.1", Port = 102,
        TimeoutMs = 500, ByteOrder = byteOrder
    };

    private static Tag Tag(int id, int address = 0, TagDataType type = TagDataType.UInt16) => new()
    {
        Id = id, Name = $"T{id}", Address = address == 0 ? id * 10 : address, DataType = type,
        Area = TagArea.HoldingRegister, TextLength = 16
    };

    private static ReadPlan BlockPlan(Tag[] tags, int startAddress) => new()
    {
        DeviceId = 1,
        Tags = tags,
        Blocks =
        [
            new ReadBlock
            {
                Area = TagArea.HoldingRegister,
                StartAddress = startAddress,
                Length = tags.Max(x => x.Address) - startAddress + 10,
                Tags = tags.Select(x => new TagReadItem(x.Id, x.Address - startAddress, x.DataType, ByteOrder.ABCD)).ToArray()
            }
        ]
    };

    private static async Task UntilAsync(Func<bool> condition, int seconds = 5)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        while (!condition()) await Task.Delay(10, timeout.Token);
    }

    private sealed class ConfiguredPlugin(ReferencePlugin inner) : IScadaDriverPlugin
    {
        public string PluginId => inner.PluginId;
        public string Version => inner.Version;
        public string Protocol => inner.Protocol;
        public DriverCapabilities Capabilities { get; init; } = inner.Capabilities;
        public Task<DriverConnection> ConnectAsync(DriverConnectionOptions options, CancellationToken cancellationToken) =>
            inner.ConnectAsync(options, cancellationToken);
        public Task<ReadResult> ReadAsync(IReadOnlyList<ReadRequest> requests, CancellationToken cancellationToken) =>
            inner.ReadAsync(requests, cancellationToken);
        public Task<WriteResult> WriteAsync(IReadOnlyList<WriteRequest> requests, CancellationToken cancellationToken) =>
            inner.WriteAsync(requests, cancellationToken);
    }

    private sealed class ReferencePlugin : IScadaDriverPlugin
    {
        private readonly object _qualityLock = new();
        private readonly Queue<TagQuality> _qualities = new();
        private int _connectCalls, _readCalls, _writeCalls, _disconnectCalls, _activeReads, _maxActiveReads, _readCancelled;

        public string PluginId => "reference.sdk";
        public string Version => "1.2.3";
        public string Protocol => "Iec61850";
        public DriverCapabilities Capabilities { get; set; } = Capabilities();
        public DriverConnection? CurrentConnection { get; private set; }
        public int ConnectCalls => Volatile.Read(ref _connectCalls);
        public int ReadCalls => Volatile.Read(ref _readCalls);
        public int WriteCalls => Volatile.Read(ref _writeCalls);
        public int DisconnectCalls => Volatile.Read(ref _disconnectCalls);
        public bool ReadCancelled => Volatile.Read(ref _readCancelled) != 0;
        public int MaxActiveReads { get => Volatile.Read(ref _maxActiveReads); set => Volatile.Write(ref _maxActiveReads, value); }
        public int ConnectDelayMs { get; set; }
        public int ReadDelayMs { get; set; }
        public int WriteDelayMs { get; set; }
        public bool WriteFailure { get; set; }
        public bool SimulateRestart { get; set; }
        public List<int> ReadBatchSizes { get; } = [];
        public List<WriteRequest> LastWriteRequests { get; } = [];

        public IEnumerable<TagQuality> QualitySequence
        {
            set
            {
                lock (_qualityLock)
                {
                    _qualities.Clear();
                    foreach (var quality in value) _qualities.Enqueue(quality);
                }
            }
        }

        public async Task<DriverConnection> ConnectAsync(DriverConnectionOptions options, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _connectCalls);
            if (ConnectDelayMs > 0) await Task.Delay(ConnectDelayMs, cancellationToken);
            CurrentConnection = new DriverConnection("reference-connection", onClose: _ =>
            {
                Interlocked.Increment(ref _disconnectCalls);
                CurrentConnection?.MarkDisconnected();
                return Task.CompletedTask;
            });
            return CurrentConnection;
        }

        public async Task<ReadResult> ReadAsync(IReadOnlyList<ReadRequest> requests, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _readCalls);
            var active = Interlocked.Increment(ref _activeReads);
            while (true)
            {
                var current = Volatile.Read(ref _maxActiveReads);
                if (active <= current || Interlocked.CompareExchange(ref _maxActiveReads, active, current) == current) break;
            }
            try
            {
                lock (ReadBatchSizes) ReadBatchSizes.Add(requests.Count);
                try
                {
                    if (ReadDelayMs > 0) await Task.Delay(ReadDelayMs, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    Interlocked.Exchange(ref _readCancelled, 1);
                    throw;
                }
                if (SimulateRestart)
                {
                    SimulateRestart = false;
                    CurrentConnection?.MarkDisconnected("device restarted");
                    throw new DriverSdkException(DriverSdkErrorCodes.DeviceRestarted, "设备重启", retryable: true);
                }
                var values = requests.Select(request =>
                {
                    TagQuality quality;
                    lock (_qualityLock) quality = _qualities.Count > 0 ? _qualities.Dequeue() : TagQuality.Good;
                    return new DriverReadValue(request.TagId, request.TagId + 0.5, quality,
                        request.DataType == TagDataType.String ? "text" : null, RequestId: request.RequestId);
                }).ToArray();
                return ReadResult.Ok(values);
            }
            finally
            {
                Interlocked.Decrement(ref _activeReads);
            }
        }

        public async Task<WriteResult> WriteAsync(IReadOnlyList<WriteRequest> requests, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _writeCalls);
            LastWriteRequests.Clear();
            LastWriteRequests.AddRange(requests);
            if (WriteDelayMs > 0) await Task.Delay(WriteDelayMs, cancellationToken);
            if (WriteFailure)
                return WriteResult.Failed(DriverSdkErrorCodes.WriteFailed, "驱动模拟写入失败");
            return WriteResult.Ok(requests.Select(request =>
                new DriverWriteValue(request.TagId, true, "ok", request.Value, RequestId: request.RequestId)).ToArray());
        }
    }

    private sealed class DummyCredentials : IDeviceCredentials
    {
        public string Protect(string password) => password;
        public string Unprotect(string protectedPassword) => protectedPassword;
    }

    private sealed class NullDriverLogger : IDriverLogger
    {
        public void Debug(string message) { }
        public void Info(string message) { }
        public void Warn(string message, Exception? exception = null) { }
        public void Error(string message, Exception? exception = null) { }
    }
}
