using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing;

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
