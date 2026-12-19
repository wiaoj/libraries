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

/// <summary>Requests capacity for a candidate in exactly one pool and one attempt.</summary>
public sealed class LoadBalancingCapacityRequest {
    public LoadBalancingCapacityRequest(
        LoadBalancingPoolId poolId, EndpointId endpointId, LoadBalancingAttemptId attemptId) {
        Preca.ThrowIfNull(poolId);
        Preca.ThrowIfNullOrWhiteSpace(endpointId.Value, nameof(endpointId));
        Preca.ThrowIfNull(attemptId);
        PoolId = poolId;
        EndpointId = endpointId;
        AttemptId = attemptId;
    }

    public LoadBalancingPoolId PoolId { get; }
    public EndpointId EndpointId { get; }
    public LoadBalancingAttemptId AttemptId { get; }
}
