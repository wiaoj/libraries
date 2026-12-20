using System.Collections.Immutable;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.LoadBalancing.Policies;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.Integration.Configuration;

[Trait("Category", "Configuration")]
public sealed class LocalCapacityTests {
    private static readonly EndpointId Primary = EndpointId.From("primary");
    private static readonly EndpointId Secondary = EndpointId.From("secondary");
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(true, 40, 20)]
    [InlineData(false, 30, 30)]
    public void EndpointOverrideAndDefaultAlsoObeyTheSharedPoolCeiling(
        bool primaryFirst, int firstCount, int secondCount) {
        var pool = new EndpointPool<string>([
            new(Primary, "primary-worker") { MaxInFlight = 40 },
            new(Secondary, "secondary-worker")
        ], new EndpointPoolOptions { MaxInFlight = 60, DefaultEndpointMaxInFlight = 30 });
        var left = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());
        var right = new LoadBalancer<string>(pool, new WeightedLeastInFlightPolicy<string>());
        var first = Target(primaryFirst ? Primary : Secondary);
        var second = Target(primaryFirst ? Secondary : Primary);
        var leases = new List<ILoadBalancerLease<string>>();
        try {
            for(int index = 0; index < firstCount; index++)
                leases.Add(Acquire(left, first));
            Assert.False(left.TryAcquire(first, out var endpointDenial, out var endpointDecision));
            Assert.Null(endpointDenial);
            Assert.Equal(LoadBalancingDecisionReason.NoEligibleBackends, endpointDecision.Reason);
            Assert.Equal(1, endpointDecision.Saturated);

            for(int index = 0; index < secondCount; index++)
                leases.Add(Acquire(right, second));
            Assert.False(right.TryAcquire(second, out var poolDenial, out var poolDecision));
            Assert.Null(poolDenial);
            Assert.Equal(LoadBalancingDecisionReason.PoolSaturated, poolDecision.Reason);
            Assert.Equal(LoadBalancingDecisionReason.PoolSaturated, right.Preview(second).Reason);
            Assert.Equal(60, pool.Endpoints.Sum(endpoint => endpoint.InFlight));

            leases[0].Dispose();
            leases[0].Dispose();
            leases.Add(Acquire(left, second));
            Assert.Equal(60, pool.Endpoints.Sum(endpoint => endpoint.InFlight));
            Assert.False(left.TryAcquire(default, out _));
        } finally {
            foreach(var lease in leases)
                lease.Dispose();
        }
        Assert.All(pool.Endpoints, endpoint => Assert.Equal(0, endpoint.InFlight));
    }

    [Fact]
    public void KeyedPoolsOwnIndependentAggregateCounters() {
        var services = new ServiceCollection();
        services.AddLoadBalancing(builder => {
            Configure(builder, "orders");
            Configure(builder, "catalog");
        });
        using var provider = services.BuildServiceProvider();
        var orders = provider.GetRequiredKeyedService<ILoadBalancerDiagnostics<string>>("orders");
        var catalog = provider.GetRequiredKeyedService<ILoadBalancerDiagnostics<string>>("catalog");
        using var first = Acquire(orders, default);
        Assert.False(orders.TryAcquire(default, out _, out var busy));
        Assert.Equal(LoadBalancingDecisionReason.PoolSaturated, busy.Reason);
        using var second = Acquire(catalog, default);
        Assert.Equal("orders", first.Endpoint);
        Assert.Equal("catalog", second.Endpoint);

        static void Configure(ILoadBalancingBuilder builder, string key) =>
            builder.AddKeyedPool<string>(key, pool => {
                pool.ConfigurePool(new EndpointPoolOptions { MaxInFlight = 1 });
                pool.AddEndpoint(Primary, key);
            });
    }

    [Fact]
    public async Task CompetingSelectorsCannotPartiallyReserveTheLastPoolSlot() {
        var pool = new EndpointPool<string>([new(Primary, "primary-worker"), new(Secondary, "secondary-worker")],
            new EndpointPoolOptions { MaxInFlight = 1 });
        var left = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());
        var right = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());

        for(int round = 0; round < 64; round++) {
            TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource bothReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
            int ready = 0;
            var first = Compete(left, Target(Primary));
            var second = Compete(right, Target(Secondary));
            await bothReady.Task.WaitAsync(Cancellation);
            start.SetResult();
            var outcomes = await Task.WhenAll(first, second);
            try {
                var winner = Assert.Single(outcomes, outcome => outcome.Lease is not null);
                var loser = Assert.Single(outcomes, outcome => outcome.Lease is null);
                Assert.Equal(LoadBalancingDecisionReason.PoolSaturated, loser.Reason);
                Assert.Equal(winner.Lease!.EndpointId, Assert.Single(pool.Endpoints, item => item.InFlight == 1).Id);
                Assert.Equal(1, pool.Endpoints.Sum(item => item.InFlight));
            } finally {
                foreach(var outcome in outcomes)
                    outcome.Lease?.Dispose();
            }
            Assert.All(pool.Endpoints, state => Assert.Equal(0, state.InFlight));

            Task<(ILoadBalancerLease<string>? Lease, LoadBalancingDecisionReason Reason)> Compete(
                ILoadBalancerDiagnostics<string> selector, LoadBalancingContext context) => Task.Run(async () => {
                    if(Interlocked.Increment(ref ready) == 2)
                        bothReady.SetResult();
                    await start.Task.WaitAsync(Cancellation);
                    selector.TryAcquire(context, out var lease, out var decision);
                    return (lease, decision.Reason);
                }, Cancellation);
        }
    }

    [Fact]
    public async Task CancelingDrainAndReplacingEndpointDoNotReleaseTheOldLease() {
        var pool = new EndpointPool<string>([new(Primary, "old")], new EndpointPoolOptions { MaxInFlight = 1 });
        var selector = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());
        using var old = Acquire(selector, default);
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        var wait = pool.DrainAsync(Primary, canceled.Token).AsTask();
        var actualDrain = pool.DrainAsync(Primary, Cancellation).AsTask();
        Assert.False(wait.IsCompleted);
        await canceled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait);
        Assert.Equal(1, old.State.InFlight);

        pool.UpdateEndpoints([new(Primary, "replacement")]);
        Assert.Equal(0, Assert.Single(pool.Endpoints).InFlight);
        Assert.False(selector.TryAcquire(default, out _, out var busy));
        Assert.Equal(LoadBalancingDecisionReason.PoolSaturated, busy.Reason);
        Assert.False(actualDrain.IsCompleted);

        // Concurrent callers dispose the same old lease. Only one may publish a release.
        await Task.WhenAll(Task.Run(old.Dispose, Cancellation), Task.Run(old.Dispose, Cancellation));
        Assert.True(await actualDrain);
        using var replacement = Acquire(selector, default);
        Assert.Equal("replacement", replacement.Endpoint);
        Assert.Equal(0, old.State.InFlight);
        old.Dispose();
        Assert.False(selector.TryAcquire(default, out _, out _));
    }

    [Fact]
    public async Task CancelingDrainWaitKeepsTheLeaseAndDisposalReleasesBothCountsExactlyOnce() {
        // Not a contention test: each round proves a cancelled local drain wait owns no release,
        // while the lease disposal returns both the endpoint and the aggregate pool count once.
        for(int round = 0; round < 50; round++) {
            var pool = new EndpointPool<string>([new(Primary, "primary-worker"), new(Secondary, "secondary-worker")],
                new EndpointPoolOptions { MaxInFlight = 1, DefaultEndpointMaxInFlight = 1 });
            var selector = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());
            var held = Acquire(selector, Target(Primary));
            using var canceled = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
            var wait = pool.DrainAsync(Primary, canceled.Token).AsTask();
            Assert.False(wait.IsCompleted);
            await canceled.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait);

            Assert.Equal(1, Assert.Single(pool.Endpoints, endpoint => endpoint.Id == Primary).InFlight);
            Assert.False(selector.TryAcquire(Target(Secondary), out var blocked, out var busy));
            Assert.Null(blocked);
            Assert.Equal(LoadBalancingDecisionReason.PoolSaturated, busy.Reason);

            held.Dispose();
            held.Dispose();
            Assert.All(pool.Endpoints, endpoint => Assert.Equal(0, endpoint.InFlight));
            using var afterRelease = Acquire(selector, Target(Secondary));
        }
    }

    [Fact]
    public void ExceptionBeforeOwnershipTransferCannotLeakEitherCapacityCounter() {
        Assert.ThrowsAny<ArgumentOutOfRangeException>(() => new EndpointPoolOptions { MaxInFlight = 0 });
        Assert.ThrowsAny<ArgumentOutOfRangeException>(() => new EndpointPoolOptions { DefaultEndpointMaxInFlight = -1 });
        var pool = new EndpointPool<string>([new(Primary, "worker")],
            new EndpointPoolOptions { MaxInFlight = 1, DefaultEndpointMaxInFlight = 1 });
        var broken = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>(),
            new LoadBalancerOptions<string> { TimeProvider = new ThrowingClock() });
        var healthy = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());
        Assert.Throws<InvalidOperationException>(() => broken.TryAcquire(default, out _));
        Assert.Equal(0, Assert.Single(pool.Endpoints).InFlight);
        using var lease = Acquire(healthy, default);
        Assert.Equal("worker", lease.Endpoint);
    }

    private static LoadBalancingContext Target(EndpointId id) => new() {
        Excluded = ImmutableHashSet.Create(id == Primary ? Secondary : Primary)
    };

    private static ILoadBalancerLease<string> Acquire(ILoadBalancer<string> selector, LoadBalancingContext context) =>
        selector.TryAcquire(context, out var lease) ? lease : throw new InvalidOperationException("No endpoint available.");

    private sealed class ThrowingClock : TimeProvider {
        public override long GetTimestamp() => throw new InvalidOperationException("Lease-clock test.");
    }
}
