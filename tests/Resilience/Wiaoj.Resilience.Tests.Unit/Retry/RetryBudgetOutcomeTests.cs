using Wiaoj.DistributedCounter;
using Wiaoj.Primitives;

namespace Wiaoj.Resilience.Tests.Unit.Retry;

public sealed class RetryBudgetOutcomeTests {
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_unconfirmed_distributed_debit_denies_the_extra_attempt_and_keeps_the_original_failure() {
        UncertainCounterStorage storage = new();
        IRetryBudget budget = RetryBudget.Distributed(storage, new CounterKey("retry:uncertain"), 1, TimeSpan.FromMinutes(1));
        RetryOptions options = Options(budget);
        InvalidOperationException original = new("origin failed");
        int calls = 0;

        Assert.Same(original, await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new RetryStrategy(options).ExecuteAsync("catalog", _ => {
                calls++;
                return ValueTask.FromException<int>(original);
            }, Ct).AsTask()));

        Assert.Equal(1, calls);
        // The write committed but its reply was lost; the budget must not treat that as admission.
        Assert.Equal(1, storage.Committed);
    }

    [Fact]
    public async Task Cancellation_observed_right_after_admission_does_not_dispatch_the_extra_attempt() {
        using CancellationTokenSource caller = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        CancellingBudget budget = new(caller);
        RetryOptions options = Options(budget);
        int calls = 0;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new RetryStrategy(options).ExecuteAsync("catalog", _ => {
                calls++;
                return ValueTask.FromException<int>(new InvalidOperationException("retryable"));
            }, caller.Token).AsTask());

        Assert.Equal(1, calls);
        Assert.Equal(1, budget.Calls);
    }

    private static RetryOptions Options(IRetryBudget budget) {
        RetryOptions options = new() { MaxRetryAttempts = 1, Delay = TimeSpan.Zero, Jitter = Percentage.Zero };
        options.UseRetryBudget(budget);
        return options;
    }

    private sealed class CancellingBudget(CancellationTokenSource caller) : IRetryBudget {
        private int _calls;
        public int Calls => Volatile.Read(ref this._calls);

        public ValueTask<bool> TrySpendAsync(CancellationToken cancellationToken) {
            Interlocked.Increment(ref this._calls);
            caller.Cancel();
            return ValueTask.FromResult(true);
        }
    }

    private sealed class UncertainCounterStorage : ICounterStorage {
        private int _committed;
        public int Committed => Volatile.Read(ref this._committed);

        public ValueTask<CounterLimitResult> TryIncrementAsync(
            CounterKey key, long amount, long limit, CounterExpiry expiry, CancellationToken cancellationToken) {
            Interlocked.Increment(ref this._committed);
            return ValueTask.FromException<CounterLimitResult>(new TimeoutException("The counter reply was lost."));
        }

        public ValueTask<CounterValue> AtomicIncrementAsync(CounterKey key, long amount, CounterExpiry expiry, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<CounterLimitResult> TryDecrementAsync(CounterKey key, long amount, long minLimit, CounterExpiry expiry, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<bool> TryCompareExchangeAsync(CounterKey key, CounterValue expectedValue, CounterValue newValue, CounterExpiry expiry, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<CounterValue> GetAsync(CounterKey key, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<TimeSpan?> GetTtlAsync(CounterKey key, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<IDictionary<CounterKey, CounterValue>> GetManyAsync(IEnumerable<CounterKey> keys, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask GetManyAsync(ReadOnlyMemory<CounterKey> keys, Memory<CounterValue> destination, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask DeleteAsync(CounterKey key, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask SetAsync(CounterKey key, CounterValue value, CounterExpiry expiry, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask BatchIncrementAsync(ReadOnlyMemory<CounterUpdate> updates, Memory<long> resultDestination, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
