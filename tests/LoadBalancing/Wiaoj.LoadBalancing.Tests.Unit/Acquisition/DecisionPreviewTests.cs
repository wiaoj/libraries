using Wiaoj.LoadBalancing.Policies;
using Xunit;
using static Wiaoj.LoadBalancing.Tests.Unit.BalancerTestSupport;

namespace Wiaoj.LoadBalancing.Tests.Unit.Acquisition;

[Trait("Category", "Acquisition")]
public sealed class DecisionPreviewTests {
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
