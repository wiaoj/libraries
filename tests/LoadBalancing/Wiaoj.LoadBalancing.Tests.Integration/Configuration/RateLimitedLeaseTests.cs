using Wiaoj.LoadBalancing.RateLimiting;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.Integration.Configuration;

[Trait("Category", "Configuration")]
public sealed class RateLimitedLeaseTests {
    [Fact]
    public void Complete_WhenInnerLeaseThrows_ReleasesEveryPermit() {
        var endpoint = new CountingPermit();
        var logical = new CountingPermit();
        var workload = new CountingPermit();
        var lease = new RateLimitedLease<string>(new ThrowingLease(), logical, workload, endpoint);

        Assert.Throws<InvalidOperationException>(() => lease.Complete());

        Assert.Equal(1, endpoint.DisposeCount);
        Assert.Equal(1, logical.DisposeCount);
        Assert.Equal(1, workload.DisposeCount);
    }

    private sealed class CountingPermit : IDisposable {
        private int _disposed;
        public int DisposeCount => Volatile.Read(ref this._disposed);
        public void Dispose() => Interlocked.Increment(ref this._disposed);
    }

    private sealed class ThrowingLease : ILoadBalancerLease<string> {
        public EndpointId EndpointId => EndpointId.From("a");
        public string Endpoint => "endpoint";
        public IEndpointState<string> State => throw new NotSupportedException();
        public TimeSpan Complete() => throw new InvalidOperationException("The clock failed.");
        public void Dispose() { }
    }
}
