using System.Collections.Concurrent;

namespace Scada.Server.Services;

public readonly record struct SubscriptionChange(int[] Added, int[] Removed);

public sealed class RealtimeSubscriptionStore
{
    private readonly ConcurrentDictionary<string, Subscription> _subscriptions = new();
    private readonly ConcurrentDictionary<int, ConcurrentDictionary<string, byte>> _tagConnections = new();

    public SubscriptionChange Subscribe(string connectionId, IEnumerable<int> tagIds) =>
        Subscribe(connectionId, tagIds, int.MaxValue, out _);

    /// <summary>
    /// 在单个连接锁内按总量上限原子地添加订阅：已订阅的测点始终保留且不占新名额，
    /// 超过上限的新测点进入 <paramref name="limitExceeded"/> 而不写入订阅表。
    /// </summary>
    public SubscriptionChange Subscribe(string connectionId, IEnumerable<int> tagIds, int maxSubscriptions, out int[] limitExceeded)
    {
        var added = new List<int>();
        var rejected = new List<int>();
        var subscription = _subscriptions.GetOrAdd(connectionId, _ => new Subscription());
        lock (subscription)
        {
            foreach (var tagId in tagIds)
            {
                if (subscription.TagIds.Contains(tagId)) continue;
                if (subscription.TagIds.Count >= maxSubscriptions)
                {
                    rejected.Add(tagId);
                    continue;
                }
                subscription.TagIds.Add(tagId);
                added.Add(tagId);
                _tagConnections.GetOrAdd(tagId, _ => new ConcurrentDictionary<string, byte>())
                    .TryAdd(connectionId, 0);
            }
        }
        limitExceeded = [.. rejected];
        return new SubscriptionChange([.. added], []);
    }

    public SubscriptionChange SubscribeWithLimit(string connectionId, IEnumerable<int> tagIds, int maxSubscriptions) =>
        Subscribe(connectionId, tagIds, maxSubscriptions, out _);

    public SubscriptionChange Unsubscribe(string connectionId, IEnumerable<int> tagIds)
    {
        if (!_subscriptions.TryGetValue(connectionId, out var subscription))
        {
            return new SubscriptionChange([], []);
        }

        var removed = new List<int>();
        lock (subscription)
        {
            foreach (var tagId in tagIds)
            {
                if (!subscription.TagIds.Remove(tagId)) continue;
                removed.Add(tagId);
                RemoveIndex(tagId, connectionId);
            }
        }
        return new SubscriptionChange([], [.. removed]);
    }

    /// <summary>清空并移除一个连接的全部订阅，返回被移除的测点（用于连接断开停放、空闲回收与无权限清理）。</summary>
    public int[] Clear(string connectionId)
    {
        if (!_subscriptions.TryRemove(connectionId, out var subscription)) return [];
        lock (subscription)
        {
            var removed = subscription.TagIds.ToArray();
            foreach (var tagId in subscription.TagIds) RemoveIndex(tagId, connectionId);
            subscription.TagIds.Clear();
            return removed;
        }
    }

    public void Remove(string connectionId) => Clear(connectionId);

    /// <summary>把源连接的全部订阅迁移到目标连接（逻辑会话重连绑定），返回迁移的测点。</summary>
    public int[] Transfer(string fromConnectionId, string toConnectionId)
    {
        if (string.Equals(fromConnectionId, toConnectionId, StringComparison.Ordinal)) return [];
        var tags = Clear(fromConnectionId);
        if (tags.Length == 0) return [];
        Subscribe(toConnectionId, tags);
        return tags;
    }

    public int CountOf(string connectionId)
    {
        if (!_subscriptions.TryGetValue(connectionId, out var subscription)) return 0;
        lock (subscription) return subscription.TagIds.Count;
    }

    public int[] TagsOf(string connectionId)
    {
        if (!_subscriptions.TryGetValue(connectionId, out var subscription)) return [];
        lock (subscription) return [.. subscription.TagIds];
    }

    public IReadOnlyCollection<string> SubscribersOf(int tagId) =>
        _tagConnections.TryGetValue(tagId, out var connections)
            ? connections.Keys.ToArray()
            : [];

    public IReadOnlyCollection<string> SubscribersOf(IEnumerable<int> tagIds)
    {
        var result = new HashSet<string>();
        foreach (var tagId in tagIds)
            if (_tagConnections.TryGetValue(tagId, out var connections))
                foreach (var connectionId in connections.Keys) result.Add(connectionId);
        return result;
    }

    public IReadOnlyList<(string ConnectionId, IReadOnlyCollection<int> TagIds)> Snapshot()
    {
        return _subscriptions.Select(pair =>
        {
            lock (pair.Value)
            {
                return (pair.Key, (IReadOnlyCollection<int>)pair.Value.TagIds.ToArray());
            }
        }).ToList();
    }

    private void RemoveIndex(int tagId, string connectionId)
    {
        if (!_tagConnections.TryGetValue(tagId, out var connections)) return;
        connections.TryRemove(connectionId, out _);
        if (connections.IsEmpty)
            _tagConnections.TryRemove(new KeyValuePair<int, ConcurrentDictionary<string, byte>>(tagId, connections));
    }

    private sealed class Subscription
    {
        public HashSet<int> TagIds { get; } = new();
    }
}
