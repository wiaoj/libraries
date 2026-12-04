using Wiaoj.Preconditions;
using Wiaoj.RateLimiting.Diagnostics;

namespace Wiaoj.RateLimiting;

/// <summary>
/// An opt-in, fail-open guard shared by policies that use the same counter store.
/// </summary>
/// <remarks>
/// A timeout bounds waiting on an asynchronously returned operation, not synchronous work.
/// Cancellation of the operation is best-effort; on an ambiguous result the store might already
/// have counted the request, or might count it later. The guard never retries an acquisition.
/// </remarks>
public sealed class RateLimitStoreGuard {
    private static readonly TimeSpan MaxTimerDuration = TimeSpan.FromMilliseconds(uint.MaxValue - 1d);
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _timeout;
    private readonly TimeSpan _cooldown;
    private readonly Predicate<Exception> _isStoreFailure;
    private readonly object _gate = new();
    private long? _failedAt;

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

    private bool IsPaused() {
        lock(this._gate) {
            return this._failedAt is long failedAt && this._timeProvider.GetElapsedTime(failedAt) < this._cooldown;
        }
    }

    private RateLimitDecision FailOpen(string policy, string reason, bool startCooldown) {
        if(startCooldown) {
            lock(this._gate) {
                this._failedAt = this._timeProvider.GetTimestamp();
            }
        }

        RateLimitingMetrics.RecordStoreFallback(policy, reason);
        return RateLimitDecision.Allowed();
    }

    private sealed class GuardedAlgorithm(RateLimitStoreGuard guard, IRateLimitAlgorithm inner, string policy) : IRateLimitAlgorithm {
        public async ValueTask<RateLimitDecision> TryAcquireAsync(string key, int cost, CancellationToken cancellationToken = default) {
            Preca.ThrowIfNullOrWhiteSpace(key);
            Preca.ThrowIfNegativeOrZero(cost);
            cancellationToken.ThrowIfCancellationRequested();
            if(guard.IsPaused()) {
                return guard.FailOpen(policy, "cooldown", startCooldown: false);
            }

            CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            bool deferredDispose = false;
            try {
                ValueTask<RateLimitDecision> acquisition = inner.TryAcquireAsync(key, cost, stop.Token);
                if(acquisition.IsCompletedSuccessfully) {
                    return acquisition.Result;
                }

                Task<RateLimitDecision> pending = acquisition.AsTask();
                using CancellationTokenSource timer = new(guard._timeout, guard._timeProvider);
                using CancellationTokenSource wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timer.Token);
                try {
                    return await pending.WaitAsync(wait.Token).ConfigureAwait(false);
                }
                catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested || timer.IsCancellationRequested) {
                    deferredDispose = true;
                    _ = StopAndObserveAsync(stop, pending);
                    cancellationToken.ThrowIfCancellationRequested();
                    return guard.FailOpen(policy, "timeout", startCooldown: true);
                }
            }
            catch(Exception ex) when(!cancellationToken.IsCancellationRequested && guard._isStoreFailure(ex)) {
                cancellationToken.ThrowIfCancellationRequested();
                return guard.FailOpen(policy, "store", startCooldown: true);
            }
            catch(Exception) when(cancellationToken.IsCancellationRequested) {
                cancellationToken.ThrowIfCancellationRequested();
                throw;
            }
            finally {
                if(!deferredDispose) {
                    stop.Dispose();
                }
            }
        }

        private static async Task StopAndObserveAsync(CancellationTokenSource stop, Task pending) {
            try {
                try {
                    await stop.CancelAsync().ConfigureAwait(false);
                }
                catch(AggregateException) {
                    // A backend cancellation callback must not replace the timeout/cancellation result.
                }

                await pending.ConfigureAwait(false);
            }
            catch(Exception) {
                // The caller already stopped waiting; observe a late backend failure or cancellation.
            }
            finally {
                stop.Dispose();
            }
        }
    }
}
