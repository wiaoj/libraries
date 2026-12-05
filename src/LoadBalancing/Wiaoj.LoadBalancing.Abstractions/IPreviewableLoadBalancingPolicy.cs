namespace Wiaoj.LoadBalancing;

/// <summary>A policy's explicit state-preserving preview capability.</summary>
public interface IPreviewableLoadBalancingPolicy<T> {
    /// <summary>Returns false if preview cannot safely run with the provided context.</summary>
    bool TryPreview(
        ReadOnlySpan<IEndpointState<T>> eligibleCandidates,
        in LoadBalancingContext context,
        out IEndpointState<T>? selection);
}
