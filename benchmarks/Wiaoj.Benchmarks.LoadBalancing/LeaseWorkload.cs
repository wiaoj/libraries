using Wiaoj.LoadBalancing.Policies;

namespace Wiaoj.LoadBalancing.Benchmarks;

public enum SelectionPolicy {
    RoundRobin,
    SmoothWeightedRoundRobin,
    PowerOfTwoChoices
}

internal sealed class LeaseWorkload {
    private readonly EndpointPool<int> _pool;
    private readonly LoadBalancer<int> _selector;

    public LeaseWorkload(int endpointCount, SelectionPolicy policy, EndpointPoolOptions? poolOptions = null) {
        ILoadBalancingPolicy<int> ranking = policy switch {
            SelectionPolicy.RoundRobin => new RoundRobinPolicy<int>(),
            SelectionPolicy.SmoothWeightedRoundRobin => new SmoothWeightedRoundRobinPolicy<int>(),
            SelectionPolicy.PowerOfTwoChoices => new PowerOfTwoChoicesPolicy<int>(),
            _ => throw new ArgumentOutOfRangeException(nameof(policy))
        };
        var definitions = new EndpointDefinition<int>[endpointCount];
        for(int i = 0; i < definitions.Length; i++)
            definitions[i] = new(EndpointId.From($"worker-{i}"), i, weight: 1 + i % 5);

        _pool = poolOptions is null ? new(definitions) : new(definitions, poolOptions);
        _selector = new(_pool, ranking);
    }

    public void AcquireAndDispose(int operations) {
        for(int i = 0; i < operations; i++) {
            if(!_selector.TryAcquire(default, out var lease))
                throw new InvalidOperationException("An unrestricted synthetic benchmark acquisition failed.");

            lease.Dispose();
        }
    }

    public void VerifyIdle() {
        if(_pool.Endpoints.Any(endpoint => endpoint.InFlight != 0))
            throw new InvalidOperationException("The benchmark finished with an active lease.");
    }
}
