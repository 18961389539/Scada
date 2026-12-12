using System.Collections.Concurrent;

namespace Scada.Server.Services;

public sealed class RealtimeSubscriptionStore
{
    private readonly ConcurrentDictionary<string, Subscription> _subscriptions = new();
    private readonly ConcurrentDictionary<int, ConcurrentDictionary<string, byte>> _tagConnections = new();

    public void Subscribe(string connectionId, IEnumerable<int> tagIds)
    {
        var subscription = _subscriptions.GetOrAdd(connectionId, _ => new Subscription());
        lock (subscription)
        {
            foreach (var tagId in tagIds)
            {
                if (!subscription.TagIds.Add(tagId)) continue;
                _tagConnections.GetOrAdd(tagId, _ => new ConcurrentDictionary<string, byte>())
                    .TryAdd(connectionId, 0);
            }
        }
    }

    public void Unsubscribe(string connectionId, IEnumerable<int> tagIds)
    {
        if (!_subscriptions.TryGetValue(connectionId, out var subscription))
        {
            return;
        }

        lock (subscription)
        {
            foreach (var tagId in tagIds)
            {
                if (subscription.TagIds.Remove(tagId)) RemoveIndex(tagId, connectionId);
            }
        }
    }

    public void Remove(string connectionId)
    {
        if (!_subscriptions.TryRemove(connectionId, out var subscription)) return;
        lock (subscription)
        {
            foreach (var tagId in subscription.TagIds) RemoveIndex(tagId, connectionId);
            subscription.TagIds.Clear();
        }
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
