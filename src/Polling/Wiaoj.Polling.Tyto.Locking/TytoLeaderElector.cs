using Tyto.Locking;

namespace Wiaoj.Polling.Tyto.Locking;

/// <summary>
/// <see cref="ILeaderElector"/> implementation backed by <see cref="IDistributedLockManager"/> from <c>Tyto.Locking</c>.
/// </summary>
internal sealed class TytoLeaderElector(IDistributedLockManager lockManager) : ILeaderElector {
    // Opt in explicitly: the adapter relies on Tyto's renewal and loss notification.
    private static readonly LockAcquisitionOptions AcquisitionOptions = new(true, 1, TimeSpan.Zero);

    public async ValueTask<ILeaderLease?> TryAcquireAsync(string key, TimeSpan ttl, CancellationToken ct) {
        IAsyncLockHandle? handle = await lockManager
            .TryAcquireAsync(key, ttl, AcquisitionOptions, ct)
            .ConfigureAwait(false);

        return handle is null ? null : new TytoLease(handle);
    }

    private sealed class TytoLease(IAsyncLockHandle handle) : ILeaderLease {
        private int _disposed;
        /// <summary>
        /// Forwards the underlying lock-loss signal so active polling work cancels immediately when the lock is lost.
        /// </summary>
        public CancellationToken LockLostToken => handle.LockLostToken;

        /// <summary>
        /// Lease renewal is managed internally by <see cref="IAsyncLockHandle"/>; reports whether the lock is still held.
        /// </summary>
        public ValueTask<bool> RenewAsync(CancellationToken ct) {
            ct.ThrowIfCancellationRequested();
            return ValueTask.FromResult(Volatile.Read(ref _disposed) == 0 && !handle.LockLostToken.IsCancellationRequested);
        }

        public ValueTask DisposeAsync() {
            return Interlocked.Exchange(ref _disposed, 1) == 0 ? handle.DisposeAsync() : ValueTask.CompletedTask;
        }
    }
}
