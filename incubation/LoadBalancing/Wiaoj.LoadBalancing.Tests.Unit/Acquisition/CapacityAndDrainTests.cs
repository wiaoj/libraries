using Wiaoj.LoadBalancing.Policies;
using Xunit;
using static Wiaoj.LoadBalancing.Tests.Unit.BalancerTestSupport;

namespace Wiaoj.LoadBalancing.Tests.Unit.Acquisition;

[Trait("Category", "Acquisition")]
public sealed class CapacityAndDrainTests {
    [Fact]
    public async Task Capacity_IsAtomicAcrossSelectorsAndReleasedByLease() {
        var pool = new EndpointPool<string>([new(Id("a"), "one", weight: 100) { MaxInFlight = 2 }]);
        ILoadBalancer<string>[] selectors = [
            new LoadBalancer<string>(pool, new RoundRobinPolicy<string>()),
            new LoadBalancer<string>(pool, new LeastInFlightPolicy<string>())
        ];
        var acquired = await Task.WhenAll(Enumerable.Range(0, 32).Select(i => Task.Run(() => {
            selectors[i % 2].TryAcquire(default, out var lease);
            return lease;
        })));

        try {
            Assert.Equal(2, acquired.OfType<ILoadBalancerLease<string>>().Count());
            Assert.Equal(2, Assert.Single(pool.Endpoints).InFlight);
        } finally {
            foreach(var lease in acquired)
                lease?.Dispose();
        }

        using var next = Acquire(selectors[0]);
    }

    [Fact]
    public async Task Drain_PersistsThroughRefreshAndCancellationUntilExplicitlyEnabled() {
        var definition = new EndpointDefinition<string>(Id("a"), "one");
        var pool = new EndpointPool<string>([definition]);
        var balancer = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());
        using var first = Acquire(balancer);
        using var cancellation = new CancellationTokenSource();
        Task<bool> cancelled = pool.DrainAsync(definition.Id, cancellation.Token).AsTask();
        Task<bool> waiting = pool.DrainAsync(definition.Id, TestContext.Current.CancellationToken).AsTask();
        Assert.False(waiting.IsCompleted);

        pool.UpdateEndpoints([definition with { Weight = 2 }]);
        Assert.False(balancer.TryAcquire(default, out _));
        Assert.Throws<InvalidOperationException>(() => pool.SetEnabled(definition.Id, true));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        Assert.Equal(1, Assert.Single(pool.Endpoints).InFlight);
        Assert.False(waiting.IsCompleted);

        first.Dispose();
        Assert.True(await waiting.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.False(balancer.TryAcquire(default, out _));
        Assert.True(pool.SetEnabled(definition.Id, true));
        using var next = Acquire(balancer);
    }

    [Fact]
    public async Task Drain_WaitsForOldRegistrationNotReplacementWithSameId() {
        var id = Id("a");
        var pool = new EndpointPool<string>([new(id, "old")]);
        var balancer = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());
        using var oldLease = Acquire(balancer);
        Task<bool> waiting = pool.DrainAsync(id, TestContext.Current.CancellationToken).AsTask();
        pool.UpdateEndpoints([new(id, "new")]);
        using var replacement = Acquire(balancer);

        Assert.False(waiting.IsCompleted);
        Assert.Equal("new", replacement.Endpoint);
        oldLease.Dispose();
        Assert.True(await waiting.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.Equal(1, replacement.State.InFlight);
    }
}
