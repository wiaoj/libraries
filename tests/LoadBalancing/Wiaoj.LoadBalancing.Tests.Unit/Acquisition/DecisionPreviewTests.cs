using System.Collections.Immutable;
using Wiaoj.LoadBalancing.Policies;
using Xunit;
using static Wiaoj.LoadBalancing.Tests.Unit.BalancerTestSupport;

namespace Wiaoj.LoadBalancing.Tests.Unit.Acquisition;

[Trait("Category", "Acquisition")]
public sealed class DecisionPreviewTests {
    [Fact]
    public void DiagnosticsDistinguishEmptyPoolsFromCallerExcludedRegistrations() {
        EndpointId first = Id("first"), second = Id("second");
        LoadBalancingContext context = new() {
            SessionKey = "session",
            Excluded = ImmutableHashSet.Create(first, second, Id("not-registered"))
        };
        ILoadBalancerDiagnostics<string> empty = new LoadBalancer<string>([], new RendezvousHashPolicy<string>());
        Assert.False(empty.TryAcquire(context, out var missing, out var noBackends));
        Assert.Null(missing);
        Assert.Equal(LoadBalancingDecisionReason.NoBackends, noBackends.Reason);
        Assert.Equal(0, noBackends.Excluded);
        Assert.Equal(noBackends, empty.Preview(context));

        ILoadBalancerDiagnostics<string> populated = new LoadBalancer<string>(
            [new(first, "first", isEnabled: false), new(second, "second")], new RendezvousHashPolicy<string>());
        Assert.False(populated.TryAcquire(context, out var excluded, out var allExcluded));
        Assert.Null(excluded);
        Assert.Equal(LoadBalancingDecisionReason.NoEligibleBackends, allExcluded.Reason);
        Assert.Equal(0, allExcluded.Eligible);
        Assert.Equal(2, allExcluded.Excluded);
        Assert.Equal(0, allExcluded.Disabled);
        Assert.Equal(allExcluded, populated.Preview(context));
    }

    [Fact]
    public void CallerExclusionsAreCountedOnceAlongsideOtherEligibilityAndInternalFallback() {
        EndpointId excluded = Id("excluded"), disabled = Id("disabled"), capacity = Id("capacity"),
            filtered = Id("filtered"), available = Id("available");
        EndpointPool<string> pool = new([
            new(excluded, "excluded", isEnabled: false), new(disabled, "disabled", isEnabled: false),
            new(capacity, "capacity") { MaxInFlight = 1 }, new(filtered, "filtered"), new(available, "available")
        ]);
        using var held = Acquire(new LoadBalancer<string>(pool, new RoundRobinPolicy<string>()));
        Assert.Equal(capacity, held.EndpointId);
        var selector = new LoadBalancer<string>(pool, new RendezvousHashPolicy<string>(), new() {
            Filter = (IEndpointState<string> candidate, in LoadBalancingContext _) => candidate.Id != filtered
        });
        LoadBalancingContext context = new() {
            SessionKey = "session", Excluded = ImmutableHashSet.Create(excluded, Id("not-registered"))
        };
        Assert.True(selector.TryAcquire(context, out var lease, out var decision));
        using(lease) {
            Assert.Equal(available, lease.EndpointId);
            Assert.Equal(1, decision.Eligible);
            Assert.Equal(1, decision.Excluded);
            Assert.Equal(1, decision.Disabled);
            Assert.Equal(1, decision.Saturated);
            Assert.Equal(1, decision.Filtered);
        }

        Assert.False(selector.TryAcquireFromSnapshot(context, selector.CaptureSelectionSnapshot(),
            new HashSet<EndpointId> { excluded, available }, out var fallback, out var unavailable));
        Assert.Null(fallback);
        Assert.Equal(LoadBalancingDecisionReason.NoEligibleBackends, unavailable.Reason);
        Assert.Equal(1, unavailable.Excluded);
        Assert.Equal(1, unavailable.Disabled);
        Assert.Equal(1, unavailable.Saturated);
        Assert.Equal(1, unavailable.Filtered);
    }

    [Fact]
    public void ContextExclusionsApplyToDiagnosticsAndSupportedPreviewWithoutChangingTheSet() {
        EndpointId first = Id("a"), second = Id("b");
        EndpointPool<string> pool = new([new(first, "first"), new(second, "second") { MaxInFlight = 1 }]);
        ILoadBalancerDiagnostics<string> selector = new LoadBalancer<string>(pool, new RendezvousHashPolicy<string>());
        ImmutableHashSet<EndpointId> excluded = ImmutableHashSet.Create(first);
        LoadBalancingContext context = new() { SessionKey = "session", Excluded = excluded };

        var preview = selector.Preview(context);
        Assert.Equal(LoadBalancingDecisionReason.Selected, preview.Reason);
        Assert.Equal(second, preview.SelectedEndpointId);
        Assert.Equal(1, preview.Eligible);
        Assert.Equal(1, preview.Excluded);
        Assert.Equal(preview, selector.Preview(context));
        Assert.All(pool.Endpoints, endpoint => Assert.Equal(0, endpoint.InFlight));
        Assert.True(selector.TryAcquire(context, out var lease, out var actual));
        using(lease) {
            Assert.Equal(preview, actual);
            Assert.Equal(second, lease.EndpointId);
            Assert.Equal(LoadBalancingDecisionReason.NoEligibleBackends, selector.Preview(context).Reason);
            Assert.False(selector.TryAcquire(context, out _, out var saturated));
            Assert.Equal(0, saturated.Eligible);
            Assert.Equal(1, saturated.Excluded);
        }
        Assert.Equal(first, Assert.Single(excluded));
        Assert.Equal(2, selector.Preview(new() { SessionKey = "session" }).Eligible);
        excluded = excluded.Add(second);
        context = new() { SessionKey = "session", Excluded = excluded };
        Assert.Equal(LoadBalancingDecisionReason.NoEligibleBackends, selector.Preview(context).Reason);
        Assert.False(selector.TryAcquire(context, out var none, out var unavailable));
        Assert.Null(none);
        Assert.Equal(LoadBalancingDecisionReason.NoEligibleBackends, unavailable.Reason);
        Assert.Equal(2, unavailable.Excluded);

        var filtered = new LoadBalancer<string>(pool, new RendezvousHashPolicy<string>(),
            new() { Filter = static (IEndpointState<string> _, in LoadBalancingContext _) => true });
        Assert.Equal(LoadBalancingDecisionReason.PreviewUnsupported, filtered.Preview(context).Reason);
        Assert.Equal(LoadBalancingDecisionReason.PreviewUnsupported,
            new LoadBalancer<string>(pool, new RoundRobinPolicy<string>()).Preview(context).Reason);
    }

    [Fact]
    public async Task Preview_IsReadOnlyAndSeparatesCandidateRejectionReasons() {
        var pool = new EndpointPool<string>([
            new(Id("a"), "first") { MaxInFlight = 1 },
            new(Id("b"), "second", isEnabled: false),
            new(Id("c"), "third"),
            new(Id("d"), "fourth")
        ]);
        var roundRobin = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());
        using var saturated = Acquire(roundRobin);
        Assert.True(await pool.DrainAsync(Id("c"), TestContext.Current.CancellationToken));
        var keyed = new LoadBalancer<string>(pool, new RendezvousHashPolicy<string>());
        LoadBalancingContext key = new() { SessionKey = "private-example-key" };

        var preview = keyed.Preview(in key);
        Assert.Equal(new LoadBalancingDecision(LoadBalancingDecisionReason.Selected, Id("d"), 1, 1, 1, 1, 0, 0), preview);
        Assert.Equal(preview, keyed.Preview(in key));
        Assert.Equal(0, pool.Endpoints[3].InFlight);
        Assert.Equal(LoadBalancingDecisionReason.PreviewUnsupported, keyed.Preview(default).Reason);
        Assert.Equal(LoadBalancingDecisionReason.PreviewUnsupported, roundRobin.Preview(default).Reason);

        Assert.True(keyed.TryAcquire(in key, out var actual, out var decision));
        using var lease = actual;
        Assert.Equal(preview, decision);
        Assert.Equal(Id("d"), lease.EndpointId);
    }
}
