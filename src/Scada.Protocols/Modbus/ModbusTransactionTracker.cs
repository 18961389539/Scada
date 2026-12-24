using System.Globalization;

namespace Scada.Protocols.Modbus;

public enum ModbusResponseDisposition
{
    Accepted = 0,
    Duplicate = 1,
    Late = 2,
    Unexpected = 3,
}

public readonly record struct ModbusResponseResult(ModbusResponseDisposition Disposition, ProtocolError? Error)
{
    public bool Accepted => Disposition == ModbusResponseDisposition.Accepted;
}

/// <summary>
/// 按事务号跟踪 Modbus 请求/响应，区分正常响应、重复响应、迟到响应、未请求响应与超时。
/// 所有时间戳由调用方传入（毫秒），不读系统时钟，因此可以在 CI 中精确、可重复地测试。
/// 记住的事务数量有上限（<see cref="MaxRememberedTransactions"/>），异常流量不会让状态无限增长。
/// </summary>
public sealed class ModbusTransactionTracker
{
    private enum EntryState : byte
    {
        Pending = 0,
        Completed = 1,
        Expired = 2,
    }

    private readonly Dictionary<int, (long StartedAt, EntryState State)> _entries = new();
    private readonly Queue<int> _order = new();
    private readonly long _timeoutMs;

    public const int MaxRememberedTransactions = 512;

    public ModbusTransactionTracker(long timeoutMs = 1000)
    {
        if (timeoutMs <= 0)
            throw new ArgumentOutOfRangeException(nameof(timeoutMs), timeoutMs, "响应超时须大于 0 毫秒");
        _timeoutMs = timeoutMs;
    }

    public long TimeoutMs => _timeoutMs;

    public int RememberedCount => _entries.Count;

    public int PendingCount
    {
        get
        {
            var pending = 0;
            foreach (var entry in _entries.Values)
                if (entry.State == EntryState.Pending) pending++;
            return pending;
        }
    }

    public void TrackRequest(int transactionId, long nowMs)
    {
        if (transactionId is < 0 or > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(transactionId), transactionId, "Modbus 事务号须为 0～65535");
        if (_entries.ContainsKey(transactionId))
        {
            _entries[transactionId] = (nowMs, EntryState.Pending);
            return;
        }
        _entries.Add(transactionId, (nowMs, EntryState.Pending));
        _order.Enqueue(transactionId);
        while (_order.Count > MaxRememberedTransactions)
            _entries.Remove(_order.Dequeue());
    }

    public ModbusResponseResult Accept(int transactionId, long nowMs)
    {
        if (!_entries.TryGetValue(transactionId, out var entry))
        {
            return new(ModbusResponseDisposition.Unexpected,
                ProtocolError.CommunicationFault("Modbus", ProtocolErrorCode.UnexpectedResponse,
                    string.Create(CultureInfo.InvariantCulture, $"收到未请求的 Modbus 事务 {transactionId} 响应")));
        }
        if (entry.State == EntryState.Completed) return Duplicate(transactionId);
        if (entry.State == EntryState.Expired) return Late(transactionId, nowMs - entry.StartedAt);

        _entries[transactionId] = (entry.StartedAt, EntryState.Completed);
        var elapsed = nowMs - entry.StartedAt;
        if (elapsed > _timeoutMs) return Late(transactionId, elapsed);
        return new(ModbusResponseDisposition.Accepted, null);
    }

    /// <summary>把截止 <paramref name="nowMs"/> 已超时的等待事务标为超时，返回对应的通信错误列表（按请求顺序）。</summary>
    public IReadOnlyList<ProtocolError> Expire(long nowMs)
    {
        List<ProtocolError>? expired = null;
        foreach (var id in _order)
        {
            if (!_entries.TryGetValue(id, out var entry) || entry.State != EntryState.Pending) continue;
            var elapsed = nowMs - entry.StartedAt;
            if (elapsed <= _timeoutMs) continue;
            _entries[id] = (entry.StartedAt, EntryState.Expired);
            expired ??= new List<ProtocolError>();
            expired.Add(ProtocolError.CommunicationFault("Modbus", ProtocolErrorCode.Timeout,
                string.Create(CultureInfo.InvariantCulture, $"Modbus 事务 {id} 等待响应超时：{elapsed} ms > {_timeoutMs} ms")));
        }
        return expired is null ? Array.Empty<ProtocolError>() : expired;
    }

    private static ModbusResponseResult Duplicate(int transactionId) =>
        new(ModbusResponseDisposition.Duplicate,
            ProtocolError.CommunicationFault("Modbus", ProtocolErrorCode.DuplicateResponse,
                string.Create(CultureInfo.InvariantCulture, $"重复响应：Modbus 事务 {transactionId} 已完成")));

    private static ModbusResponseResult Late(int transactionId, long elapsed) =>
        new(ModbusResponseDisposition.Late,
            ProtocolError.CommunicationFault("Modbus", ProtocolErrorCode.LateResponse,
                string.Create(CultureInfo.InvariantCulture, $"Modbus 事务 {transactionId} 响应迟到：{elapsed} ms")));
}