using Xunit;

namespace Wiaoj.LoadBalancing.Tests.Unit;

internal static class BalancerTestSupport {
    internal static EndpointId Id(string value) => EndpointId.From(value);

    internal static ILoadBalancerLease<string> Acquire(
        ILoadBalancer<string> balancer, LoadBalancingContext context = default) {
        Assert.True(balancer.TryAcquire(in context, out ILoadBalancerLease<string>? lease));
        return lease;
    }
}
