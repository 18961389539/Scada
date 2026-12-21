using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Acquisition;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data;
using Scada.Engine.Acquisition;

namespace Scada.Engine.Tests;

public sealed class DeviceAcquisitionPathTests
{
    private static Device Device(int id = 1, int? gateway = null, string host = "10.0.0.1", int port = 502, int? standbyGateway = null, string? standbyHost = "10.0.0.2", int? standbyPort = 502)
    {
        var device = new Device
        {
            Id = id, Name = "泵", GatewayId = gateway, Host = host, Port = port,
            FailoverHoldMs = 10_000, SwitchbackHoldMs = 30_000, Enabled = true
        };
        if (standbyGateway is not null || !string.IsNullOrWhiteSpace(standbyHost) || standbyPort is not null)
            device.AcquisitionPaths.Add(new DeviceAcquisitionPath
            {
                DeviceId = id, SortOrder = 1, Enabled = true,
                GatewayId = standbyGateway, Host = standbyHost, Port = standbyPort
            });
        return device;
    }

    [Fact]
    public void StandbyHostIsADistinctPathAndSimulationCannotUseIt()
    {
        var device = Device();
        Assert.True(DeviceAcquisitionRules.HasStandby(device));
        Assert.Null(DeviceAcquisitionRules.Validate(device));
        var standby = DeviceAcquisitionRules.StandbyOf(device);
        Assert.Equal("10.0.0.2", standby.Host);
        Assert.Equal(AcquisitionPathKind.Standby, standby.Kind);
        Assert.NotEqual(DeviceAcquisitionRules.PrimaryOf(device).Host, standby.Host);

        device.AcquisitionPaths[0].Host = device.Host; device.AcquisitionPaths[0].Port = device.Port;
        Assert.Equal("备路径不能与主路径相同", DeviceAcquisitionRules.Validate(device));

        var sim = Device(); sim.SimulationEnabled = true;
        Assert.Equal("仿真设备不能配置采集备路径", DeviceAcquisitionRules.Validate(sim));

        var incomplete = Device(standbyHost: null, standbyPort: null, standbyGateway: 2);
        Assert.Equal("备路径需要备用通道，或备用主机和端口", DeviceAcquisitionRules.Validate(incomplete));
        incomplete.AcquisitionPaths[0].Host = "10.0.0.8"; incomplete.AcquisitionPaths[0].Port = 502;
        Assert.Null(DeviceAcquisitionRules.Validate(incomplete));
        var applied = DeviceAcquisitionRules.Apply(incomplete, DeviceAcquisitionRules.StandbyOf(incomplete));
        Assert.Equal(2, applied.GatewayId);
        Assert.Equal("10.0.0.8", applied.Host);
        Assert.Equal(502, applied.Port);
        Assert.Equal("10.0.0.1", incomplete.Host);
    }

    [Fact]
    public void EvaluateSwitchesToStandbyAfterHoldAndBackAfterLongerHold()
    {
        var device = Device();
        var state = new DeviceAcquisitionState { DeviceId = 1, ActivePath = AcquisitionPathKind.Primary };
        Assert.Null(DeviceAcquisitionPathService.Evaluate(device, state, activeHealthy: true, primaryHealthy: true, now: 1_000));
        Assert.Null(DeviceAcquisitionPathService.Evaluate(device, state, activeHealthy: false, primaryHealthy: false, now: 2_000));
        Assert.Equal(2_000, state.ActiveUnhealthySince);
        Assert.Null(DeviceAcquisitionPathService.Evaluate(device, state, activeHealthy: false, primaryHealthy: false, now: 11_000));
        var failover = DeviceAcquisitionPathService.Evaluate(device, state, activeHealthy: false, primaryHealthy: false, now: 12_000);
        Assert.NotNull(failover);
        Assert.Equal(DeviceAcquisitionRules.LegacyStandbyPathId, failover!.Value.PathId);
        Assert.Contains("切到第 1 条备路径", failover.Value.Reason);

        state.ActivePath = AcquisitionPathKind.Standby;
        state.ActiveUnhealthySince = null;
        state.PrimaryHealthySince = null;
        Assert.Null(DeviceAcquisitionPathService.Evaluate(device, state, activeHealthy: true, primaryHealthy: true, now: 20_000));
        Assert.Equal(20_000, state.PrimaryHealthySince);
        Assert.Null(DeviceAcquisitionPathService.Evaluate(device, state, activeHealthy: true, primaryHealthy: true, now: 49_000));
        var back = DeviceAcquisitionPathService.Evaluate(device, state, activeHealthy: true, primaryHealthy: true, now: 50_000);
        Assert.NotNull(back);
        Assert.Equal(DeviceAcquisitionRules.PrimaryPathId, back!.Value.PathId);
        Assert.Contains("自动切回", back.Value.Reason);
    }
    [Fact]
    public void ManualLockSuppressesAutomaticSwitchbackUntilResumed()
    {
        var device = Device();
        var state = new DeviceAcquisitionState
        {
            DeviceId = 1, ActivePath = AcquisitionPathKind.Standby, ManualLock = true, PrimaryHealthySince = 20_000
        };
        Assert.Null(DeviceAcquisitionPathService.Evaluate(device, state, activeHealthy: true, primaryHealthy: true, now: 60_000));

        state.ManualLock = false;
        state.PrimaryHealthySince = null;
        Assert.Null(DeviceAcquisitionPathService.Evaluate(device, state, activeHealthy: true, primaryHealthy: true, now: 70_000));
        Assert.Equal(70_000, state.PrimaryHealthySince);
        Assert.Null(DeviceAcquisitionPathService.Evaluate(device, state, activeHealthy: true, primaryHealthy: true, now: 99_000));
        var back = DeviceAcquisitionPathService.Evaluate(device, state, activeHealthy: true, primaryHealthy: true, now: 100_000);
        Assert.NotNull(back);
        Assert.Equal(DeviceAcquisitionRules.PrimaryPathId, back!.Value.PathId);
    }

    [Fact]
    public void StandbyChannelEndpointIsAuthoritativeOnApply()
    {
        var device = new Device
        {
            Id = 1, Name = "总线", Protocol = ProtocolType.ModbusRtu,
            ChannelId = 1, SerialPort = "COM1", BaudRate = 9600, DataBits = 8, TimeoutMs = 3000,
            FailoverHoldMs = 10_000, SwitchbackHoldMs = 30_000, Enabled = true,
            AcquisitionPaths = [new DeviceAcquisitionPath { SortOrder = 1, Enabled = true, ChannelId = 2 }]
        };
        var before = DeviceAcquisitionRules.Apply(device, DeviceAcquisitionRules.StandbyOf(device));
        Assert.Equal("COM1", before.SerialPort);
        Assert.Equal(3000, before.TimeoutMs);

        var standby = new AcquisitionChannel
        {
            Id = 2, Name = "备总线", Protocol = ProtocolType.ModbusRtu,
            SerialPort = "COM8", BaudRate = 19200, DataBits = 8, TimeoutMs = 800
        };
        DeviceAcquisitionRules.StampStandbyFromChannel(device, standby);
        Assert.Null(DeviceAcquisitionRules.Validate(device));
        Assert.Equal("COM8", device.AcquisitionPaths[0].SerialPort);
        Assert.Equal(19200, device.AcquisitionPaths[0].BaudRate);
        Assert.Equal(800, device.AcquisitionPaths[0].TimeoutMs);

        var applied = DeviceAcquisitionRules.Apply(device, DeviceAcquisitionRules.StandbyOf(device));
        Assert.Equal(2, applied.ChannelId);
        Assert.Equal("COM8", applied.SerialPort);
        Assert.Equal(19200, applied.BaudRate);
        Assert.Equal(800, applied.TimeoutMs);
        Assert.Equal("COM1", device.SerialPort);
        Assert.Equal(3000, device.TimeoutMs);
    }

    [Fact]
    public async Task CurrentReloadsActivePathWhenRoleGenerationChanges()
    {
        using var connection = TestRuntime.Open();
        var factory = TestRuntime.Factory(connection);
        var role = new MutableRole();
        var device = Device();
        var snapshot = new PathSnapshot(device);
        await using (var runtime = await factory.CreateDbContextAsync())
        {
            runtime.DeviceAcquisitionStates.Add(new DeviceAcquisitionState
            {
                DeviceId = device.Id, ActivePath = AcquisitionPathKind.Primary, ChangedTs = 1
            });
            await runtime.SaveChangesAsync();
        }

        var service = new DeviceAcquisitionPathService(factory, snapshot, new EmptyCache(), NullLogger<DeviceAcquisitionPathService>.Instance, role);
        await service.LoadAsync(CancellationToken.None);
        Assert.Equal(AcquisitionPathKind.Primary, service.Current(device.Id));

        await using (var runtime = await factory.CreateDbContextAsync())
        {
            var state = await runtime.DeviceAcquisitionStates.SingleAsync();
            state.ActivePath = AcquisitionPathKind.Standby;
            await runtime.SaveChangesAsync();
        }

        Assert.Equal(AcquisitionPathKind.Primary, service.Current(device.Id));
        role.Bump();
        Assert.Equal(AcquisitionPathKind.Standby, service.Current(device.Id));
    }

    [Fact]
    public void RouteHealthUsesMajorityGoodSamples()
    {
        Assert.False(DeviceAcquisitionPathService.IsSampleHealthy(0, 0));
        Assert.False(DeviceAcquisitionPathService.IsSampleHealthy(4, 1));
        Assert.True(DeviceAcquisitionPathService.IsSampleHealthy(4, 2));
        Assert.True(DeviceAcquisitionPathService.IsSampleHealthy(1, 1));
    }


    [Fact]
    public void GatewayPrimaryCanUseALocalStandbyPath()
    {
        var device = Device(gateway: 1, standbyHost: "10.0.0.8", standbyPort: 502);
        Assert.Null(DeviceAcquisitionRules.Validate(device));
        var standby = DeviceAcquisitionRules.StandbyOf(device);
        Assert.True(standby.IsLocal);
        Assert.Null(standby.GatewayId);
        Assert.Equal("10.0.0.8", standby.Host);
        Assert.Equal(1, DeviceAcquisitionRules.PrimaryOf(device).GatewayId);
    }

    [Fact]
    public void UnstampedStandbyChannelIsFilledWithoutOverwritingExistingFields()
    {
        var device = new Device
        {
            Id = 1, Name = "总线", Protocol = ProtocolType.ModbusRtu,
            ChannelId = 1, SerialPort = "COM1", BaudRate = 9600, TimeoutMs = 3000,
            FailoverHoldMs = 10_000, SwitchbackHoldMs = 30_000, Enabled = true,
            AcquisitionPaths = [new DeviceAcquisitionPath { SortOrder = 1, Enabled = true, ChannelId = 2 }]
        };
        var standby = new AcquisitionChannel
        {
            Id = 2, Name = "备总线", Protocol = ProtocolType.ModbusRtu,
            SerialPort = "COM8", BaudRate = 19200, DataBits = 8, TimeoutMs = 800
        };
        var channels = new Dictionary<int, AcquisitionChannel> { [2] = standby };
        Assert.True(DeviceAcquisitionRules.NeedsStandbyChannelStamp(device, standby));
        Assert.True(DeviceAcquisitionRules.TryStampUnstampedStandby(device, channels));
        Assert.Equal("COM8", device.AcquisitionPaths[0].SerialPort);
        Assert.Equal(19200, device.AcquisitionPaths[0].BaudRate);
        Assert.Equal(800, device.AcquisitionPaths[0].TimeoutMs);
        Assert.False(DeviceAcquisitionRules.TryStampUnstampedStandby(device, channels));
        device.AcquisitionPaths[0].SerialPort = "COM9";
        Assert.False(DeviceAcquisitionRules.TryStampUnstampedStandby(device, channels));
        Assert.Equal("COM9", device.AcquisitionPaths[0].SerialPort);
    }

    [Fact]
    public void EvaluateDoesNotAutoSwitchOntoALocalPathWhenLocalCollectionIsDisabled()
    {
        var device = Device(gateway: 2, standbyGateway: null, standbyHost: "10.0.0.2", standbyPort: 502);
        Assert.True(DeviceAcquisitionRules.StandbyOf(device).IsLocal);
        var state = new DeviceAcquisitionState { DeviceId = 1, ActivePath = AcquisitionPathKind.Primary, ActiveUnhealthySince = 1_000 };
        Assert.NotNull(DeviceAcquisitionPathService.Evaluate(device, state, false, false, 12_000, localCollectionEnabled: true));
        Assert.Null(DeviceAcquisitionPathService.Evaluate(device, state, false, false, 12_000, localCollectionEnabled: false));
    }

    [Fact]
    public void EvaluateFailsOverAlongOrderedStandbyPaths()
    {
        var device = new Device
        {
            Name = "multi", Host = "10.0.0.1", Port = 502, FailoverHoldMs = 10_000, SwitchbackHoldMs = 30_000,
            AcquisitionPaths =
            [
                new DeviceAcquisitionPath { Id = 11, SortOrder = 1, Enabled = true, Host = "10.0.0.2", Port = 502 },
                new DeviceAcquisitionPath { Id = 12, SortOrder = 2, Enabled = true, Host = "10.0.0.3", Port = 502 }
            ]
        };
        var state = new DeviceAcquisitionState { DeviceId = 1, ActivePath = AcquisitionPathKind.Primary, ActivePathId = 0 };
        Assert.Null(DeviceAcquisitionPathService.Evaluate(device, state, activeHealthy: false, primaryHealthy: false, now: 1_000));
        var first = DeviceAcquisitionPathService.Evaluate(device, state, activeHealthy: false, primaryHealthy: false, now: 11_000);
        Assert.Equal(11, first!.Value.PathId);
        state.ActivePath = AcquisitionPathKind.Standby;
        state.ActivePathId = 11;
        state.ActiveUnhealthySince = 12_000;
        var second = DeviceAcquisitionPathService.Evaluate(device, state, activeHealthy: false, primaryHealthy: false, now: 22_000);
        Assert.Equal(12, second!.Value.PathId);
        state.ActivePathId = 12;
        state.ActiveUnhealthySince = null;
        Assert.Null(DeviceAcquisitionPathService.Evaluate(device, state, activeHealthy: true, primaryHealthy: true, now: 23_000));
        var back = DeviceAcquisitionPathService.Evaluate(device, state, activeHealthy: true, primaryHealthy: true, now: 53_000);
        Assert.Equal(DeviceAcquisitionRules.PrimaryPathId, back!.Value.PathId);
    }

    [Fact]
    public void SharedBusDevicesMustUseTheSameStandbyRoute()
    {
        Device Bus(int id, int? standbyChannel) => new()
        {
            Id = id, Name = $"bus-{id}", Protocol = ProtocolType.ModbusRtu, Enabled = true,
            ChannelId = 7, SerialPort = "COM1",
            FailoverHoldMs = 10_000, SwitchbackHoldMs = 30_000,
            AcquisitionPaths = standbyChannel is null ? [] : [new DeviceAcquisitionPath { SortOrder = 1, Enabled = true, ChannelId = standbyChannel, SerialPort = "COM8" }]
        };
        var left = Bus(1, 8);
        var right = Bus(2, 8);
        Assert.True(DeviceAcquisitionRules.SharesBusWith(left, right));
        Assert.Null(DeviceAcquisitionRules.ValidateSharedBusStandby(left, [right]));
        right.AcquisitionPaths[0].ChannelId = 9;
        right.AcquisitionPaths[0].SerialPort = "COM9";
        Assert.Equal(DeviceAcquisitionRules.SharedBusStandbyMismatch, DeviceAcquisitionRules.ValidateSharedBusStandby(left, [right]));
    }

    [Fact]
    public async Task ManualSwitchMovesSharedChannelPeersTogether()
    {
        using var connection = TestRuntime.Open();
        var factory = TestRuntime.Factory(connection);
        Device Bus(int id) => new()
        {
            Id = id, Name = $"bus-{id}", Protocol = ProtocolType.ModbusRtu, Enabled = true,
            ChannelId = 7, SerialPort = "COM1",
            FailoverHoldMs = 10_000, SwitchbackHoldMs = 30_000,
            AcquisitionPaths = [new DeviceAcquisitionPath { SortOrder = 1, Enabled = true, ChannelId = 8, SerialPort = "COM8" }]
        };
        var first = Bus(1);
        var second = Bus(2);
        var service = new DeviceAcquisitionPathService(factory, new PathSnapshot(first, second), new EmptyCache(), NullLogger<DeviceAcquisitionPathService>.Instance, new MutableRole());
        await service.LoadAsync(CancellationToken.None);
        await service.SwitchManualAsync(first.Id, AcquisitionPathKind.Standby, "试验", "engineer", CancellationToken.None);
        Assert.Equal(AcquisitionPathKind.Standby, service.Current(first.Id));
        Assert.Equal(AcquisitionPathKind.Standby, service.Current(second.Id));
    }

    [Fact]
    public async Task ManualSwitchToLocalStandbyIsRejectedWhenLocalCollectionIsDisabled()
    {
        using var connection = TestRuntime.Open();
        var factory = TestRuntime.Factory(connection);
        var device = Device(gateway: 2, standbyGateway: null, standbyHost: "10.0.0.2", standbyPort: 502);
        var settings = Options.Create(new ScadaSettings { LocalCollectionEnabled = false });
        var service = new DeviceAcquisitionPathService(factory, new PathSnapshot(device), new EmptyCache(), NullLogger<DeviceAcquisitionPathService>.Instance, new MutableRole(), settings: settings);
        await service.LoadAsync(CancellationToken.None);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SwitchManualAsync(device.Id, AcquisitionPathKind.Standby, "试验", "engineer", CancellationToken.None));
        Assert.Contains("本机采集已关闭", ex.Message);
        Assert.Equal(AcquisitionPathKind.Primary, service.Current(device.Id));
    }

    [Fact]
    public async Task IdleTickLeavesTheRuntimeDatabaseAndVersionAlone()
    {
        var plain = Device(standbyHost: null, standbyPort: null);
        var idle = new DeviceAcquisitionPathService(new ThrowingRuntime(), new PathSnapshot(plain), new EmptyCache(), NullLogger<DeviceAcquisitionPathService>.Instance, new MutableRole());
        var version = idle.Version;
        await idle.TickAsync(CancellationToken.None);
        await idle.TickAsync(CancellationToken.None);
        Assert.Equal(version, idle.Version);

        using var connection = TestRuntime.Open();
        var options = new DbContextOptionsBuilder<RuntimeDbContext>().UseSqlite(connection).Options;
        await using (var db = new RuntimeDbContext(options)) await db.Database.MigrateAsync();
        var device = Device();
        await using (var db = new RuntimeDbContext(options))
        {
            db.DeviceAcquisitionStates.Add(new DeviceAcquisitionState
            {
                DeviceId = device.Id,
                ActivePath = AcquisitionPathKind.Primary,
                ActivePathId = DeviceAcquisitionRules.PrimaryPathId,
                ActiveUnhealthySince = ScadaTime.NowMs(),
                ChangedTs = 1
            });
            await db.SaveChangesAsync();
        }

        var errors = new ErrorLog();
        var service = new DeviceAcquisitionPathService(new SaveForbiddenRuntime(options), new PathSnapshot(device), new EmptyCache(), errors, new MutableRole());
        await service.LoadAsync(CancellationToken.None);
        version = service.Version;
        await service.TickAsync(CancellationToken.None);
        await service.TickAsync(CancellationToken.None);
        Assert.Equal(version, service.Version);
        Assert.Empty(errors.Messages);
    }

    [Fact]
    public async Task SwitchingPathMarksCachedValuesUncertainAndRaisesVersion()
    {
        using var connection = TestRuntime.Open();
        var factory = TestRuntime.Factory(connection);
        var device = Device();
        var tag = new Tag { Id = 9, DeviceId = device.Id, Name = "F", DataType = TagDataType.Float };
        var snapshot = new PathSnapshot(device) { Tags = [tag] };
        var cache = new RecordingCache();
        cache.Set(new TagValue(tag.Id, 12.5, TagQuality.Good, 1_000));
        var service = new DeviceAcquisitionPathService(factory, snapshot, cache, NullLogger<DeviceAcquisitionPathService>.Instance, new MutableRole());
        await service.LoadAsync(CancellationToken.None);
        var version = service.Version;
        var changed = 0;
        service.PathChanged += (_, _, _) => changed++;

        await service.SwitchManualAsync(device.Id, AcquisitionPathKind.Standby, "试验", "engineer", CancellationToken.None);

        Assert.True(service.Version > version);
        Assert.Equal(1, changed);
        Assert.Equal(AcquisitionPathKind.Standby, service.Current(device.Id));
        var value = cache.Get(tag.Id);
        Assert.NotNull(value);
        Assert.Equal(TagQuality.Uncertain, value!.Quality);
        Assert.Equal(12.5, value.Value);
        Assert.Contains("试验", value.Error);
    }

    [Fact]
    public async Task MarkingUncertainRaisesGenerationBarrierAndKeepsSequence()
    {
        using var connection = TestRuntime.Open();
        var factory = TestRuntime.Factory(connection);
        var device = Device();
        var tag = new Tag { Id = 9, DeviceId = device.Id, Name = "F", DataType = TagDataType.Float };
        var snapshot = new PathSnapshot(device) { Tags = [tag] };
        var cache = new RecordingCache();
        var generation = SourceGeneration.Next();
        cache.Set(TagValueFactory.DevicePoint(tag, device.Id, generation, 7, 12.5, TagQuality.Good, 1_000));
        var service = new DeviceAcquisitionPathService(factory, snapshot, cache, NullLogger<DeviceAcquisitionPathService>.Instance, new MutableRole());
        await service.LoadAsync(CancellationToken.None);

        await service.SwitchManualAsync(device.Id, AcquisitionPathKind.Standby, "试验", "engineer", CancellationToken.None);

        var value = cache.Get(tag.Id)!;
        Assert.Equal(TagQuality.Uncertain, value.Quality);
        Assert.Equal(12.5, value.Value);
        Assert.Equal("device:1", value.Source);
        // 切换屏障：代次必须高于旧 worker，旧路径的迟到回包（同旧代次、序号更大、时间戳更新）会被拒绝。
        Assert.True(value.SourceGeneration > generation, "不确定态应携带高于旧 worker 的代次屏障");
        Assert.Equal(7, value.Sequence);
        Assert.Contains("试验", value.Error);
        Assert.False(TagValueOrdering.ShouldAccept(value, TagValueFactory.DevicePoint(tag, device.Id, generation, 8, 13.5, TagQuality.Good, 2_000)));
        // 新 worker 重建后拿到更大的代次，首帧可以正常覆盖不确定态。
        Assert.True(TagValueOrdering.ShouldAccept(value, TagValueFactory.DevicePoint(tag, device.Id, SourceGeneration.Next(), 1, 13.5, TagQuality.Good, 2_000)));
    }

    private sealed class ThrowingRuntime : IDbContextFactory<RuntimeDbContext>
    {
        public RuntimeDbContext CreateDbContext() => throw new InvalidOperationException("空闲评估不应打开运行库");
        public Task<RuntimeDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }

    private sealed class SaveForbiddenRuntime(DbContextOptions<RuntimeDbContext> options) : IDbContextFactory<RuntimeDbContext>
    {
        public RuntimeDbContext CreateDbContext() => new Guard(options);
        public Task<RuntimeDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());

        private sealed class Guard(DbContextOptions<RuntimeDbContext> options) : RuntimeDbContext(options)
        {
            public override int SaveChanges() => throw new InvalidOperationException("空闲评估不应保存运行库");
            public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) => Task.FromException<int>(new InvalidOperationException("空闲评估不应保存运行库"));
        }
    }

    private sealed class ErrorLog : ILogger<DeviceAcquisitionPathService>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Error) Messages.Add(formatter(state, exception));
        }
    }

    private sealed class MutableRole : INodeRole
    {
        public bool IsActive => true;
        public long Generation { get; private set; }
        public void Bump() => Generation++;
    }

    private sealed class PathSnapshot(params Device[] devices) : IConfigSnapshot
    {
        public IReadOnlyList<Device> Devices { get; } = devices;
        public IReadOnlyList<Tag> Tags { get; set; } = [];
        public IReadOnlyList<Tag> TagsOfDevice(int deviceId) => Tags.Where(x => x.DeviceId == deviceId).ToList();
        public IReadOnlyList<AlarmRule> AlarmRules { get; } = [];
        public int Version => 1;
        public long LoadedAt => 0;
        public Task ReloadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public bool TryGetTag(int tagId, out Tag tag) { tag = null!; return false; }
        public bool TryGetDevice(int deviceId, out Device device)
        {
            device = Devices.FirstOrDefault(x => x.Id == deviceId)!;
            return device is not null;
        }
    }

    private sealed class EmptyCache : IRealtimeCache
    {
        public void Set(TagValue value) { }
        public TagValue? Get(int tagId) => null;
        public IReadOnlyList<TagValue> GetMany(IEnumerable<int> tagIds) => [];
        public IReadOnlyDictionary<int, TagValue> Snapshot() => new Dictionary<int, TagValue>();
    }

    private sealed class RecordingCache : IRealtimeCache
    {
        private readonly Dictionary<int, TagValue> _values = new();
        public void Set(TagValue value) => _values[value.TagId] = value;
        public TagValue? Get(int tagId) => _values.GetValueOrDefault(tagId);
        public IReadOnlyList<TagValue> GetMany(IEnumerable<int> tagIds) => tagIds.Select(Get).OfType<TagValue>().ToList();
        public IReadOnlyDictionary<int, TagValue> Snapshot() => new Dictionary<int, TagValue>(_values);
    }
}
