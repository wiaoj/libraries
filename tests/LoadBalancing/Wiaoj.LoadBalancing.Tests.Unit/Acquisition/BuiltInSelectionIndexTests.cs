using Wiaoj.LoadBalancing.Policies;
using Xunit;
using static Wiaoj.LoadBalancing.Tests.Unit.BalancerTestSupport;

namespace Wiaoj.LoadBalancing.Tests.Unit.Acquisition;

[Trait("Category", "Acquisition")]
public sealed class BuiltInSelectionIndexTests {
    [Theory]
    [InlineData(false, "allowed-b", "allowed-a")]
    [InlineData(true, "allowed-a", "allowed-b")]
    public async Task Acquire_UsesOnlyEligiblePositionsAndKeepsCompleteDiagnostics(
        bool powerOfTwo, string firstId, string secondId) {
        var clock = new ManualClock();
        var pool = new EndpointPool<string>([
            new(Id("disabled"), "disabled", isEnabled: false),
            new(Id("capacity"), "capacity") { MaxInFlight = 1 },
            new(Id("allowed-b"), "allowed-b"),
            new(Id("cooling"), "cooling"),
            new(Id("drain"), "drain"),
            new(Id("filtered"), "filtered"),
            new(Id("allowed-a"), "allowed-a")
        ], new EndpointPoolOptions {
            PassiveHealth = new() { FailureThreshold = 1, Cooldown = TimeSpan.FromMinutes(5) },
            TimeProvider = clock
        });
        var setup = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>(), new LoadBalancerOptions<string> {
            Filter = static (IEndpointState<string> candidate, in LoadBalancingContext context) =>
                candidate.Id.Value == context.SessionKey
        });

        using var saturated = Acquire(setup, new() { SessionKey = "capacity" });
        using var oldGeneration = Acquire(setup, new() { SessionKey = "cooling" });
        using(var failure = Acquire(setup, new() { SessionKey = "cooling" })) {
            var observation = Assert.IsAssignableFrom<IEndpointObservation>(failure);
            Assert.True(observation.TryRecord(EndpointObservation.BackendFailure));
        }
        Assert.True(await pool.DrainAsync(Id("drain"), TestContext.Current.CancellationToken));

        ILoadBalancingPolicy<string> policy = powerOfTwo
            ? new PowerOfTwoChoicesPolicy<string>() : new RoundRobinPolicy<string>();
        var selector = new LoadBalancer<string>(pool, policy, new LoadBalancerOptions<string> {
            Filter = static (IEndpointState<string> candidate, in LoadBalancingContext context) =>
                candidate.Id.Value != "filtered" &&
                (context.SessionKey is null || candidate.Id.Value == context.SessionKey)
        });

        Assert.True(selector.TryAcquire(default, out var first, out var decision));
        using var firstLease = first;
        Assert.Equal(new LoadBalancingDecision(LoadBalancingDecisionReason.Selected, Id(firstId), 2, 1, 1, 1, 1, 1), decision);
        Assert.Equal(Id(firstId), firstLease.EndpointId);
        Assert.Equal(1, firstLease.State.InFlight);

        Assert.True(selector.TryAcquire(default, out var second, out decision));
        using var secondLease = second;
        Assert.Equal(new LoadBalancingDecision(LoadBalancingDecisionReason.Selected, Id(secondId), 2, 1, 1, 1, 1, 1), decision);
        Assert.Equal(Id(secondId), secondLease.EndpointId);
        Assert.Equal(1, secondLease.State.InFlight);
        Assert.False(Assert.IsAssignableFrom<IEndpointObservation>(oldGeneration).TryRecord(EndpointObservation.Responded));

        firstLease.Dispose();
        secondLease.Dispose();
        Assert.Equal(new[] { 0, 1, 0, 1, 0, 0, 0 }, pool.Endpoints.Select(endpoint => endpoint.InFlight));

        oldGeneration.Dispose();
        clock.Timestamp = 300_000;
        using var recovery = Acquire(selector, new() { SessionKey = "cooling" });
        Assert.Equal(Id("cooling"), recovery.EndpointId);
        Assert.True(Assert.IsAssignableFrom<IEndpointObservation>(recovery).TryRecord(EndpointObservation.Responded));
        Assert.Equal(1, recovery.State.InFlight);
    }

    private sealed class ManualClock : TimeProvider {
        public override long TimestampFrequency => 1000;
        public long Timestamp { get; set; }
        public override long GetTimestamp() => Timestamp;
    }
}
