using Wiaoj.LoadBalancing.Policies;
using Xunit;
using static Wiaoj.LoadBalancing.Tests.Unit.BalancerTestSupport;

namespace Wiaoj.LoadBalancing.Tests.Unit.Policies;

[Trait("Category", "Policies")]
public sealed class BalancingPolicyTests {
    [Fact]
    public void RoundRobin_RepeatsEndpointsInOrder() {
        LoadBalancer<string> balancer = new(
            [new(Id("a"), "first"), new(Id("b"), "second"), new(Id("c"), "third")],
            new RoundRobinPolicy<string>());

        string[] selections = Enumerable.Range(0, 300).Select(_ => {
            using ILoadBalancerLease<string> lease = Acquire(balancer);
            return lease.EndpointId.Value;
        }).ToArray();

        Assert.Equal(new[] { "a", "b", "c" }, selections[..3]);
        Assert.Equal(Enumerable.Range(0, selections.Length).Select(i => new[] { "a", "b", "c" }[i % 3]), selections);
        Assert.All(balancer.Endpoints, endpoint => Assert.Equal(0, endpoint.InFlight));
    }

    [Theory]
    [InlineData(5, 3, 2)]
    [InlineData(int.MaxValue, int.MaxValue, int.MaxValue)]
    public void SmoothWeightedRoundRobin_UsesExpectedRatioWithoutOverflow(int a, int b, int c) {
        LoadBalancer<string> balancer = new(
            [new(Id("a"), "first", a), new(Id("b"), "second", b), new(Id("c"), "third", c)],
            new SmoothWeightedRoundRobinPolicy<string>());
        Dictionary<string, int> counts = new() { ["a"] = 0, ["b"] = 0, ["c"] = 0 };

        for (int i = 0; i < 300; i++) {
            using ILoadBalancerLease<string> lease = Acquire(balancer);
            counts[lease.EndpointId.Value]++;
        }

        if (a == int.MaxValue) {
            Assert.Equal((100, 100, 100), (counts["a"], counts["b"], counts["c"]));
        } else {
            Assert.Equal((150, 90, 60), (counts["a"], counts["b"], counts["c"]));
        }
    }

    [Fact]
    public void LeastInFlight_SelectsUnoccupiedEndpoint() {
        LoadBalancer<string> balancer = new(
            [new(Id("a"), "first"), new(Id("b"), "second")],
            new LeastInFlightPolicy<string>());

        using ILoadBalancerLease<string> first = Acquire(balancer);
        using ILoadBalancerLease<string> second = Acquire(balancer);
        Assert.NotEqual(first.EndpointId, second.EndpointId);
        first.Complete();

        using ILoadBalancerLease<string> third = Acquire(balancer);
        Assert.Equal(first.EndpointId, third.EndpointId);
    }
}
