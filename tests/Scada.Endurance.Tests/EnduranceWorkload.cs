using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;

namespace Scada.Endurance.Tests;

/// <summary>
/// 固定负载装饰器：按基准口径给仿真驱动加固定网络往返延迟（模拟现场网络），
/// 并把测点值变化率限制为固定比例（未轮到变化的测点在后续轮询返回上一次原始值，
/// 使 OnChange 归档写入速率由“归档点数 × 变化率 × 采集频率”确定，跨版本可比）。
/// </summary>
internal sealed class WorkloadDriverFactory(
    IDeviceDriverFactory inner,
    int changeRatePercent,
    int networkLatencyMs) : IDeviceDriverFactory
{
    public IDeviceDriver Create(Device device)
    {
        var driver = inner.Create(device);
        if (networkLatencyMs > 0) driver = new NetworkLatencyDriver(driver, networkLatencyMs);
        if (changeRatePercent < 100) driver = new ChangeRateDriver(driver, changeRatePercent);
        return driver;
    }

    public DriverCapabilities GetCapabilities(Device device) => inner.GetCapabilities(device);
}

internal sealed class NetworkLatencyDriver(IDeviceDriver inner, int latencyMs) : IDeviceDriver
{
    public bool IsConnected => inner.IsConnected;

    public string? LastError => inner.LastError;

    public Task ConnectAsync(Device device, CancellationToken cancellationToken = default) =>
        inner.ConnectAsync(device, cancellationToken);

    public void Disconnect() => inner.Disconnect();

    public async Task<IReadOnlyList<RawTagValue>> ReadAsync(Device device, ReadPlan plan, CancellationToken cancellationToken = default)
    {
        if (latencyMs > 0) await Task.Delay(latencyMs, cancellationToken).ConfigureAwait(false);
        return await inner.ReadAsync(device, plan, cancellationToken).ConfigureAwait(false);
    }

    public Task WriteAsync(Device device, Tag tag, double value, CancellationToken cancellationToken = default) =>
        inner.WriteAsync(device, tag, value, cancellationToken);

    public Task WriteTextAsync(Device device, Tag tag, string value, CancellationToken cancellationToken = default) =>
        inner.WriteTextAsync(device, tag, value, cancellationToken);

    public ValueTask DisposeAsync() => inner.DisposeAsync();
}

internal sealed class ChangeRateDriver(IDeviceDriver inner, int changeRatePercent) : IDeviceDriver
{
    private readonly Dictionary<int, RawTagValue> _last = [];
    private long _cycle;

    public bool IsConnected => inner.IsConnected;

    public string? LastError => inner.LastError;

    public Task ConnectAsync(Device device, CancellationToken cancellationToken = default) =>
        inner.ConnectAsync(device, cancellationToken);

    public void Disconnect()
    {
        _last.Clear();
        _cycle = 0;
        inner.Disconnect();
    }

    public async Task<IReadOnlyList<RawTagValue>> ReadAsync(Device device, ReadPlan plan, CancellationToken cancellationToken = default)
    {
        var raw = await inner.ReadAsync(device, plan, cancellationToken).ConfigureAwait(false);
        if (raw.Count == 0) return raw;
        _cycle++;
        // 首轮全部透传（建立初值）；之后每轮按固定公式让 changeRatePercent% 的测点变化，其余保持上一次原始值。
        if (_cycle == 1)
        {
            foreach (var value in raw) _last[value.TagId] = value;
            return raw;
        }
        var result = new List<RawTagValue>(raw.Count);
        foreach (var value in raw)
        {
            if (!_last.TryGetValue(value.TagId, out var last) || value.Quality != TagQuality.Good)
            {
                _last[value.TagId] = value;
                result.Add(value);
                continue;
            }
            var changes = (int)((_cycle * 31 + value.TagId * 17L) % 100) < changeRatePercent;
            if (changes)
            {
                _last[value.TagId] = value;
                result.Add(value);
            }
            else
            {
                // 返回旧值（保留旧 SourceTs），由采集引擎打上新的采样时间戳；测点仍持续刷新但与上一轮值相同，
                // OnChange 归档与死区逻辑因此不会写库，从而把归档写入速率固定为设定变化率。
                result.Add(last);
            }
        }
        return result;
    }

    public Task WriteAsync(Device device, Tag tag, double value, CancellationToken cancellationToken = default) =>
        inner.WriteAsync(device, tag, value, cancellationToken);

    public Task WriteTextAsync(Device device, Tag tag, string value, CancellationToken cancellationToken = default) =>
        inner.WriteTextAsync(device, tag, value, cancellationToken);

    public ValueTask DisposeAsync() => inner.DisposeAsync();
}