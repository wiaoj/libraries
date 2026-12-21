namespace Wiaoj.LoadBalancing.Http {
    // Deliberately the same full name as the real contract, from a different assembly.
    public interface ILoadBalancingHttpRetryOwner {
        int RetryOwnerCount { get; }
    }
}

namespace Wiaoj.Resilience.Tests.Unit.Http {
    internal sealed class ForeignRetryOwnerHandler : DelegatingHandler, Wiaoj.LoadBalancing.Http.ILoadBalancingHttpRetryOwner {
        public int RetryOwnerCount => 1;
    }
}
