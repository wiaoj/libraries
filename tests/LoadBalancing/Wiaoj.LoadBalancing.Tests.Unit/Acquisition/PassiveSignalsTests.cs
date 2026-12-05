using Wiaoj.LoadBalancing.Policies;
using Xunit;
using static Wiaoj.LoadBalancing.Tests.Unit.BalancerTestSupport;

namespace Wiaoj.LoadBalancing.Tests.Unit.Acquisition;

[Trait("Category", "Acquisition")]
public sealed class PassiveSignalsTests {
    [Fact]
    public void PassiveHealth_OnlyExplicitOutcomesAffectCooldownAndRecovery() {
        var clock = new ManualClock();
        var pool = new EndpointPool<string>([new(Id("a"), "first")], new EndpointPoolOptions {
            PassiveHealth = new() { FailureThreshold = 1, Cooldown = TimeSpan.FromSeconds(5) },
            TimeProvider = clock
        });
        var balancer = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());
        using var prior = Acquire(balancer);
        using(var failure = Acquire(balancer)) {
            var observations = Assert.IsAssignableFrom<IEndpointObservation>(failure);
            Assert.True(observations.TryRecord(EndpointObservation.BackendFailure));
            Assert.False(observations.TryRecord(EndpointObservation.Responded));
        }

        Assert.False(Assert.IsAssignableFrom<IEndpointObservation>(prior).TryRecord(EndpointObservation.Responded));
        prior.Dispose();
        Assert.False(balancer.TryAcquire(default, out _, out var cooling));
        Assert.Equal(1, cooling.Cooling);
        clock.Now = 5000;

        using(var unobserved = Acquire(balancer)) {
            Assert.False(balancer.TryAcquire(default, out _));
        }

        using var recovery = Acquire(balancer);
        Assert.True(Assert.IsAssignableFrom<IEndpointObservation>(recovery).TryRecord(EndpointObservation.Responded));
        using var normal = Acquire(balancer);
    }

    [Fact]
    public void PassiveHealth_OldFailureStreakExpiresWithoutAnotherFailure() {
        var clock = new ManualClock();
        var pool = new EndpointPool<string>([new(Id("a"), "first")], new EndpointPoolOptions {
            PassiveHealth = new() { FailureThreshold = 2, FailureWindow = TimeSpan.FromSeconds(1) },
            TimeProvider = clock
        });
        var balancer = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());
        void Fail() {
            using var lease = Acquire(balancer);
            Assert.True(Assert.IsAssignableFrom<IEndpointObservation>(lease).TryRecord(EndpointObservation.BackendFailure));
        }

        Fail();
        clock.Now = 1001;
        Fail();
        clock.Now = 1002;
        Fail();
        Assert.False(balancer.TryAcquire(default, out _, out var decision));
        Assert.Equal(1, decision.Cooling);
    }

    [Fact]
    public void Latency_UsesSuccessfulSamplesAndDecaysPreviousPeak() {
        var clock = new ManualClock();
        var pool = new EndpointPool<string>([new(Id("a"), "first")], new EndpointPoolOptions {
            TrackLatency = true, LatencyHalfLife = TimeSpan.FromSeconds(1), TimeProvider = clock
        });
        var balancer = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());
        var latency = Assert.IsAssignableFrom<IEndpointLatencyState>(Assert.Single(pool.Endpoints));
        Assert.False(latency.TryGetLatency(out _));

        using(var first = Acquire(balancer)) {
            clock.Now = 200;
            Assert.True(Assert.IsAssignableFrom<IEndpointObservation>(first).TryRecord(EndpointObservation.Responded));
        }

        using(var second = Acquire(balancer)) {
            clock.Now = 250;
            Assert.True(Assert.IsAssignableFrom<IEndpointObservation>(second).TryRecord(EndpointObservation.Responded));
        }

        using(var failed = Acquire(balancer)) {
            clock.Now = 1250;
            Assert.True(Assert.IsAssignableFrom<IEndpointObservation>(failed).TryRecord(EndpointObservation.BackendFailure));
        }

        using(var abandoned = Acquire(balancer)) {
        }

        Assert.True(latency.TryGetLatency(out var estimate));
        Assert.Equal(TimeSpan.FromMilliseconds(125), estimate);
    }

    [Fact]
    public void PeakEwma_UsesSuccessfulHeaderLatencyAndInflightCost() {
        var clock = new ManualClock();
        var pool = new EndpointPool<string>([new(Id("a"), "first"), new(Id("b"), "second")], new EndpointPoolOptions {
            TrackLatency = true, TimeProvider = clock
        });
        var policy = new LoadBalancer<string>(pool, new PeakEwmaPolicy<string>());
        Assert.Equal(Id("a"), policy.Preview(default).SelectedEndpointId);
        var roundRobin = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());
        using(var slower = Acquire(roundRobin)) {
            clock.Now = 100;
            Assert.True(Assert.IsAssignableFrom<IEndpointObservation>(slower).TryRecord(EndpointObservation.Responded));
        }

        using(var faster = Acquire(roundRobin)) {
            clock.Now = 160;
            Assert.True(Assert.IsAssignableFrom<IEndpointObservation>(faster).TryRecord(EndpointObservation.Responded));
        }

        Assert.Equal(Id("b"), policy.Preview(default).SelectedEndpointId);
        using var busy = Acquire(policy);
        Assert.Equal(Id("a"), policy.Preview(default).SelectedEndpointId);
    }

    [Fact]
    public async Task PassiveHealth_RejectsAcquisitionIfAnotherLeaseTripsCooldownDuringSelection() {
        var clock = new ManualClock();
        var pool = new EndpointPool<string>([new(Id("a"), "first")], new EndpointPoolOptions {
            PassiveHealth = new() { FailureThreshold = 1, Cooldown = TimeSpan.FromSeconds(5) },
            TimeProvider = clock
        });
        var normal = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());
        using var existing = Acquire(normal);
        using var releasePolicy = new ManualResetEventSlim();
        var enteredPolicy = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        var paused = new LoadBalancer<string>(pool, new PausedPolicy(enteredPolicy, releasePolicy, cancellation));

        var inProgress = Task.Run(() => {
            bool acquired = paused.TryAcquire(default, out var lease, out var decision);
            lease?.Dispose();
            return (acquired, decision);
        }, cancellation);

        try {
            await enteredPolicy.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellation);
            Assert.True(Assert.IsAssignableFrom<IEndpointObservation>(existing).TryRecord(EndpointObservation.BackendFailure));
        } finally {
            releasePolicy.Set();
        }

        var (acquired, decision) = await inProgress.WaitAsync(TimeSpan.FromSeconds(5), cancellation);
        Assert.False(acquired);
        Assert.Equal(LoadBalancingDecisionReason.SelectionBecameUnavailable, decision.Reason);
        Assert.True(decision.SelectedEndpointId.IsEmpty);
        Assert.Equal(1, decision.Cooling);
        Assert.Equal(1, Assert.Single(pool.Endpoints).InFlight);
        existing.Dispose();
        Assert.False(normal.TryAcquire(default, out _));
        clock.Now = 5000;
        using var recovery = Acquire(normal);
    }

    private sealed class PausedPolicy(
        TaskCompletionSource entered,
        ManualResetEventSlim release,
        CancellationToken cancellation) : ILoadBalancingPolicy<string> {
        public string Name => "Paused";

        public IEndpointState<string>? Select(
            ReadOnlySpan<IEndpointState<string>> candidates,
            in LoadBalancingContext context) {
            entered.TrySetResult();
            if(!release.Wait(TimeSpan.FromSeconds(5), cancellation))
                throw new TimeoutException("The test did not release policy selection.");
            return candidates[0];
        }
    }

    private sealed class ManualClock : TimeProvider {
        public override long TimestampFrequency => 1000;
        public long Now { get; set; }
        public override long GetTimestamp() => Now;
    }
}
