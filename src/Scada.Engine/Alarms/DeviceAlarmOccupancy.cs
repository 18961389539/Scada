namespace Scada.Engine.Alarms;

// 同一设备上仍未结束的报警，按正式/演练分开计数。
// 报警引擎、设备离线写入方共同维护；首出判定读这里，不再为每条抬升查一次库。
public sealed class DeviceAlarmOccupancy
{
    private readonly object _gate = new();
    private readonly Dictionary<(int DeviceId, bool Simulated), int> _counts = new();

    public bool Any(int deviceId, bool simulated)
    {
        lock (_gate) return _counts.TryGetValue((deviceId, simulated), out var count) && count > 0;
    }

    public void Add(int? deviceId, bool simulated)
    {
        if (deviceId is not int id) return;
        lock (_gate)
        {
            _counts.TryGetValue((id, simulated), out var count);
            _counts[(id, simulated)] = count + 1;
        }
    }

    public void Remove(int? deviceId, bool simulated)
    {
        if (deviceId is not int id) return;
        lock (_gate)
        {
            if (!_counts.TryGetValue((id, simulated), out var count)) return;
            if (count <= 1) _counts.Remove((id, simulated));
            else _counts[(id, simulated)] = count - 1;
        }
    }

    public void Reset(IEnumerable<(int DeviceId, bool Simulated)> open)
    {
        lock (_gate)
        {
            _counts.Clear();
            foreach (var (deviceId, simulated) in open)
            {
                _counts.TryGetValue((deviceId, simulated), out var count);
                _counts[(deviceId, simulated)] = count + 1;
            }
        }
    }
}
