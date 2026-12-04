namespace Wiaoj.Polling;

/// <summary>An ownership-scoped lease. A late operation must never alter another owner's lease.</summary>
/// <remarks>
/// The runner can abandon a slow or noncooperative renewal and then dispose the lease.
/// Implementations must be safe if disposal races that renewal and must use the
/// original lease ownership when renewing or releasing. Callbacks must return
/// their asynchronous operation promptly and honor cancellation.
/// </remarks>
public interface ILeaderLease : IAsyncDisposable {
    /// <summary>
    /// Optional token cancelled immediately when the underlying lock is lost in the background.
    /// Supported adapters (e.g., Tyto.Locking) enable instant reaction without waiting for the renewal interval.
    /// </summary>
    CancellationToken LockLostToken => CancellationToken.None;

    /// <summary>
    /// Called periodically (roughly every <c>LeaderTtl / 3</c>) to keep the lease alive.
    /// Returning <c>false</c> signals that leadership was lost and causes the runner to step down.
    /// </summary>
    ValueTask<bool> RenewAsync(CancellationToken ct);
}
