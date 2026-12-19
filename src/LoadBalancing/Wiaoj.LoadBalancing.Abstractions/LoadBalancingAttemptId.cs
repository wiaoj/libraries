using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing;

/// <summary>Identifies one admission attempt within a capacity provider namespace.</summary>
/// <remarks>
/// Do not reuse an ID for another admission operation. Providers correlate a reservation using the whole
/// pool, endpoint and attempt tuple. This ID is not an authorization credential.
/// </remarks>
public sealed record LoadBalancingAttemptId {
    public LoadBalancingAttemptId(string value) {
        Preca.ThrowIfNullOrWhiteSpace(value);
        Value = value;
    }

    public string Value { get; }
}
