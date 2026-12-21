using Wiaoj.Preconditions;
using Wiaoj.RateLimiting.Diagnostics;

#pragma warning disable IDE0130 // Namespace does not match folder structure - Public API is intentionally grouped under the package root namespace; folders only organize the implementation.
namespace Wiaoj.RateLimiting;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// An opt-in, fail-open guard shared by policies that use the same counter store.
/// </summary>
/// <remarks>
/// A timeout bounds waiting on an asynchronously returned operation, not synchronous work.
/// Cancellation of the operation is best-effort; on an ambiguous result the store might already
/// have counted the request, or might count it later. The guard never retries an acquisition.
/// One recovery probe is admitted per guard. Its slot is held until the backend operation settles,
/// even when the caller or guard timeout stops waiting.
/// </remarks>
public sealed class RateLimitStoreGuard {
    private static readonly TimeSpan MaxTimerDuration = TimeSpan.FromMilliseconds(uint.MaxValue - 1d);
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _timeout;
    private readonly TimeSpan _cooldown;
    private readonly Predicate<Exception> _isStoreFailure;
    private readonly object _gate = new();
    private long? _failedAt;
    private long _generation;
    private bool _probeActive;

    private readonly record struct Admission(long Generation, bool IsProbe);

    /// <summary>Creates a guard without changing the behavior of unguarded policies.</summary>
    /// <param name="timeProvider">Controls the timeout and measures elapsed cooldown time.</param>
    /// <param name="timeout">Maximum asynchronous wait for one acquisition.</param>
    /// <param name="cooldown">How long to skip requests to this store after an observed failure.</param>
    /// <param name="isStoreFailure">Identifies backend failures. Caller cancellation is never a fallback.</param>
    public RateLimitStoreGuard(TimeProvider timeProvider, TimeSpan timeout, TimeSpan cooldown, Predicate<Exception> isStoreFailure) {
        Preca.ThrowIfNull(timeProvider);
        Preca.ThrowIfNull(isStoreFailure);
        if(timeout <= TimeSpan.Zero || timeout > MaxTimerDuration) {
            throw new ArgumentOutOfRangeException(nameof(timeout));
        }
        if(cooldown <= TimeSpan.Zero) {
            throw new ArgumentOutOfRangeException(nameof(cooldown));
        }

        this._timeProvider = timeProvider;
        this._timeout = timeout;
        this._cooldown = cooldown;
        this._isStoreFailure = isStoreFailure;
    }

    /// <summary>Decorates one policy. Reuse this guard only across policies sharing a store.</summary>
    public IRateLimitAlgorithm Protect(IRateLimitAlgorithm inner, string policyName) {
        Preca.ThrowIfNull(inner);
        Preca.ThrowIfNullOrWhiteSpace(policyName);
        return new GuardedAlgorithm(this, inner, policyName);
    }

    private bool TryAdmit(out Admission admission) {
        lock(this._gate) {
            if(this._probeActive ||
                (this._failedAt is long failedAt && this._timeProvider.GetElapsedTime(failedAt) < this._cooldown)) {
                admission = default;
                return false;
            }

            bool isProbe = this._failedAt.HasValue;
            if(isProbe) this._probeActive = true;
            admission = new(this._generation, isProbe);
            return true;
        }
    }

    private void ReportFailure(Admission admission) {
        lock(this._gate) {
            if(admission.Generation != this._generation) return;

            // Only a failure admitted in the current generation can start/restart the cooldown.
            // Earlier in-flight operations retain their own result but cannot change store state.
            this._failedAt = this._timeProvider.GetTimestamp();
            this._generation++;
        }
    }

    private void ReportHealthy(Admission admission) {
        if(!admission.IsProbe) return;

        lock(this._gate) {
            if(admission.Generation != this._generation) return;
            this._failedAt = null;
            this._generation++;
        }
    }

    private void EndProbe(Admission admission) {
        if(!admission.IsProbe) return;

        lock(this._gate) {
            // No successor can enter until the active owner reaches this release.
            this._probeActive = false;
        }
    }

    private static RateLimitDecision FailOpen(string policy, string reason) {
        RateLimitingMetrics.RecordStoreFallback(policy, reason);
        return RateLimitDecision.Allowed();
    }

    private sealed class GuardedAlgorithm(RateLimitStoreGuard guard, IRateLimitAlgorithm inner, string policy) : IRateLimitAlgorithm, IDisposable {
        public async ValueTask<RateLimitDecision> TryAcquireAsync(string key, int cost, CancellationToken cancellationToken = default) {
            Preca.ThrowIfNullOrWhiteSpace(key);
            Preca.ThrowIfNegativeOrZero(cost);
            cancellationToken.ThrowIfCancellationRequested();
            if(!guard.TryAdmit(out Admission admission)) {
                cancellationToken.ThrowIfCancellationRequested();
                return FailOpen(policy, "cooldown");
            }

            CancellationTokenSource? stop = null;
            bool deferredDispose = false;
            try {
                cancellationToken.ThrowIfCancellationRequested();
                stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                ValueTask<RateLimitDecision> acquisition = inner.TryAcquireAsync(key, cost, stop.Token);
                if(acquisition.IsCompletedSuccessfully) {
                    RateLimitDecision result = acquisition.Result;
                    cancellationToken.ThrowIfCancellationRequested();
                    guard.ReportHealthy(admission);
                    return result;
                }

                Task<RateLimitDecision> pending = acquisition.AsTask();
                using CancellationTokenSource timer = new(guard._timeout, guard._timeProvider);
                using CancellationTokenSource wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timer.Token);
                try {
                    RateLimitDecision result = await pending.WaitAsync(wait.Token).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    guard.ReportHealthy(admission);
                    return result;
                }
                catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested || timer.IsCancellationRequested) {
                    deferredDispose = true;
                    try {
                        cancellationToken.ThrowIfCancellationRequested();
                        guard.ReportFailure(admission);
                        return FailOpen(policy, "timeout");
                    }
                    finally {
                        _ = StopAndObserveAsync(stop, pending, admission);
                    }
                }
            }
            catch(Exception ex) when(!cancellationToken.IsCancellationRequested && guard._isStoreFailure(ex)) {
                cancellationToken.ThrowIfCancellationRequested();
                guard.ReportFailure(admission);
                return FailOpen(policy, "store");
            }
            catch(Exception) when(cancellationToken.IsCancellationRequested) {
                cancellationToken.ThrowIfCancellationRequested();
                throw;
            }
            finally {
                if(!deferredDispose) {
                    DisposeAndRelease(stop, admission);
                }
            }
        }

        private async Task StopAndObserveAsync(CancellationTokenSource stop, Task pending, Admission admission) {
            Task cancellation = CancelWithoutThrowAsync(stop);
            try {
                await pending.ConfigureAwait(false);
            }
            catch(Exception) {
                // The caller already stopped waiting; observe a late backend failure or cancellation.
            }
            finally {
                guard.EndProbe(admission);
            }

            try {
                await cancellation.ConfigureAwait(false);
            }
            finally {
                stop.Dispose();
            }
        }

        private static async Task CancelWithoutThrowAsync(CancellationTokenSource stop) {
            try {
                await stop.CancelAsync().ConfigureAwait(false);
            }
            catch(AggregateException) {
                // A backend cancellation callback must not replace the timeout/cancellation result.
            }
        }

        private void DisposeAndRelease(CancellationTokenSource? stop, Admission admission) {
            try {
                stop?.Dispose();
            }
            finally {
                guard.EndProbe(admission);
            }
        }

        /// <summary>Disposes the guarded algorithm once.</summary>
        public void Dispose() {
            if(this._disposed) return;
            this._disposed = true;
            if(inner is IDisposable disposable) disposable.Dispose();
        }
        private bool _disposed;
    }
}
