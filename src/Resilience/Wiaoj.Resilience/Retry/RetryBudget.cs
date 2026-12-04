using Wiaoj.DistributedCounter;

namespace Wiaoj.Resilience;

/// <summary>Creates local or shared fixed-window budgets for extra retry attempts.</summary>
public static class RetryBudget {
    /// <summary>Creates a thread-safe budget. Share this instance across policies that use the same scope.</summary>
    /// <param name="capacity">Maximum number of extra attempts during a window.</param>
    /// <param name="window">Window duration, at least one millisecond.</param>
    /// <param name="timeProvider">Monotonic timestamp source for the window.</param>
    /// <returns>A budget with no per-request key table.</returns>
    public static IRetryBudget Local(int capacity, TimeSpan window, TimeProvider timeProvider) {
        Preca.ThrowIfLessThan(capacity, 1);
        Preca.ThrowIfLessThan(window.Ticks, TimeSpan.TicksPerMillisecond, nameof(window));
        Preca.ThrowIfNull(timeProvider);
        return new LocalBudget(capacity, window, timeProvider);
    }

    /// <summary>Creates a budget using an atomic DistributedCounter storage provider without a local buffer.</summary>
    /// <param name="storage">An immediate atomic storage provider, such as the configured Redis storage.</param>
    /// <param name="key">A dedicated, application-defined scope key shared by replicas.</param>
    /// <param name="capacity">Maximum number of extra attempts during a window.</param>
    /// <param name="window">Window duration, at least one millisecond.</param>
    /// <returns>A budget that refuses extra attempts when the backend cannot confirm admission.</returns>
    public static IRetryBudget Distributed(ICounterStorage storage, CounterKey key, int capacity, TimeSpan window) {
        Preca.ThrowIfNull(storage);
        Preca.ThrowIf<CounterKey, ArgumentException>(
            condition: key.IsEmpty, state: key, exceptionFactory: static _ => new ArgumentException("A dedicated retry budget key is required.", nameof(key)));
        Preca.ThrowIfLessThan(capacity, 1);
        Preca.ThrowIfLessThan(window.Ticks, TimeSpan.TicksPerMillisecond, nameof(window));
        return new DistributedBudget(storage, key, capacity, CounterExpiry.From(window));
    }

    private sealed class LocalBudget(int capacity, TimeSpan window, TimeProvider timeProvider) : IRetryBudget {
        private readonly Lock _gate = new();
        private long _windowStarted;
        private int _spent;

        public ValueTask<bool> TrySpendAsync(CancellationToken cancellationToken) {
            cancellationToken.ThrowIfCancellationRequested();
            lock(this._gate) {
                cancellationToken.ThrowIfCancellationRequested();
                long now = timeProvider.GetTimestamp();
                if(this._spent == 0 || timeProvider.GetElapsedTime(this._windowStarted, now) >= window) {
                    this._windowStarted = now;
                    this._spent = 0;
                }
                if(this._spent == capacity) {
                    return ValueTask.FromResult(false);
                }
                this._spent++;
                return ValueTask.FromResult(true);
            }
        }
    }

    private sealed class DistributedBudget(ICounterStorage storage, CounterKey key, int capacity, CounterExpiry expiry) : IRetryBudget {
        public async ValueTask<bool> TrySpendAsync(CancellationToken cancellationToken) {
            cancellationToken.ThrowIfCancellationRequested();
            CounterLimitResult result;
            try {
                result = await storage.TryIncrementAsync(key, 1, capacity, expiry, cancellationToken).ConfigureAwait(false);
            } catch(Exception error) when(error is not (OutOfMemoryException or AccessViolationException)) {
                // An uncertain write is not retried or replaced with a local decision.
                cancellationToken.ThrowIfCancellationRequested();
                return false;
            }
            cancellationToken.ThrowIfCancellationRequested();
            return result.IsAllowed;
        }
    }
}
