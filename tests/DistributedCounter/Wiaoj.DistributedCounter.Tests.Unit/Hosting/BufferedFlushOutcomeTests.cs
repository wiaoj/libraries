using Microsoft.Extensions.Logging;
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
        Assert.Equal(1, storage.AtomicIncrementCallCount);
        Assert.Equal(1, storage.BatchIncrementCallCount);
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Lost_Replacement_Acknowledgement_Quarantines_Previous_Delta(bool delete) {
        FakeTimeProvider time = new();
        LegacyPartialStore storage = new() { LoseReplacementAcknowledgement = true };
        BufferedDistributedCounter counter = new("replace", storage);
        await counter.IncrementAsync(5, OriginalExpiry, Ct);
        if(delete) {
            await Assert.ThrowsAsync<TimeoutException>(() => counter.ResetAsync(Ct).AsTask());
        }
        else {
            await Assert.ThrowsAsync<TimeoutException>(() => counter.SetAsync(12, NewerExpiry, Ct).AsTask());
        }

        await CreateService(time).FlushStorageBatchAsync(storage, [counter], Ct);
        Assert.Equal(0, storage.BatchCalls);
        Assert.Equal(delete ? 0 : 12, (await storage.GetAsync(counter.Key, Ct)).Value);
        await Assert.ThrowsAsync<InvalidOperationException>(() => counter.GetValueAsync(Ct).AsTask());
        await Assert.ThrowsAsync<InvalidOperationException>(() => counter.IncrementAsync(1, NewerExpiry, Ct).AsTask());

        await Assert.ThrowsAsync<TimeoutException>(() => counter.SetAsync(15, NewerExpiry, Ct).AsTask());
        await Assert.ThrowsAsync<InvalidOperationException>(() => counter.GetValueAsync(Ct).AsTask());
        storage.LoseReplacementAcknowledgement = false;
        await counter.SetAsync(20, CounterExpiry.Infinite, Ct);
        Assert.Equal(20, (await counter.GetValueAsync(Ct)).Value);
    }

    [Fact]
    public async Task A_Confirmed_Direct_Flush_Rejection_Does_Not_Execute_Cas_And_Retains_Expiry() {
        FakeTimeProvider time = new();
        FakeCounterStorage storage = new(time);
        BufferedDistributedCounter counter = new("direct-rejection", storage);
        storage.SetupGetValue(counter.Key, new(long.MaxValue));
        await counter.IncrementAsync(3, OriginalExpiry, Ct);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            counter.TryCompareExchangeAsync(new(long.MaxValue), new(0), NewerExpiry, Ct).AsTask());
        Assert.Equal(long.MaxValue, (await storage.GetAsync(counter.Key, Ct)).Value);

        await storage.DeleteAsync(counter.Key, Ct);
        await counter.FlushAsync(Ct);
        Assert.Equal(3, (await storage.GetAsync(counter.Key, Ct)).Value);
        Assert.Equal(OriginalExpiry.Value, await storage.GetTtlAsync(counter.Key, Ct));
        Assert.Equal(3, (await counter.GetValueAsync(Ct)).Value);
    }

    [Fact]
    public async Task Lost_Legacy_Single_Increment_Acknowledgement_Is_Not_Replayed() {
        LegacyPartialStore storage = new() { LoseSingleIncrementAcknowledgement = true };
        BufferedDistributedCounter counter = new("legacy-single", storage);
        await counter.IncrementAsync(5, OriginalExpiry, Ct);

        await Assert.ThrowsAsync<TimeoutException>(() => counter.FlushAsync(Ct).AsTask());
        await Assert.ThrowsAsync<InvalidOperationException>(() => counter.FlushAsync(Ct).AsTask());
        Assert.Equal(5, (await storage.GetAsync(counter.Key, Ct)).Value);
        Assert.False(counter.TryBeginFlush(out _));
    }

    [Fact]
    public async Task Already_Canceled_Stop_Does_Not_Dispatch_And_Cannot_Be_Retried() {
        RegisteredClock clock = new();
        LegacyPartialStore storage = new();
        BufferedDistributedCounter counter = new("expired-stop", storage);
        await counter.IncrementAsync(4, OriginalExpiry, Ct);
        RecordingLogger logger = new();
        using CounterAutoFlushService service = CreateHosted(clock, counter, logger);
        await service.StartAsync(Ct);
        await clock.Registered.Task.WaitAsync(Ct);

        await service.StopAsync(new CancellationToken(canceled: true));
        await WaitForLoopAsync(service);
        await service.StopAsync(Ct);

        Assert.Equal(0, storage.BatchCalls);
        Assert.Equal(4, (await counter.GetValueAsync(Ct)).Value);
        Assert.Empty(logger.Errors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stop_Observes_Periodic_Flush_And_Only_Flushes_Again_Within_Budget(bool expire) {
        RegisteredClock clock = new();
        TaskCompletionSource entered = NewSignal();
        TaskCompletionSource stopping = NewSignal();
        TaskCompletionSource release = NewSignal();
        LegacyPartialStore storage = new() {
            BeforeBatch = async (call, token) => {
                if(call != 1) return;
                using CancellationTokenRegistration registration = token.Register(() => stopping.TrySetResult());
                entered.TrySetResult();
                await release.Task; // Intentionally ignore the canceled periodic token.
            }
        };
        BufferedDistributedCounter first = new("periodic", storage);
        BufferedDistributedCounter next = new("final", storage);
        await first.IncrementAsync(2, OriginalExpiry, Ct);
        RecordingLogger logger = new();
        using CounterAutoFlushService service = CreateHosted(clock, [first, next], logger);
        using CancellationTokenSource budget = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        await service.StartAsync(Ct);
        try {
            await clock.Registered.Task.WaitAsync(Ct);
            clock.Advance();
            await entered.Task.WaitAsync(Ct);
            await next.IncrementAsync(3, OriginalExpiry, Ct);

            Task stop = service.StopAsync(budget.Token);
            await stopping.Task.WaitAsync(Ct);
            Task secondStop = service.StopAsync(Ct);
            Assert.False(stop.IsCompleted);
            Assert.False(secondStop.IsCompleted);
            Assert.Equal(1, storage.BatchCalls);

            if(expire) {
                await budget.CancelAsync();
                await stop.WaitAsync(Ct);
                await secondStop.WaitAsync(Ct);
                Assert.Equal(1, storage.BatchCalls);
            }

            release.TrySetResult();
            await stop.WaitAsync(Ct);
            await secondStop.WaitAsync(Ct);
            await WaitForLoopAsync(service);
            await first.IncrementAsync(7, OriginalExpiry, Ct); // A duplicate stop must not flush new pending work.
            await service.StopAsync(Ct);
            Assert.Equal(expire ? 1 : 2, storage.BatchCalls);
            Assert.Equal(2, (await storage.GetAsync(first.Key, Ct)).Value);
            Assert.Equal(expire ? 0 : 3, (await storage.GetAsync(next.Key, Ct)).Value);
            Assert.Empty(logger.Errors);
        }
        finally {
            release.TrySetResult();
        }
    }

    [Theory]
    [InlineData("host cancellation", true)]
    [InlineData("timeout", false)]
    [InlineData("timeout", true)]
    [InlineData("provider cancellation", true)]
    public async Task Final_Flush_Deadline_Is_Bounded_And_Unknown_Outcome_Is_Not_Retried(string outcome, bool expire) {
        TaskCompletionSource entered = NewSignal();
        TaskCompletionSource release = NewSignal();
        Exception? fault = outcome switch {
            "timeout" => new TimeoutException("The transport did not confirm the batch."),
            "provider cancellation" => new OperationCanceledException("The provider canceled independently."),
            "host cancellation" => null,
            _ => throw new ArgumentOutOfRangeException(nameof(outcome))
        };
        LegacyPartialStore storage = new() {
            BeforeBatch = async (_, token) => {
                entered.TrySetResult();
                await release.Task;
                if(fault is not null) throw fault;
                token.ThrowIfCancellationRequested();
            }
        };
        BufferedDistributedCounter counter = new("unknown-final", storage);
        await counter.IncrementAsync(4, OriginalExpiry, Ct);
        RecordingLogger logger = new();
        using CounterAutoFlushService service = CreateHosted(new RegisteredClock(), counter, logger);
        using CancellationTokenSource budget = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        Task stop = service.StopAsync(budget.Token);
        try {
            await entered.Task.WaitAsync(Ct);
            if(expire) {
                await budget.CancelAsync();
                await stop.WaitAsync(Ct); // Returns even though the provider is still blocked.
                Assert.False(logger.UnknownOutcome.Task.IsCompleted);
                await service.StopAsync(Ct);
                Assert.Equal(1, storage.BatchCalls);
            }
            release.TrySetResult();
            await stop.WaitAsync(Ct);
            await logger.FinalOutcomeLogged.Task.WaitAsync(Ct);
            Assert.True(logger.UnknownOutcome.Task.IsCompleted); // Lease released before diagnostics.

            await service.StopAsync(Ct);
            await service.FlushStorageBatchAsync(storage, [counter], Ct);
            Assert.Equal(1, storage.BatchCalls);
            await Assert.ThrowsAsync<InvalidOperationException>(() => counter.GetValueAsync(Ct).AsTask());
            if(fault is not null) {
                Assert.Contains(logger.Errors, item => ReferenceEquals(item.Exception, fault) &&
                    item.Message.Contains("confirmed unapplied: 0", StringComparison.Ordinal));
            }
            else {
                Assert.Empty(logger.Errors);
            }
        }
        finally {
            release.TrySetResult();
        }
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static Task WaitForLoopAsync(CounterAutoFlushService service) =>
        Assert.IsAssignableFrom<Task>(service.ExecuteTask).WaitAsync(Ct);

    private static CounterAutoFlushService CreateHosted(RegisteredClock clock, BufferedDistributedCounter counter,
        RecordingLogger logger) => CreateHosted(clock, [counter], logger);

    private static CounterAutoFlushService CreateHosted(RegisteredClock clock, BufferedDistributedCounter[] counters,
        RecordingLogger logger) =>
        new(new FixedCounterSource(counters), Options.Create(new DistributedCounterOptions {
            AutoFlushInterval = RegisteredClock.Interval
        }), clock, logger);

    private sealed class RegisteredClock : TimeProvider {
        public static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);
        private readonly FakeTimeProvider _clock = new();
        public TaskCompletionSource Registered { get; } = NewSignal();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) {
            ITimer timer = this._clock.CreateTimer(callback, state, dueTime, period);
            this.Registered.TrySetResult();
            return timer;
        }

        public void Advance() => this._clock.Advance(Interval);
    }

    private sealed class RecordingLogger : ILogger<CounterAutoFlushService> {
        public System.Collections.Concurrent.ConcurrentQueue<(Exception? Exception, string Message)> Errors { get; } = new();
        public TaskCompletionSource UnknownOutcome { get; } = NewSignal();
        public TaskCompletionSource FinalOutcomeLogged { get; } = NewSignal();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) {
            string message = formatter(state, exception);
            if(logLevel == LogLevel.Error) {
                this.Errors.Enqueue((exception, message));
            }
            if(logLevel == LogLevel.Warning && message.Contains("has an unknown storage outcome", StringComparison.Ordinal)) {
                this.UnknownOutcome.TrySetResult();
            }
            // Wait for the final shutdown handler, not the earlier batch warning. Its terminal
            // diagnostic follows all batch cleanup and classification, including any error log.
            if((logLevel == LogLevel.Debug && message == "The final distributed counter flush was canceled during shutdown.") ||
                (logLevel == LogLevel.Error && message == "Final batch flush failed during shutdown.")) {
                this.FinalOutcomeLogged.TrySetResult();
            }
        }
    }

    private sealed class FixedCounterSource(BufferedDistributedCounter[] counters) :
        IDistributedCounterFactory, IBufferedCounterSource {
        private BufferedDistributedCounter[] _counters = counters;

        public IEnumerable<BufferedDistributedCounter> GetBufferedCounters() => Volatile.Read(ref this._counters);
        public IEnumerable<IDistributedCounter> GetAllTrackedCounters() => Volatile.Read(ref this._counters);
        public void ClearCache() => Volatile.Write(ref this._counters, []);
        public IDistributedCounter Create(string name) => throw new NotSupportedException();
        public IDistributedCounter Create<TTag>() where TTag : notnull => throw new NotSupportedException();
        public IDistributedCounter Create<TKey>(string name, TKey key) where TKey : notnull => throw new NotSupportedException();
        public IDistributedCounter Create<TTag, TKey>(TKey key) where TTag : notnull where TKey : notnull =>
            throw new NotSupportedException();
    }

    private static CounterAutoFlushService CreateService(TimeProvider time) {
        DistributedCounterTestContext context = new(opt => opt.DefaultStrategy = CounterStrategy.Buffered);
        return new(context.Factory, Options.Create(context.Options), time, NullLogger<CounterAutoFlushService>.Instance);
    }

    private sealed class LegacyPartialStore : ICounterStorage {
        private readonly FakeCounterStorage _inner = new();
        private int _batchCalls;
        public int BatchCalls => Volatile.Read(ref this._batchCalls);
        public Func<int, CancellationToken, ValueTask>? BeforeBatch { get; init; }
        public bool LoseReplacementAcknowledgement { get; set; }
        public bool LoseSingleIncrementAcknowledgement { get; set; }

        public async ValueTask BatchIncrementAsync(ReadOnlyMemory<CounterUpdate> updates, Memory<long> results, CancellationToken ct) {
            int call = Interlocked.Increment(ref this._batchCalls);
            if(this.BeforeBatch is { } beforeBatch) {
                await beforeBatch(call, ct);
                await this._inner.BatchIncrementAsync(updates, results, CancellationToken.None);
                return;
            }
            if(call > 1) {
                await this._inner.BatchIncrementAsync(updates, results, ct);
                return;
            }
            CounterUpdate first = updates.Span[0];
            CounterValue applied = await this._inner.AtomicIncrementAsync(first.Key, first.Amount, first.Expiry, ct);
            results.Span[0] = applied.Value;
            throw new TimeoutException("The store did not confirm the whole batch.");
        }

        public async ValueTask<CounterValue> AtomicIncrementAsync(CounterKey key, long amount, CounterExpiry expiry, CancellationToken ct) {
            CounterValue result = await this._inner.AtomicIncrementAsync(key, amount, expiry, ct);
            if(this.LoseSingleIncrementAcknowledgement) throw new TimeoutException("The store did not confirm the increment.");
            return result;
        }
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
        public async ValueTask DeleteAsync(CounterKey key, CancellationToken ct) {
            await this._inner.DeleteAsync(key, ct);
            if(this.LoseReplacementAcknowledgement) throw new TimeoutException("The store did not confirm the reset.");
        }

        public async ValueTask SetAsync(CounterKey key, CounterValue value, CounterExpiry expiry, CancellationToken ct) {
            await this._inner.SetAsync(key, value, expiry, ct);
            if(this.LoseReplacementAcknowledgement) throw new TimeoutException("The store did not confirm the set.");
        }
    }
}
