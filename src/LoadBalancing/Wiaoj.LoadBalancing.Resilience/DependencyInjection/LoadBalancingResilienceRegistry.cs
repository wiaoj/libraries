namespace Wiaoj.LoadBalancing.Resilience.DependencyInjection;

// Registered once per endpoint type in a service collection. Registration callbacks find this
// instance and add one policy set per exact DI key, including the unkeyed registration.
internal sealed class LoadBalancingResilienceRegistry<TEndpoint> {
    private readonly Lock _gate = new();
    private readonly List<Entry> _entries = [];

    public LoadBalancingResiliencePolicySet<TEndpoint> Get(object? serviceKey) {
        using(_gate.EnterScope()) {
            foreach(Entry entry in _entries) {
                if(Equals(entry.ServiceKey, serviceKey))
                    return entry.Policies;
            }

            var policies = new LoadBalancingResiliencePolicySet<TEndpoint>();
            _entries.Add(new(serviceKey, policies));
            return policies;
        }
    }

    private sealed record Entry(object? ServiceKey, LoadBalancingResiliencePolicySet<TEndpoint> Policies);
}
