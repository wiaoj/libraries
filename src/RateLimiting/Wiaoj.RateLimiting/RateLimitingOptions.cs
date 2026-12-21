namespace Wiaoj.RateLimiting;

/// <summary>
/// Root configuration options containing policy registrations and default policy settings.
/// </summary>
public sealed class RateLimitingOptions {
    internal HashSet<string> CounterPolicies { get; } = new(StringComparer.Ordinal);
    internal HashSet<string> DefaultCounterPolicies { get; } = new(StringComparer.Ordinal);
    internal Dictionary<string, HashSet<string>> CounterContributions { get; } = new(StringComparer.Ordinal);
    internal Dictionary<string, int> CounterNameOwners { get; } = new(StringComparer.Ordinal);
    internal HashSet<string> NonComposablePolicies { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Replaces the counter names contributed by one policy. Names shared with another policy stay
    /// required until their last contributor is replaced.
    /// </summary>
    internal void ReplaceCounterContributions(string policyName, IEnumerable<string> names) {
        if(CounterContributions.Remove(policyName, out HashSet<string>? previous)) {
            foreach(string name in previous) {
                int owners = CounterNameOwners[name] - 1;
                if(owners == 0) {
                    CounterNameOwners.Remove(name);
                    CounterPolicies.Remove(name);
                }
                else {
                    CounterNameOwners[name] = owners;
                }
            }
        }

        HashSet<string> next = new(names, StringComparer.Ordinal);
        CounterContributions[policyName] = next;
        foreach(string name in next) {
            CounterNameOwners[name] = CounterNameOwners.GetValueOrDefault(name) + 1;
            CounterPolicies.Add(name);
        }
    }

    /// <summary>
    /// Gets the registered policy factories indexed by policy name.
    /// </summary>
    public Dictionary<string, Func<IServiceProvider, IRateLimitAlgorithm>> Policies { get; init; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Gets or sets the fallback default policy factory delegate. Assigning any value clears the
    /// recorded default counter requirements; <c>UseDefaultPolicy</c> records them again.
    /// </summary>
    public Func<IServiceProvider, IRateLimitAlgorithm>? DefaultPolicy {
        get => _defaultPolicy;
        set {
            _defaultPolicy = value;
            DefaultCounterPolicies.Clear();
        }
    }
    private Func<IServiceProvider, IRateLimitAlgorithm>? _defaultPolicy;
}