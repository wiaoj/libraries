using Wiaoj.Concurrency;
using Wiaoj.DistributedCounter.Diagnostics;
using Wiaoj.Primitives;

namespace Wiaoj.DistributedCounter.Internal;

internal sealed class BufferedDistributedCounter : IDistributedCounter {
    private readonly object _state = new();
    private readonly SemaphoreSlim _flushGate = new(1, 1);
    private readonly AsyncLazy<Empty> _initialSyncTask;
    private long _localDelta;
    private long _inFlightDelta;
    private long _baseValue;
    private CounterExpiry _pendingExpiry;
    private CounterUpdate? _uncertainUpdate;

    public CounterKey Key { get; }
    public CounterStrategy Strategy => CounterStrategy.Buffered;
    public ICounterStorage Storage { get; }

    public BufferedDistributedCounter(CounterKey key, ICounterStorage storage) {
        this.Key = key;
        this.Storage = storage;
        this._initialSyncTask = new AsyncLazy<Empty>(async cancellationToken => {
            CounterValue remoteValue = await this.Storage.GetAsync(this.Key, cancellationToken).ConfigureAwait(false);
            lock(this._state) {
                this._baseValue = remoteValue.Value;
            }
            return Empty.Default;
        });
    }

    private ValueTask<Empty> EnsureInitializedAsync(CancellationToken cancellationToken) {
        return this._initialSyncTask.GetValueAsync(cancellationToken);
    }

    public async ValueTask<CounterValue> IncrementAsync(long amount, CounterExpiry expiry, CancellationToken cancellationToken) {
        await this.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);

        CounterValue current;
        lock(this._state) {
            this.ThrowIfUncertain();
            if(expiry.Value.HasValue) this._pendingExpiry = expiry;
            this._localDelta += amount;
            current = new(this.CurrentValue);
        }
        DistributedCounterMetrics.RecordIncrement(this.Key.Value, "Buffered", amount);
        return current;
    }

    public ValueTask<CounterValue> DecrementAsync(long amount, CounterExpiry expiry, CancellationToken cancellationToken) {
        if(amount == long.MinValue) {
            // -long.MinValue is not representable; the wrapped delta would increment instead of decrement.
            return ValueTask.FromException<CounterValue>(new OverflowException("The decrement amount is not representable as a negated 64-bit delta."));
        }
        return this.IncrementAsync(-amount, expiry, cancellationToken);
    }

    public async ValueTask<CounterLimitResult> TryIncrementAsync(long amount, long limit, CounterExpiry expiry, CancellationToken cancellationToken) {
        await this._flushGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try {
            await this.FlushCoreAsync(cancellationToken).ConfigureAwait(false);
            CounterLimitResult result = await this.Storage.TryIncrementAsync(this.Key, amount, limit, expiry, cancellationToken).ConfigureAwait(false);
            if(result.IsAllowed) this.UpdateBase(result.CurrentValue);
            return result;
        } finally { this._flushGate.Release(); }
    }

    public async ValueTask<CounterLimitResult> TryDecrementAsync(long amount, long minLimit, CounterExpiry expiry, CancellationToken cancellationToken) {
        await this._flushGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try {
            await this.FlushCoreAsync(cancellationToken).ConfigureAwait(false);
            CounterLimitResult result = await this.Storage.TryDecrementAsync(this.Key, amount, minLimit, expiry, cancellationToken).ConfigureAwait(false);
            if(result.IsAllowed) this.UpdateBase(result.CurrentValue);
            return result;
        } finally { this._flushGate.Release(); }
    }

    public async ValueTask<bool> TryCompareExchangeAsync(
        CounterValue expectedValue,
        CounterValue newValue,
        CounterExpiry expiry,
        CancellationToken cancellationToken) {
        await this._flushGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try {
            await this.FlushCoreAsync(cancellationToken).ConfigureAwait(false);
            bool success = await this.Storage.TryCompareExchangeAsync(this.Key, expectedValue, newValue, expiry, cancellationToken).ConfigureAwait(false);
            if(success) this.UpdateBase(newValue.Value);
            return success;
        } finally { this._flushGate.Release(); }
    }

    public async ValueTask<CounterValue> GetValueAsync(CancellationToken cancellationToken) {
        await this.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        lock(this._state) {
            this.ThrowIfUncertain();
            return new CounterValue(this.CurrentValue);
        }
    }

    public ValueTask ResetAsync(CancellationToken cancellationToken) {
        return this.ReplaceAsync(0, CounterExpiry.Infinite, delete: true, cancellationToken);
    }

    public ValueTask SetAsync(long value, CounterExpiry expiry, CancellationToken cancellationToken) {
        return this.ReplaceAsync(value, expiry, delete: false, cancellationToken);
    }

    private async ValueTask ReplaceAsync(long value, CounterExpiry expiry, bool delete, CancellationToken cancellationToken) {
        await this._flushGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try {
            await this.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
            CounterUpdate? pending;
            lock(this._state) {
                // Keep a prior quarantine intact if an explicit reconciliation fails again.
                pending = this._uncertainUpdate is null ? this.CapturePending() : null;
            }
            if(cancellationToken.IsCancellationRequested) {
                if(pending is { } unsent) this.Settle(unsent, new(CounterBatchOutcomeStatus.NotApplied, 0));
                cancellationToken.ThrowIfCancellationRequested();
            }

            try {
                if(delete) {
                    await this.Storage.DeleteAsync(this.Key, cancellationToken).ConfigureAwait(false);
                } else {
                    await this.Storage.SetAsync(this.Key, new CounterValue(value), expiry, cancellationToken).ConfigureAwait(false);
                }
            } catch {
                // The store may have completed the replacement before losing its acknowledgement.
                if(pending is { } unresolved) this.Settle(unresolved, default);
                DistributedCounterMetrics.RecordUnknownFlushUpdates(1);
                throw;
            }

            lock(this._state) {
                if(pending is null) {
                    this._localDelta = 0;
                    this._pendingExpiry = default;
                }
                this._uncertainUpdate = null;
                this._baseValue = value;
                this._inFlightDelta = 0;
            }
        } finally { this._flushGate.Release(); }
    }

    internal bool TryBeginFlush(out CounterUpdate update) {
        if(!this._flushGate.Wait(0)) {
            update = default;
            return false;
        }

        lock(this._state) {
            if(this._uncertainUpdate is null && this.HasPending) {
                update = this.CapturePending();
                return true;
            }
        }

        this._flushGate.Release();
        update = default;
        return false;
    }

    internal long FinishFlush(CounterUpdate update, CounterBatchOutcome outcome) {
        try {
            return this.Settle(update, outcome);
        } finally { this._flushGate.Release(); }
    }

    private long CurrentValue => this._baseValue + this._inFlightDelta + this._localDelta;
    private bool HasPending => this._localDelta != 0 || this._pendingExpiry.Value.HasValue;

    // The state lock protects the delta, expiration, and displayed optimistic value as one unit.
    // The flush gate serializes storage mutations for this key without holding the state lock over I/O.
    private CounterUpdate CapturePending() {
        CounterUpdate update = new(this.Key, this._localDelta, this._pendingExpiry);
        this._localDelta = 0;
        this._pendingExpiry = default;
        this._inFlightDelta = update.Amount;
        return update;
    }

    private long Settle(CounterUpdate update, CounterBatchOutcome outcome) {
        lock(this._state) {
            this._inFlightDelta = 0;
            switch(outcome.Status) {
                case CounterBatchOutcomeStatus.Applied:
                    long drift = outcome.Value - (this._baseValue + update.Amount);
                    this._baseValue = outcome.Value;
                    return drift;
                case CounterBatchOutcomeStatus.NotApplied:
                    this._localDelta += update.Amount;
                    if(!this._pendingExpiry.Value.HasValue) this._pendingExpiry = update.Expiry;
                    return 0;
                default:
                    this._uncertainUpdate = update;
                    return 0;
            }
        }
    }

    private void ThrowIfUncertain() {
        if(this._uncertainUpdate is { } update) {
            throw new InvalidOperationException(
                $"The buffered storage operation (captured delta: {update.Amount}) for '{this.Key.Value}' has an unknown storage outcome. " +
                "It was not replayed. Reconcile with the backing store before explicitly setting or resetting this counter.");
        }
    }

    private void UpdateBase(long value) {
        lock(this._state) {
            this._baseValue = value;
        }
    }

    internal long GetCurrentBaseValue() {
        lock(this._state) {
            return this._baseValue;
        }
    }

    internal async ValueTask FlushAsync(CancellationToken cancellationToken) {
        await this._flushGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try {
            await this.FlushCoreAsync(cancellationToken).ConfigureAwait(false);
        } finally { this._flushGate.Release(); }
    }

    private async ValueTask FlushCoreAsync(CancellationToken cancellationToken) {
        await this.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        CounterUpdate update;
        lock(this._state) {
            this.ThrowIfUncertain();
            if(!this.HasPending) return;
            update = this.CapturePending();
        }

        if(cancellationToken.IsCancellationRequested) {
            this.Settle(update, new(CounterBatchOutcomeStatus.NotApplied, 0));
            cancellationToken.ThrowIfCancellationRequested();
        }

        if(this.Storage is ICounterBatchOutcomeStorage outcomeStorage) {
            CounterBatchOutcome[] outcomes = new CounterBatchOutcome[1];
            try {
                await outcomeStorage.BatchIncrementWithOutcomesAsync(new CounterUpdate[] { update }, outcomes, cancellationToken)
                    .ConfigureAwait(false);
            } finally {
                CounterBatchOutcome outcome = outcomes[0];
                this.Settle(update, outcome);
                if(outcome.Status is not (CounterBatchOutcomeStatus.Applied or CounterBatchOutcomeStatus.NotApplied)) {
                    DistributedCounterMetrics.RecordUnknownFlushUpdates(1);
                }
            }

            // Never execute a following threshold or CAS mutation on an unflushed base.
            if(outcomes[0].Status != CounterBatchOutcomeStatus.Applied) {
                throw new InvalidOperationException(
                    outcomes[0].Status == CounterBatchOutcomeStatus.NotApplied
                        ? "The storage did not apply the buffered update. It remains pending."
                        : "The buffered update has an unknown storage outcome. It was not replayed.");
            }
            return;
        }

        try {
            CounterValue result = await this.Storage.AtomicIncrementAsync(this.Key, update.Amount, update.Expiry, cancellationToken).ConfigureAwait(false);
            this.Settle(update, new(CounterBatchOutcomeStatus.Applied, result.Value));
        } catch {
            this.Settle(update, default);
            DistributedCounterMetrics.RecordUnknownFlushUpdates(1);
            throw;
        }
    }
}
