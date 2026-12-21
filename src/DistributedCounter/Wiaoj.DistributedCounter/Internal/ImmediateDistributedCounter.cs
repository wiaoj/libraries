using Wiaoj.DistributedCounter.Diagnostics;

namespace Wiaoj.DistributedCounter.Internal;

internal sealed class ImmediateDistributedCounter(CounterKey key, ICounterStorage storage) : IDistributedCounter {
    public CounterKey Key { get; } = key;
    internal ICounterStorage Storage => storage;
    internal string? RegistrationName { get; init; }
    public CounterStrategy Strategy => CounterStrategy.Immediate;

    public ValueTask<CounterValue> IncrementAsync(long amount, CounterExpiry expiry, CancellationToken cancellationToken) {
        try {
            DistributedCounterMetrics.RecordIncrement(this.Key.Value, "Immediate", amount);
        } catch(Exception error) when(error is not (OperationCanceledException or OutOfMemoryException)) {
            // A synchronous meter listener must never masquerade as a failed storage operation.
        }
        return storage.AtomicIncrementAsync(this.Key, amount, expiry, cancellationToken);
    }

    public ValueTask<CounterLimitResult> TryIncrementAsync(long amount, long limit, CounterExpiry expiry, CancellationToken cancellationToken) {
        return storage.TryIncrementAsync(this.Key, amount, limit, expiry, cancellationToken);
    }

    public ValueTask<CounterValue> DecrementAsync(long amount, CounterExpiry expiry, CancellationToken cancellationToken) {
        if(amount == long.MinValue) {
            // -long.MinValue is not representable; the wrapped delta would increment instead of decrement.
            return ValueTask.FromException<CounterValue>(new OverflowException("The decrement amount is not representable as a negated 64-bit delta."));
        }
        return storage.AtomicIncrementAsync(this.Key, -amount, expiry, cancellationToken);
    }

    public ValueTask<CounterLimitResult> TryDecrementAsync(long amount, long minLimit, CounterExpiry expiry, CancellationToken cancellationToken) {
        return storage.TryDecrementAsync(this.Key, amount, minLimit, expiry, cancellationToken);
    }

    public ValueTask<bool> TryCompareExchangeAsync(
        CounterValue expectedValue,
        CounterValue newValue,
        CounterExpiry expiry,
        CancellationToken cancellationToken) {
        return storage.TryCompareExchangeAsync(this.Key, expectedValue, newValue, expiry, cancellationToken);
    }

    public ValueTask<CounterValue> GetValueAsync(CancellationToken cancellationToken) {
        return storage.GetAsync(this.Key, cancellationToken);
    }

    public ValueTask ResetAsync(CancellationToken cancellationToken) {
        return storage.DeleteAsync(this.Key, cancellationToken);
    }

    public ValueTask SetAsync(long value, CounterExpiry expiry, CancellationToken cancellationToken) {
        return storage.SetAsync(this.Key, new CounterValue(value), expiry, cancellationToken);
    }
}