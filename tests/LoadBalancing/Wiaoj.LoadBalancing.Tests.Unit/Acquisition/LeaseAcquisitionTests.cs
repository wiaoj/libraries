using Wiaoj.LoadBalancing.Policies;
using Xunit;
using static Wiaoj.LoadBalancing.Tests.Unit.BalancerTestSupport;

namespace Wiaoj.LoadBalancing.Tests.Unit.Acquisition;

[Trait("Category", "Acquisition")]
public sealed class LeaseAcquisitionTests {
    [Fact]
    public void Acquire_ExcludesDisabledAndFilteredEndpoints() {
        EndpointPool<string> pool = new([new(Id("a"), "first", isEnabled: false), new(Id("b"), "second")]);
        var balancer = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>(),
            new LoadBalancerOptions<string> {
                Filter = static (IEndpointState<string> candidate, in LoadBalancingContext context) =>
                    candidate.Id.Value == context.SessionKey
            });

        Assert.False(balancer.TryAcquire(new() { SessionKey = "a" }, out ILoadBalancerLease<string>? disabled));
        Assert.Null(disabled);
        Assert.False(balancer.TryAcquire(default, out ILoadBalancerLease<string>? filtered));
        Assert.Null(filtered);
        Assert.True(pool.SetEnabled(Id("a"), true));
        using ILoadBalancerLease<string> enabled = Acquire(balancer, new() { SessionKey = "a" });
        Assert.Equal(Id("a"), enabled.EndpointId);
    }

    [Fact]
    public void Acquire_ReturnsFalseForEmptyConfiguration() {
        LoadBalancer<string> balancer = new([], new RoundRobinPolicy<string>());

        Assert.False(balancer.TryAcquire(default, out ILoadBalancerLease<string>? lease));
        Assert.Null(lease);
    }

    [Fact]
    public void Acquire_RejectsForeignStateEvenWhenTheIdMatches() {
        LoadBalancer<string> foreign = new([new(Id("a"), "foreign")], new RoundRobinPolicy<string>());
        LoadBalancer<string> balancer = new(
            [new(Id("a"), "own")],
            new FixedSelectionPolicy(foreign.Endpoints[0]));

        Assert.False(balancer.TryAcquire(default, out ILoadBalancerLease<string>? lease, out var decision));
        Assert.Null(lease);
        Assert.Equal(LoadBalancingDecisionReason.InvalidPolicySelection, decision.Reason);
        Assert.Equal(0, foreign.Endpoints[0].InFlight);
        Assert.Equal(0, balancer.Endpoints[0].InFlight);
    }

    [Fact]
    public void Acquire_RejectsAnInstanceFromThePoolThatWasNotEligible() {
        var pool = new EndpointPool<string>([new(Id("a"), "allowed"), new(Id("b"), "filtered")]);
        var balancer = new LoadBalancer<string>(pool, new FixedSelectionPolicy(pool.Endpoints[1]),
            new() { Filter = static (IEndpointState<string> candidate, in LoadBalancingContext _) => candidate.Endpoint == "allowed" });

        Assert.False(balancer.TryAcquire(default, out var lease, out var decision));
        Assert.Null(lease);
        Assert.Equal(LoadBalancingDecisionReason.InvalidPolicySelection, decision.Reason);
        Assert.Equal(1, decision.Eligible);
        Assert.Equal(1, decision.Filtered);
        Assert.All(pool.Endpoints, endpoint => Assert.Equal(0, endpoint.InFlight));
    }

    [Fact]
    public void LeastInFlight_ObservesRoundRobinReservationOnTheSamePool() {
        EndpointPool<string> pool = new([new(Id("a"), "first"), new(Id("b"), "second")]);
        ILoadBalancer<string> roundRobin = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());
        ILoadBalancer<string> least = new LoadBalancer<string>(pool, new LeastInFlightPolicy<string>());

        using ILoadBalancerLease<string> held = Acquire(roundRobin);
        Assert.Equal(Id("a"), held.EndpointId);

        using ILoadBalancerLease<string> next = Acquire(least);
        Assert.Equal(Id("b"), next.EndpointId);
        Assert.Equal(new[] { 1, 1 }, pool.Endpoints.Select(endpoint => endpoint.InFlight));
    }

    [Fact]
    public async Task LeastInFlight_BalancesConcurrentReservationsAcrossSelectorsAndReleasesEachExactlyOnce() {
        EndpointPool<string> pool = new([new(Id("a"), "first"), new(Id("b"), "second")]);
        ILoadBalancer<string>[] selectors = [
            new LoadBalancer<string>(pool, new LeastInFlightPolicy<string>()),
            new LoadBalancer<string>(pool, new LeastInFlightPolicy<string>())
        ];
        ILoadBalancerLease<string>[] leases = await Task.WhenAll(
            Enumerable.Range(0, 64).Select(i => Task.Run(() => Acquire(selectors[i % selectors.Length]))));

        try {
            Assert.All(pool.Endpoints, endpoint => Assert.Equal(32, endpoint.InFlight));

            await Task.WhenAll(leases.SelectMany(lease => new[] {
                Task.Run(() => lease.Complete()),
                Task.Run(() => lease.Complete()),
                Task.Run(() => { lease.Dispose(); return TimeSpan.Zero; })
            }));

            Assert.All(pool.Endpoints, endpoint => Assert.Equal(0, endpoint.InFlight));
        } finally {
            foreach (ILoadBalancerLease<string> lease in leases)
                lease.Dispose();
        }
    }

    [Fact]
    public async Task ConcurrentSelectors_CannotBothReserveAnIdleOnlyEndpoint() {
        EndpointPool<string> pool = new([new(Id("a"), "first")]);
        static bool Idle(IEndpointState<string> endpoint, in LoadBalancingContext _) => endpoint.InFlight == 0;
        var options = new LoadBalancerOptions<string> { Filter = Idle };
        ILoadBalancer<string>[] selectors = [
            new LoadBalancer<string>(pool, new RoundRobinPolicy<string>(), options),
            new LoadBalancer<string>(pool, new LeastInFlightPolicy<string>(), options)
        ];

        TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<ILoadBalancerLease<string>?>[] racing = Enumerable.Range(0, 64).Select(i => Task.Run(async () => {
            await start.Task;
            selectors[i % selectors.Length].TryAcquire(default, out ILoadBalancerLease<string>? lease);
            return lease;
        })).ToArray();

        start.SetResult();
        ILoadBalancerLease<string>?[] held = await Task.WhenAll(racing);
        try {
            Assert.Single(held.OfType<ILoadBalancerLease<string>>());
            Assert.Equal(1, Assert.Single(pool.Endpoints).InFlight);
        } finally {
            foreach(ILoadBalancerLease<string>? lease in held)
                lease?.Dispose();
        }

        Assert.Equal(0, Assert.Single(pool.Endpoints).InFlight);
    }

    [Fact]
    public void Complete_UsesConfiguredClockAndDisposesOnlyOnce() {
        var clock = new ManualTimeProvider();
        var options = new LoadBalancerOptions<string> { TimeProvider = clock };
        var balancer = new LoadBalancer<string>([new(Id("a"), "first")], new RoundRobinPolicy<string>(), options);
        using ILoadBalancerLease<string> lease = Acquire(balancer);
        clock.Timestamp = 250;

        Assert.Equal(TimeSpan.FromMilliseconds(250), lease.Complete());
        Assert.Equal(TimeSpan.FromMilliseconds(250), lease.Complete());
        lease.Dispose();
        Assert.Equal(0, Assert.Single(balancer.Endpoints).InFlight);
    }

    private sealed class ManualTimeProvider : TimeProvider {
        public override long TimestampFrequency => 1000;
        public long Timestamp { get; set; }
        public override long GetTimestamp() => Timestamp;
    }

    private sealed class FixedSelectionPolicy(IEndpointState<string> selected) : ILoadBalancingPolicy<string> {
        public string Name => "FixedSelection";

        public IEndpointState<string>? Select(
            ReadOnlySpan<IEndpointState<string>> eligibleCandidates,
            in LoadBalancingContext context) => selected;
    }
}
