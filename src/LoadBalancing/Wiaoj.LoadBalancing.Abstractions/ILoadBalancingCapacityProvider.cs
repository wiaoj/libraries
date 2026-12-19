namespace Wiaoj.LoadBalancing;

/// <summary>Optional authority for reserving capacity before an operation is allowed to start.</summary>
/// <remarks>This contract does not prescribe in-process or cross-host coordination.</remarks>
public interface ILoadBalancingCapacityProvider {
    /// <summary>Returns one owned reservation or a non-grant. Cancellation propagates separately.</summary>
    /// <remarks>
    /// A provider retains responsibility for releasing any grant it never transfers, including a late
    /// reservation after cancellation or uncertain completion. A caller must not start work or assume a retry is
    /// safe after an unavailable result. A granted reservation belongs to the caller even if cancellation has
    /// arrived by the time it is observed. Reservation disposal must not wait for the completion of the
    /// admission or lease disposal that is invoking it.
    /// </remarks>
    ValueTask<LoadBalancingCapacityResult> ReserveAsync(
        LoadBalancingCapacityRequest request, CancellationToken cancellationToken = default);
}
