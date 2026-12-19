using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing;

/// <summary>Identifies one configured pool to a capacity provider.</summary>
/// <remarks>
/// The owner configures the value once and keeps it stable for the lifetime of the pool. Independent pools
/// must use different values in a provider namespace. A DI service key is not implicitly a coordination ID.
/// </remarks>
public sealed record LoadBalancingPoolId {
    public LoadBalancingPoolId(string value) {
        Preca.ThrowIfNullOrWhiteSpace(value);
        Value = value;
    }

    public string Value { get; }
}
