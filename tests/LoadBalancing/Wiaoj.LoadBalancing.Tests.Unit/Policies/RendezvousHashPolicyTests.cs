using Wiaoj.LoadBalancing.Policies;
using Xunit;
using static Wiaoj.LoadBalancing.Tests.Unit.BalancerTestSupport;

namespace Wiaoj.LoadBalancing.Tests.Unit.Policies;

[Trait("Category", "Policies")]
public sealed class RendezvousHashPolicyTests {
    [Fact]
    public void Selection_IsStableAcrossReorderAndOnlyAffectedKeysMoveWhenMembershipChanges() {
        EndpointDefinition<string>[] original = [new(Id("a"), "first"), new(Id("b"), "second"), new(Id("c"), "third")];
        var pool = new EndpointPool<string>(original);
        var balancer = new LoadBalancer<string>(pool, new RendezvousHashPolicy<string>());
        EndpointId Select(int key) {
            using var lease = Acquire(balancer, new() { SessionKey = $"key-{key}" });
            return lease.EndpointId;
        }

        EndpointId[] before = Enumerable.Range(0, 300).Select(Select).ToArray();
        Assert.Equal(before, Enumerable.Range(0, before.Length).Select(Select));
        pool.UpdateEndpoints(original.Reverse());
        Assert.Equal(before, Enumerable.Range(0, before.Length).Select(Select));

        EndpointId added = Id("d");
        pool.UpdateEndpoints([..original, new(added, "fourth")]);
        EndpointId[] expanded = Enumerable.Range(0, before.Length).Select(Select).ToArray();
        Assert.Contains(added, expanded);
        for(int i = 0; i < expanded.Length; i++)
            Assert.True(expanded[i] == added || expanded[i] == before[i]);

        EndpointId removed = original[1].Id;
        pool.UpdateEndpoints(original.Where(item => item.Id != removed));
        Assert.Contains(removed, before);
        for(int i = 0; i < before.Length; i++) {
            EndpointId after = Select(i);
            Assert.NotEqual(removed, after);
            if(before[i] != removed)
                Assert.Equal(before[i], after);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void BlankSessionKey_UsesRoundRobinFallback(string? key) {
        var balancer = new LoadBalancer<string>([new(Id("a"), "first"), new(Id("b"), "second")],
            new RendezvousHashPolicy<string>());
        using var first = Acquire(balancer, new() { SessionKey = key });
        using var second = Acquire(balancer, new() { SessionKey = key });
        Assert.Equal(Id("a"), first.EndpointId);
        Assert.Equal(Id("b"), second.EndpointId);
    }
}
