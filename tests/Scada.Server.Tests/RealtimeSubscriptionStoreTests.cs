using Scada.Server.Services;

namespace Scada.Server.Tests;

public sealed class RealtimeSubscriptionStoreTests
{
    [Fact]
    public void SubscribeUnsubscribeAndDisconnectMaintainReverseIndex()
    {
        var store = new RealtimeSubscriptionStore();
        store.Subscribe("a", [1, 2]);
        store.Subscribe("b", [2, 3]);

        Assert.Equal(["a"], store.SubscribersOf(1).Order());
        Assert.Equal(["a", "b"], store.SubscribersOf(2).Order());
        Assert.Equal(["b"], store.SubscribersOf(3).Order());

        store.Unsubscribe("a", [2]);
        Assert.DoesNotContain("a", store.SubscribersOf(2));

        store.Remove("b");
        Assert.Empty(store.SubscribersOf(2));
        Assert.Empty(store.SubscribersOf(3));
        Assert.Equal(["a"], store.SubscribersOf(1));
        store.Remove("a");
        Assert.Empty(store.Snapshot());
    }

    [Fact]
    public void DuplicateAndOverlappingSubscriptionsRemainIdempotent()
    {
        var store = new RealtimeSubscriptionStore();
        store.Subscribe("a", [1, 2]);
        store.Subscribe("a", [2, 3]);
        store.Unsubscribe("a", [2]);

        Assert.Equal(["a"], store.SubscribersOf(1));
        Assert.Empty(store.SubscribersOf(2));
        Assert.Equal(["a"], store.SubscribersOf(3));
    }

    [Fact]
    public void ConcurrentSubscribeAndRemoveLeaveNoIndexLeak()
    {
        var store = new RealtimeSubscriptionStore();
        Parallel.For(0, 200, index =>
        {
            var connection = $"c{index}";
            store.Subscribe(connection, [1, 2]);
            if (index % 2 == 0) store.Unsubscribe(connection, [1]);
            store.Remove(connection);
        });

        Assert.Empty(store.SubscribersOf(1));
        Assert.Empty(store.SubscribersOf(2));
        Assert.Empty(store.Snapshot());
    }
}