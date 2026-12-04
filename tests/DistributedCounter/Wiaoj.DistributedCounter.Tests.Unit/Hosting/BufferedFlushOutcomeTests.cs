using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Wiaoj.DistributedCounter.Hosting;
using Wiaoj.DistributedCounter.Internal;
using Wiaoj.DistributedCounter.Testing;

namespace Wiaoj.DistributedCounter.Tests.Unit.Hosting;

public sealed class BufferedFlushOutcomeTests {
    private static readonly CounterExpiry OriginalExpiry = CounterExpiry.FromMinutes(5);
    private static readonly CounterExpiry NewerExpiry = CounterExpiry.FromMinutes(10);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Reported_Success_Is_Not_Replayed_And_Failed_Update_Retains_Expiry() {
        FakeTimeProvider time = new();
        FakeCounterStorage storage = new(time);
        CounterAutoFlushService service = CreateService(time);
        BufferedDistributedCounter first = new("first", storage);
        BufferedDistributedCounter second = new("second", storage);
        BufferedDistributedCounter last = new("last", storage);

        await first.IncrementAsync(2, CounterExpiry.Infinite, Ct);
        storage.SetupGetValue(second.Key, new(long.MaxValue));
        await second.IncrementAsync(3, OriginalExpiry, Ct);
        await last.IncrementAsync(4, CounterExpiry.Infinite, Ct);

        await service.FlushStorageBatchAsync(storage, [first, second, last], Ct);

        Assert.Equal(2, (await storage.GetAsync(first.Key, Ct)).Value);
        Assert.Equal(4, (await storage.GetAsync(last.Key, Ct)).Value);
        Assert.Equal(long.MaxValue, (await storage.GetAsync(second.Key, Ct)).Value);

        await storage.DeleteAsync(second.Key, Ct);
        await service.FlushStorageBatchAsync(storage, [first, second, last], Ct);

        Assert.Equal(2, (await storage.GetAsync(first.Key, Ct)).Value);
        Assert.Equal(4, (await storage.GetAsync(last.Key, Ct)).Value);
        Assert.Equal(3, (await storage.GetAsync(second.Key, Ct)).Value);
        Assert.Equal(OriginalExpiry.Value, await storage.GetTtlAsync(second.Key, Ct));
        Assert.Single(storage.FlushedUpdates, update => update.Key == first.Key);
        Assert.Single(storage.FlushedUpdates, update => update.Key == last.Key);
    }

    [Fact]
    public async Task A_Later_Writer_Does_Not_Lose_Its_Expiry_When_Earlier_Flush_Is_Not_Applied() {
        FakeCounterStorage storage = new();
        BufferedDistributedCounter counter = new("writers", storage);
        await counter.IncrementAsync(2, OriginalExpiry, Ct);
        Assert.True(counter.TryBeginFlush(out CounterUpdate first));

        Assert.Equal(5, (await counter.IncrementAsync(3, NewerExpiry, Ct)).Value);
        Assert.False(counter.TryBeginFlush(out _));
        counter.FinishFlush(first, new(CounterBatchOutcomeStatus.NotApplied, 0));

        Assert.True(counter.TryBeginFlush(out CounterUpdate retry));
        Assert.Equal(5, retry.Amount);
        Assert.Equal(NewerExpiry, retry.Expiry);
        counter.FinishFlush(retry, new(CounterBatchOutcomeStatus.NotApplied, 0));
    }

    [Fact]
    public async Task A_Cancelled_Direct_Waiter_Does_Not_Overlap_Or_Steal_A_Background_Flush() {
        FakeCounterStorage storage = new();
        BufferedDistributedCounter counter = new("cancel-waiter", storage);
        await counter.IncrementAsync(2, OriginalExpiry, Ct);
        Assert.True(counter.TryBeginFlush(out CounterUpdate first));
        using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        Task waiter = counter.FlushAsync(cancel.Token).AsTask();
        Assert.False(waiter.IsCompleted);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiter);
        Assert.Equal(0, storage.AtomicIncrementCallCount);
        CounterValue result = await storage.AtomicIncrementAsync(first.Key, first.Amount, first.Expiry, Ct);
        counter.FinishFlush(first, new(CounterBatchOutcomeStatus.Applied, result.Value));

        await counter.IncrementAsync(3, CounterExpiry.Infinite, Ct);
        await counter.FlushAsync(Ct);
        Assert.Equal(5, (await storage.GetAsync(counter.Key, Ct)).Value);
        Assert.Equal(2, storage.AtomicIncrementCallCount);
    }

    [Fact]
    public async Task Cancellation_Before_Dispatch_Does_Not_Drain_Pending_Delta_Or_Expiry() {
        FakeTimeProvider time = new();
        FakeCounterStorage storage = new(time);
        CounterAutoFlushService service = CreateService(time);
        BufferedDistributedCounter counter = new("cancel-before", storage);
        await counter.IncrementAsync(4, OriginalExpiry, Ct);
        using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.FlushStorageBatchAsync(storage, [counter], cancel.Token));
        Assert.Equal(0, storage.BatchIncrementCallCount);

        await service.FlushStorageBatchAsync(storage, [counter], Ct);
        Assert.Equal(4, (await storage.GetAsync(counter.Key, Ct)).Value);
        Assert.Equal(OriginalExpiry.Value, await storage.GetTtlAsync(counter.Key, Ct));
    }

    [Fact]
    public async Task A_Legacy_Failed_Batch_Is_Not_Replayed_Even_If_A_Result_Slot_Was_Written() {
        FakeTimeProvider time = new();
        LegacyPartialStore storage = new();
        CounterAutoFlushService service = CreateService(time);
        BufferedDistributedCounter first = new("legacy-first", storage);
        BufferedDistributedCounter last = new("legacy-last", storage);
        await first.IncrementAsync(5, OriginalExpiry, Ct);
        await last.IncrementAsync(9, OriginalExpiry, Ct);

        await Assert.ThrowsAsync<TimeoutException>(() => service.FlushStorageBatchAsync(storage, [first, last], Ct));
        await service.FlushStorageBatchAsync(storage, [first, last], Ct);

        Assert.Equal(5, (await storage.GetAsync(first.Key, Ct)).Value);
        Assert.Equal(1, storage.BatchCalls);
        Assert.Equal(0, (await storage.GetAsync(last.Key, Ct)).Value);
        await Assert.ThrowsAsync<InvalidOperationException>(() => first.GetValueAsync(Ct).AsTask());
        await Assert.ThrowsAsync<InvalidOperationException>(() => last.GetValueAsync(Ct).AsTask());

        await first.SetAsync(5, CounterExpiry.Infinite, Ct);
        Assert.Equal(5, (await first.GetValueAsync(Ct)).Value);
    }

    private static CounterAutoFlushService CreateService(TimeProvider time) {
        DistributedCounterTestContext context = new(opt => opt.DefaultStrategy = CounterStrategy.Buffered);
        return new(context.Factory, Options.Create(context.Options), time, NullLogger<CounterAutoFlushService>.Instance);
    }

    private sealed class LegacyPartialStore : ICounterStorage {
        private readonly FakeCounterStorage _inner = new();
        public int BatchCalls { get; private set; }

        public async ValueTask BatchIncrementAsync(ReadOnlyMemory<CounterUpdate> updates, Memory<long> results, CancellationToken ct) {
            this.BatchCalls++;
            if(this.BatchCalls > 1) {
                await this._inner.BatchIncrementAsync(updates, results, ct);
                return;
            }
            CounterUpdate first = updates.Span[0];
            CounterValue applied = await this._inner.AtomicIncrementAsync(first.Key, first.Amount, first.Expiry, ct);
            results.Span[0] = applied.Value;
            throw new TimeoutException("The store did not confirm the whole batch.");
        }

        public ValueTask<CounterValue> AtomicIncrementAsync(CounterKey key, long amount, CounterExpiry expiry, CancellationToken ct) =>
            this._inner.AtomicIncrementAsync(key, amount, expiry, ct);
        public ValueTask<CounterLimitResult> TryIncrementAsync(CounterKey key, long amount, long limit, CounterExpiry expiry, CancellationToken ct) =>
            this._inner.TryIncrementAsync(key, amount, limit, expiry, ct);
        public ValueTask<CounterLimitResult> TryDecrementAsync(CounterKey key, long amount, long limit, CounterExpiry expiry, CancellationToken ct) =>
            this._inner.TryDecrementAsync(key, amount, limit, expiry, ct);
        public ValueTask<bool> TryCompareExchangeAsync(CounterKey key, CounterValue expected, CounterValue replacement, CounterExpiry expiry, CancellationToken ct) =>
            this._inner.TryCompareExchangeAsync(key, expected, replacement, expiry, ct);
        public ValueTask<CounterValue> GetAsync(CounterKey key, CancellationToken ct) => this._inner.GetAsync(key, ct);
        public ValueTask<TimeSpan?> GetTtlAsync(CounterKey key, CancellationToken ct) => this._inner.GetTtlAsync(key, ct);
        public ValueTask<IDictionary<CounterKey, CounterValue>> GetManyAsync(IEnumerable<CounterKey> keys, CancellationToken ct) =>
            this._inner.GetManyAsync(keys, ct);
        public ValueTask GetManyAsync(ReadOnlyMemory<CounterKey> keys, Memory<CounterValue> values, CancellationToken ct) =>
            this._inner.GetManyAsync(keys, values, ct);
        public ValueTask DeleteAsync(CounterKey key, CancellationToken ct) => this._inner.DeleteAsync(key, ct);
        public ValueTask SetAsync(CounterKey key, CounterValue value, CounterExpiry expiry, CancellationToken ct) =>
            this._inner.SetAsync(key, value, expiry, ct);
    }
}
