using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core;
using Scada.Core.Options;
using Scada.Data;
using Scada.Data.Infrastructure;
using Scada.Engine.Realtime;
using Scada.Tests;

namespace Scada.Endurance.Tests;

internal static class EnduranceWait
{
    public static async Task UntilAsync(Func<bool> condition, TimeSpan timeout, string because, EnduranceMonitor? monitor = null)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                monitor?.RecordDeadlock(because);
                throw new TimeoutException(because);
            }
            await Task.Delay(10);
        }
    }

    public static async Task<T> WithTimeoutAsync<T>(Task<T> task, TimeSpan timeout, string because, EnduranceMonitor? monitor = null)
    {
        try
        {
            return await task.WaitAsync(timeout);
        }
        catch (TimeoutException)
        {
            monitor?.RecordDeadlock(because);
            throw new TimeoutException(because);
        }
    }

    public static async Task WithTimeoutAsync(Task task, TimeSpan timeout, string because, EnduranceMonitor? monitor = null)
    {
        try
        {
            await task.WaitAsync(timeout);
        }
        catch (TimeoutException)
        {
            monitor?.RecordDeadlock(because);
            throw new TimeoutException(because);
        }
    }
}

internal sealed class TempDir : IDisposable
{
    public TempDir(string prefix = "scada-endurance-")
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
        TempCleanup.Track(Path);
    }

    public string Path { get; }

    public void Dispose()
    {
        try { if (Directory.Exists(Path)) Directory.Delete(Path, true); } catch { /* 句柄释放失败交给兜底清理 */ }
        if (Directory.Exists(Path)) TempCleanup.Track(Path);
    }
}

/// <summary>长时/故障注入用例使用的轻量配置快照；可热更新版本号用于观察重载路径。</summary>
internal sealed class EnduranceConfigSnapshot : IConfigSnapshot
{
    private readonly Dictionary<int, Tag> _tags;
    private readonly Dictionary<int, Device> _devices;
    private int _version = 1;

    public EnduranceConfigSnapshot(IEnumerable<Device> devices, IEnumerable<Tag> tags, IEnumerable<AlarmRule>? alarmRules = null, IEnumerable<Area>? areas = null)
    {
        Devices = devices.ToList();
        Tags = tags.ToList();
        AlarmRules = alarmRules?.ToList() ?? [];
        Areas = areas?.ToList() ?? [];
        _devices = Devices.ToDictionary(x => x.Id);
        _tags = Tags.ToDictionary(x => x.Id);
        _areas = Areas.ToDictionary(x => x.Id);
    }

    private readonly Dictionary<int, Area> _areas;

    public IReadOnlyList<Device> Devices { get; }
    public IReadOnlyList<Tag> Tags { get; }
    public IReadOnlyList<Area> Areas { get; }
    public IReadOnlyList<AlarmRule> AlarmRules { get; }
    public int Version => Volatile.Read(ref _version);
    public long LoadedAt { get; private set; }

    public Task ReloadAsync(CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _version);
        LoadedAt = ScadaTime.NowMs();
        return Task.CompletedTask;
    }

    public bool TryGetTag(int tagId, out Tag tag) => _tags.TryGetValue(tagId, out tag!);

    public bool TryGetDevice(int deviceId, out Device device) => _devices.TryGetValue(deviceId, out device!);

    public bool TryGetArea(int areaId, out Area area) => _areas.TryGetValue(areaId, out area!);
}

/// <summary>记录采集引擎上报的设备离线/恢复报警，用于证明“关键异常可追踪”。</summary>
internal sealed class RecordingAlarmSink : IAlarmSink
{
    private int _raised;
    private int _recovered;
    private readonly List<(int DeviceId, string Reason, long Ts)> _events = [];
    private readonly object _gate = new();

    public int Raised => Volatile.Read(ref _raised);
    public int Recovered => Volatile.Read(ref _recovered);

    public IReadOnlyList<(int DeviceId, string Reason, long Ts)> Events
    {
        get { lock (_gate) return [.. _events]; }
    }

    public Task<int> RaiseDeviceOfflineAsync(Device device, string? reason, long ts, CancellationToken cancellationToken = default)
    {
        var id = Interlocked.Increment(ref _raised);
        lock (_gate) _events.Add((device.Id, reason ?? "", ts));
        return Task.FromResult(id);
    }

    public Task RecoverDeviceOfflineAsync(int alarmEventId, long ts, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _recovered);
        return Task.CompletedTask;
    }
}

/// <summary>
/// 只计数的历史存储：用于长时采集用例观察归档吞吐与守恒，不保留全量数据以避免测试自身内存增长。
/// 校验每个测点时间戳严格递增，重复/回退样本计为异常。
/// </summary>
internal sealed class CountingHistoryStore : IHistoryStore
{
    private readonly object _gate = new();
    private readonly Dictionary<int, long> _lastTs = new();
    private long _written;
    private long _outOfOrder;

    public long Written => Interlocked.Read(ref _written);
    public long OutOfOrder { get { lock (_gate) return _outOfOrder; } }

    public Task WriteRawAsync(IReadOnlyCollection<Scada.Core.Models.HistoryValue> values, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            foreach (var value in values)
            {
                if (_lastTs.TryGetValue(value.TagId, out var last) && value.Ts <= last) _outOfOrder++;
                else _lastTs[value.TagId] = value.Ts;
                _written++;
            }
        }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<HistorySeries>> QueryRawAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<HistorySeries>>([]);
    public Task WriteAggregate5MinAsync(IReadOnlyCollection<AggregateValue> values, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task WriteAggregateHourAsync(IReadOnlyCollection<AggregateValue> values, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task<IReadOnlyList<HistorySeries>> QueryAggregate5MinAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<HistorySeries>>([]);
    public Task<IReadOnlyList<HistorySeries>> QueryAggregateHourAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<HistorySeries>>([]);
    public Task<IReadOnlyList<AggregateValue>> QueryRawAggregatesAsync(long from, long to, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<AggregateValue>>([]);
    public Task<IReadOnlyList<AggregateValue>> Query5MinAggregatesAsync(long from, long to, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<AggregateValue>>([]);
    public Task<IReadOnlyList<AggregatePoint>> QueryHourAggregatePointsAsync(IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<AggregatePoint>>([]);
    public Task<IReadOnlyList<AggregatePoint>> QueryAggregatePointsAsync(IReadOnlyCollection<int> tagIds, long from, long to,
        HistoryResolution resolution, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<AggregatePoint>>([]);
}

/// <summary>
/// 历史数据库故障注入：Fail=true 时所有建库/建连请求抛 IOException（模拟数据库不可用/磁盘故障/连接失败），
/// 恢复后重新走真实 HistoryDbFactory + SQLite，用于验证 HistoryWriter 的落盘与 spool 自动恢复。
/// </summary>
internal sealed class FaultInjectingHistoryDbFactory : IHistoryDbFactory
{
    private readonly IHistoryDbFactory _inner;
    private volatile bool _fail;
    private long _failedRequests;

    public FaultInjectingHistoryDbFactory(IHistoryDbFactory inner) => _inner = inner;

    public bool Fail { get => _fail; set => _fail = value; }
    public long FailedRequests => Interlocked.Read(ref _failedRequests);

    private void ThrowIfFailed()
    {
        if (!_fail) return;
        Interlocked.Increment(ref _failedRequests);
        throw new IOException("模拟数据库不可用：连接失败/磁盘故障");
    }

    public string HistoryRoot => _inner.HistoryRoot;
    public ScadaSettings Settings => _inner.Settings;

    public HistoryDbContext CreateRaw(int year, int month) { ThrowIfFailed(); return _inner.CreateRaw(year, month); }
    public HistoryDbContext CreateAggregate(int year) { ThrowIfFailed(); return _inner.CreateAggregate(year); }
    public Task<HistoryDbContext> CreateRawAsync(int year, int month, CancellationToken cancellationToken = default)
    {
        ThrowIfFailed();
        return _inner.CreateRawAsync(year, month, cancellationToken);
    }
    public Task<HistoryDbContext> CreateAggregateAsync(int year, CancellationToken cancellationToken = default)
    {
        ThrowIfFailed();
        return _inner.CreateAggregateAsync(year, cancellationToken);
    }
    public string GetRawPath(int year, int month) => _inner.GetRawPath(year, month);
    public string GetAggregatePath(int year) => _inner.GetAggregatePath(year);
    public void EnsureCreated(HistoryDbContext context) => _inner.EnsureCreated(context);
    public void ReleaseFile(string path) => _inner.ReleaseFile(path);
    public void RealignExisting() => _inner.RealignExisting();
}

/// <summary>测试用 SQLite 内存库连接与快速 PRAGMA 辅助。</summary>
internal static class EnduranceSqlite
{
    public static SqliteConnection OpenInMemory()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode=MEMORY; PRAGMA synchronous=OFF;";
        command.ExecuteNonQuery();
        return connection;
    }
}

internal sealed class FastSqlitePragmaInterceptor : DbConnectionInterceptor
{
    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData) => Apply(connection);

    public override Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        Apply(connection);
        return Task.CompletedTask;
    }

    private static void Apply(DbConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA synchronous=OFF; PRAGMA temp_store=MEMORY;";
        command.ExecuteNonQuery();
    }
}