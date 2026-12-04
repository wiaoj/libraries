using Wiaoj.LoadBalancing.Policies;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.Unit.Policies;

[Trait("Category", "Policies")]
public sealed class PublicPolicyExtensionTests {
    [Fact]
    public void AnAssemblyOutsideCoreCanObserveLatencyUseRequestStateAndPreview() {
        EndpointId first = EndpointId.From("first");
        EndpointId second = EndpointId.From("second");
        ManualClock clock = new();
        EndpointPool<string> pool = new([new(first, "one"), new(second, "two")],
            new EndpointPoolOptions { TrackLatency = true, TimeProvider = clock });
        LoadBalancer<string> measuring = new(pool, new RoundRobinPolicy<string>());
        using(var lease = Acquire(measuring, default)) {
            Assert.Equal(first, lease.EndpointId);
            Assert.Equal(1, lease.State.InFlight);
            clock.Now = 12;
            Assert.True(Assert.IsAssignableFrom<IEndpointObservation>(lease).TryRecord(EndpointObservation.Responded));
        }
        using(var lease = Acquire(measuring, default)) {
            Assert.Equal(second, lease.EndpointId);
            clock.Now = 48;
            Assert.True(Assert.IsAssignableFrom<IEndpointObservation>(lease).TryRecord(EndpointObservation.Responded));
        }

        LoadBalancer<string> consumer = new(pool, new SampleBudgetPolicy());
        LoadBalancingContext fastOnly = new() { State = new SampleBudget(TimeSpan.FromMilliseconds(20)) };
        LoadBalancingDecision preview = consumer.Preview(in fastOnly);
        Assert.Equal(first, preview.SelectedEndpointId);
        Assert.All(pool.Endpoints, endpoint => Assert.Equal(0, endpoint.InFlight));

        using var chosen = Acquire(consumer, fastOnly);
        Assert.Equal(first, chosen.EndpointId);
        Assert.Equal(1, chosen.State.InFlight);
    }

    private static ILoadBalancerLease<string> Acquire(ILoadBalancer<string> balancer, LoadBalancingContext context) {
        Assert.True(balancer.TryAcquire(in context, out var lease));
        return lease;
    }

    private sealed record SampleBudget(TimeSpan MaxLatency);

    private sealed class SampleBudgetPolicy : ILoadBalancingPolicy<string>, IPreviewableLoadBalancingPolicy<string> {
        public string Name => "SampleBudget";

        public IEndpointState<string>? Select(ReadOnlySpan<IEndpointState<string>> candidates, in LoadBalancingContext context) {
            if(context.State is not SampleBudget budget)
                return null;

            foreach(IEndpointState<string> candidate in candidates) {
                if(candidate is IEndpointLatencyState latency &&
                    latency.TryGetLatency(out var estimate) && estimate <= budget.MaxLatency)
                    return candidate;
            }
            return null;
        }

        public bool TryPreview(ReadOnlySpan<IEndpointState<string>> candidates, in LoadBalancingContext context,
            out IEndpointState<string>? selection) {
            selection = Select(candidates, in context);
            return true;
        }
    }

    private sealed class ManualClock : TimeProvider {
        public long Now { get; set; }
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Now;
    }
}
