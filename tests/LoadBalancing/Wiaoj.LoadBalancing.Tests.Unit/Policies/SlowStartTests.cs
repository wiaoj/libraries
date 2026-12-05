using Wiaoj.LoadBalancing.Policies;
using Wiaoj.Primitives;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.Unit.Policies;

[Trait("Category", "Policies")]
public sealed class SlowStartTests {
    private static readonly EndpointId Stable = EndpointId.From("stable");
    private static readonly EndpointId Warming = EndpointId.From("warming");
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(10);

    [Fact]
    public void InitialWeightRejectsZeroAndAcceptsOneHundredPercent() {
        Assert.Equal("initialWeight", Assert.Throws<ArgumentOutOfRangeException>(() =>
            new SlowStartOptions(Window, default)).ParamName);
        Assert.Equal("initialWeight", Assert.Throws<ArgumentOutOfRangeException>(() =>
            new SlowStartOptions(Window, Percentage.Zero)).ParamName);
        Assert.Equal(Percentage.Full, new SlowStartOptions(Window, Percentage.Full).InitialWeight);
    }

    [Theory]
    [InlineData(-0.01)]
    [InlineData(1.01)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void InvalidRawValuesCannotBecomeAnInitialWeight(double raw) {
        Assert.ThrowsAny<ArgumentOutOfRangeException>(() =>
            new SlowStartOptions(Window, Percentage.FromDouble(raw)));
    }

    [Fact]
    public void SubOnePercentInitialWeightSurvivesTypedConfiguration() {
        var clock = new ManualTime();
        EndpointDefinition<string> stable = new(Stable, "stable");
        EndpointDefinition<string> warming = new(Warming, "warm");
        Percentage halfPercent = Percentage.FromDouble(0.005);
        var slowStart = new SlowStartOptions(Window, halfPercent);
        Assert.Equal(halfPercent, slowStart.InitialWeight);
        var pool = new EndpointPool<string>([stable], new EndpointPoolOptions { TimeProvider = clock, SlowStart = slowStart });
        clock.Advance(Window);
        pool.UpdateEndpoints([stable, warming]);
        var balancer = CreateBalancer(pool);
        int newcomerSelections = 0;
        for(int i = 0; i < 1024; i++) {
            using var lease = Acquire(balancer);
            if(lease.EndpointId == Warming)
                newcomerSelections++;
        }
        Assert.InRange(newcomerSelections, 4, 6);
    }

    [Fact]
    public void DurationMustBePositiveAndNoLongerThanOneDay() {
        Assert.ThrowsAny<ArgumentOutOfRangeException>(() => new SlowStartOptions(TimeSpan.Zero, Percentage.FromInt(25)));
        Assert.ThrowsAny<ArgumentOutOfRangeException>(() => new SlowStartOptions(TimeSpan.FromDays(1).Add(TimeSpan.FromTicks(1)), Percentage.FromInt(25)));
        Assert.Equal(TimeSpan.FromDays(1), new SlowStartOptions(TimeSpan.FromDays(1), Percentage.Full).Duration);
    }

    [Theory]
    [InlineData(1, 1, 24, 46, 60)]
    [InlineData(2, 4, 40, 67, 80)]
    [InlineData(int.MaxValue, int.MaxValue, 24, 46, 60)]
    public void ConfiguredWeightsRampLinearlyAfterAnEqualRefresh(int stableWeight, int warmingWeight,
        int initial, int midpoint, int full) {
        var clock = new ManualTime();
        var stable = new EndpointDefinition<string>(Stable, "stable", stableWeight);
        var warming = new EndpointDefinition<string>(Warming, "warm", warmingWeight);
        var pool = new EndpointPool<string>([stable], Options(clock));
        var balancer = CreateBalancer(pool);
        clock.Advance(Window);
        pool.UpdateEndpoints([stable, warming]);
        AssertShare(balancer, initial);
        clock.Advance(Window / 2);
        string equalEndpoint = new(warming.Endpoint.ToCharArray());
        pool.UpdateEndpoints([stable, warming with { Endpoint = equalEndpoint }]);
        AssertShare(balancer, midpoint);
        clock.Advance(Window / 2);
        AssertShare(balancer, full);
        clock.Advance(Window);
        AssertShare(balancer, full);
        Assert.Equal(warmingWeight, balancer.Endpoints[1].Weight);
    }

    [Fact]
    public void DefaultAndNonWeightedPoliciesIgnoreWarmup() {
        EndpointDefinition<string> stable = new(Stable, "stable");
        EndpointDefinition<string> warming = new(Warming, "warm");
        var normal = new EndpointPool<string>([stable]);
        normal.UpdateEndpoints([stable, warming]);
        AssertShare(CreateBalancer(normal), 60);

        var clock = new ManualTime();
        var enabled = new EndpointPool<string>([stable], Options(clock));
        var roundRobin = new LoadBalancer<string>(enabled, new RoundRobinPolicy<string>());
        clock.Advance(Window);
        enabled.UpdateEndpoints([stable, warming]);
        AssertShare(roundRobin, 60);
        Assert.Equal(LoadBalancingDecisionReason.PreviewUnsupported, CreateBalancer(enabled).Preview(default).Reason);
    }

    [Fact]
    public async Task DrainCancellationDoesNotUndrainAndSaturationDoesNotRestartWarmup() {
        var clock = new ManualTime();
        EndpointDefinition<string> stable = new(Stable, "stable");
        EndpointDefinition<string> warming = new(Warming, "warm") { MaxInFlight = 1 };
        var pool = new EndpointPool<string>([stable, warming], Options(clock));
        var balancer = CreateBalancer(pool);
        var specific = SelectWarmingOnly(pool);
        clock.Advance(Window);
        using(var held = Acquire(specific)) {
            Assert.False(specific.TryAcquire(default, out _, out var saturated));
            Assert.Equal(1, saturated.Saturated);
        }
        AssertShare(balancer, 60);

        using(var held = Acquire(specific)) {
            using var wait = new CancellationTokenSource();
            var drain = pool.DrainAsync(Warming, wait.Token).AsTask();
            wait.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => drain);
            Assert.False(specific.TryAcquire(default, out _, out var draining));
            Assert.Equal(1, draining.Draining);
        }
        Assert.True(pool.SetEnabled(Warming, true));
        AssertShare(balancer, 24);
        clock.Advance(Window);
        AssertShare(balancer, 60);

        Assert.True(pool.SetEnabled(Warming, false));
        Assert.False(specific.TryAcquire(default, out _));
        Assert.True(pool.SetEnabled(Warming, true));
        AssertShare(balancer, 24);
    }

    [Fact]
    public void ActiveReadinessAndPassiveRecoveryKeepTheirAdmissionBoundaries() {
        var clock = new ManualTime();
        TimeSpan cooldown = TimeSpan.FromSeconds(3);
        EndpointDefinition<string> stable = new(Stable, "stable");
        EndpointDefinition<string> warming = new(Warming, "warm");
        var pool = new EndpointPool<string>([stable, warming], new EndpointPoolOptions {
            TimeProvider = clock,
            SlowStart = new(Window, Percentage.FromInt(25)),
            RequireActiveReadiness = true,
            PassiveHealth = new() { FailureThreshold = 1, Cooldown = cooldown }
        });
        var balancer = CreateBalancer(pool);
        var specific = SelectWarmingOnly(pool);
        using var readiness = pool.StartReadinessMonitor();
        Assert.False(balancer.TryAcquire(default, out _, out var unready));
        Assert.Equal(2, unready.Unready);
        Probe(stable: true, warming: false);
        clock.Advance(Window);
        Probe(stable: true, warming: true);
        AssertShare(balancer, 24);
        clock.Advance(Window / 2);
        Probe(stable: true, warming: true);
        AssertShare(balancer, 46);
        clock.Advance(Window / 2);

        using(var stale = Acquire(specific))
        using(var failed = Acquire(specific)) {
            Assert.True(Observe(failed, EndpointObservation.BackendFailure));
            Assert.False(Observe(stale, EndpointObservation.Responded));
        }
        Assert.False(specific.TryAcquire(default, out _, out var cooling));
        Assert.Equal(1, cooling.Cooling);
        clock.Advance(cooldown);
        Assert.False(specific.TryAcquire(default, out _, out unready));
        Assert.Equal(1, unready.Unready);
        Probe(stable: true, warming: true);
        using(var recovery = Acquire(specific)) {
            Assert.False(specific.TryAcquire(default, out _, out cooling));
            Assert.Equal(1, cooling.Cooling);
            // The elapsed cooldown and active readiness alone do not start the recovered ramp.
            clock.Advance(Window);
            Assert.True(Observe(recovery, EndpointObservation.Responded));
        }
        AssertShare(balancer, 24);
        clock.Advance(Window);
        AssertShare(balancer, 60);
        Probe(stable: true, warming: false);
        Assert.False(specific.TryAcquire(default, out _));
        Probe(stable: true, warming: true);
        AssertShare(balancer, 24);

        void Probe(bool stable, bool warming) {
            readiness.BeginRound();
            while(readiness.TryBeginProbe(out var ticket))
                Assert.True(readiness.CompleteProbe(ticket, ticket.Endpoint == "stable" ? stable : warming));
        }
    }

    [Fact]
    public void AReplacementStartsFreshAndAnOldLeaseCannotResetIt() {
        var clock = new ManualTime();
        EndpointDefinition<string> stable = new(Stable, "stable");
        EndpointDefinition<string> warming = new(Warming, "old");
        var pool = new EndpointPool<string>([stable, warming], new EndpointPoolOptions {
            TimeProvider = clock, SlowStart = new(Window, Percentage.FromInt(25)),
            PassiveHealth = new() { FailureThreshold = 1 }
        });
        var balancer = CreateBalancer(pool);
        var specific = SelectWarmingOnly(pool);
        clock.Advance(Window);
        using var old = Acquire(specific);
        pool.UpdateEndpoints([stable, warming with { Endpoint = "replacement" }]);
        clock.Advance(Window / 2);
        Assert.True(Observe(old, EndpointObservation.BackendFailure));
        AssertShare(balancer, 46);
        using var next = Acquire(specific);
        Assert.Equal("replacement", next.Endpoint);
    }

    private static ILoadBalancerLease<string> Acquire(LoadBalancer<string> balancer) {
        Assert.True(balancer.TryAcquire(default, out var lease));
        return lease;
    }

    private static bool Observe(ILoadBalancerLease<string> lease, EndpointObservation observation) =>
        Assert.IsAssignableFrom<IEndpointObservation>(lease).TryRecord(observation);

    private static void AssertShare(LoadBalancer<string> balancer, int expected) {
        int count = 0;
        for(int i = 0; i < 120; i++) {
            using var lease = Acquire(balancer);
            if(lease.EndpointId == Warming)
                count++;
        }
        Assert.InRange(count, expected - 1, expected + 1);
    }

    private static LoadBalancer<string> CreateBalancer(EndpointPool<string> pool) =>
        new(pool, new SmoothWeightedRoundRobinPolicy<string>());

    private static LoadBalancer<string> SelectWarmingOnly(EndpointPool<string> pool) =>
        new(pool, new RoundRobinPolicy<string>(), new LoadBalancerOptions<string> {
            Filter = static (IEndpointState<string> endpoint, in LoadBalancingContext _) => endpoint.Id == Warming
        });

    private static EndpointPoolOptions Options(TimeProvider clock) =>
        new() { TimeProvider = clock, SlowStart = new(Window, Percentage.FromInt(25)) };

    private sealed class ManualTime : TimeProvider {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public void Advance(TimeSpan amount) => _ticks += amount.Ticks;
    }
}
