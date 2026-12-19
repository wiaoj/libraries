using Microsoft.Extensions.Time.Testing;
using Wiaoj.DistributedCounter.Internal.Memory;
using Wiaoj.DistributedCounter.Testing;

namespace Wiaoj.DistributedCounter.Tests.Unit.Abstractions;

public sealed class CounterSnapshotAggregationTests {
    private static readonly CounterKey Available = new("available");
    private static readonly CounterKey Reserved = new("reserved");
    private static readonly CounterKey Other = new("other");
    private static readonly CounterKey Missing = new("missing");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task UsesOneProviderSnapshotWithExactInt128ReferenceAndCanonicalDeduplication() {
        FakeTimeProvider clock = new();
        using var storage = new InMemoryCounterStorage(clock);
        await storage.SetAsync(Available, long.MaxValue, CounterExpiry.Infinite, Ct);
        await storage.SetAsync(Reserved, long.MinValue, CounterExpiry.Infinite, Ct);
        await storage.SetAsync(Other, 2, CounterExpiry.Infinite, Ct);
        await storage.SetAsync(Missing, 100, CounterExpiry.FromSeconds(1), Ct);
        clock.Advance(TimeSpan.FromSeconds(1));

        CounterAggregateSource[] keys = [
            new(storage, Available), new(storage, new CounterKey(" available ")), new(storage, Other),
            new(storage, Reserved), new(storage, Missing)
        ];
        var reference = new long[] { long.MaxValue, 2, long.MinValue, 0 };
        long sum = checked((long)reference.Aggregate((Int128)0, (total, value) => total + value));
        CounterAggregate expected = new(reference.Length, sum, reference.Min(), reference.Max());
        Assert.Equal(expected, Captured(await CounterSnapshotAggregation.TryCaptureAsync(keys, Ct)));
    }

    [Theory]
    [InlineData(long.MaxValue, 1L)]
    [InlineData(long.MinValue, -1L)]
    public async Task OnlyUnrepresentableFinalSumsOverflow(long first, long second) {
        using var storage = new InMemoryCounterStorage();
        await storage.SetAsync(Available, first, CounterExpiry.Infinite, Ct);
        await storage.SetAsync(Reserved, second, CounterExpiry.Infinite, Ct);
        CounterAggregateSource[] keys = [new(storage, Available), new(storage, Reserved)];
        await Assert.ThrowsAsync<OverflowException>(() => CounterSnapshotAggregation.TryCaptureAsync(keys, Ct).AsTask());
    }

    [Fact]
    public async Task EmptyUnsupportedAndInvalidOrMixedRequestsNeverFallBackToAnyRead() {
        var noSnapshots = new FakeCounterStorage(new NoReadClock());
        using var first = new InMemoryCounterStorage(new NoReadClock());
        using var second = new InMemoryCounterStorage(new NoReadClock());
        var unsupported = await CounterSnapshotAggregation.TryCaptureAsync(
            new CounterAggregateSource[] { new(noSnapshots, Available) }, Ct);
        Assert.Equal(CounterAggregateSnapshotStatus.Unsupported, unsupported.Status);
        Assert.Null(unsupported.Aggregate);
        Assert.Equal(0, noSnapshots.GetCallCount);

        var empty = await CounterSnapshotAggregation.TryCaptureAsync(ReadOnlyMemory<CounterAggregateSource>.Empty, Ct);
        Assert.Equal(default, Captured(empty));
        await Assert.ThrowsAsync<ArgumentException>(() => CounterSnapshotAggregation.TryCaptureAsync(
            new CounterAggregateSource[] { new(first, Available), new(second, Reserved) }, Ct).AsTask());
        await Assert.ThrowsAsync<ArgumentException>(() => CounterSnapshotAggregation.TryCaptureAsync(
            new CounterAggregateSource[] { new(first, default) }, Ct).AsTask());
        await Assert.ThrowsAsync<ArgumentException>(() => CounterSnapshotAggregation.TryCaptureAsync(
            new CounterAggregateSource[] { default }, Ct).AsTask());

        CounterAggregateSource repeated = new(first, Available);
        CounterAggregateSource[] overBudget = Enumerable.Repeat(repeated, CounterSnapshotAggregation.MaxInputs + 1).ToArray();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            CounterSnapshotAggregation.TryCaptureAsync(overBudget, Ct).AsTask());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CounterSnapshotAggregation.TryCaptureAsync(new CounterAggregateSource[] { repeated }, new CancellationToken(true)).AsTask());
    }

    [Fact]
    public async Task ExactInputBudgetStillDeduplicatesToOneRequestedKey() {
        using var storage = new InMemoryCounterStorage();
        await storage.SetAsync(Available, -7, CounterExpiry.Infinite, Ct);
        var single = new CounterAggregateSource(storage, Available);
        CounterAggregateSource[] keys = Enumerable.Repeat(single, CounterSnapshotAggregation.MaxInputs).ToArray();
        Assert.Equal(new CounterAggregate(1, -7, -7, -7), Captured(await CounterSnapshotAggregation.TryCaptureAsync(keys, Ct)));
    }

    [Fact]
    public async Task RealProviderContentionIsReturnedWithoutAStatOrBatchFallback() {
        CallbackClock clock = new();
        using var storage = new InMemoryCounterStorage(clock);
        int interferers = 0;
        void Compete() {
            interferers++;
            storage.AtomicIncrementAsync(Available, 1, CounterExpiry.Infinite, Ct).GetAwaiter().GetResult();
            clock.OnNextSample(Compete);
        }
        clock.OnNextSample(Compete);

        var result = await CounterSnapshotAggregation.TryCaptureAsync(
            new CounterAggregateSource[] { new(storage, Available), new(storage, Reserved) }, Ct);
        Assert.True(interferers > 0);
        Assert.Equal(CounterAggregateSnapshotStatus.Contended, result.Status);
        Assert.Null(result.Aggregate);
    }

    [Fact]
    public async Task CapturedAggregatesConserveActualBidirectionalMemoryTransfers() {
        using var storage = new InMemoryCounterStorage();
        const long Units = 20;
        await storage.SetAsync(Available, Units, CounterExpiry.Infinite, Ct);
        await storage.SetAsync(Reserved, Units, CounterExpiry.Infinite, Ct);
        CounterAggregateSource[] keys = [new(storage, Available), new(storage, Reserved)];
        using var start = new SemaphoreSlim(0, 3);
        var firstPair = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstObservation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int firsts = 0;

        async Task MoveAsync(CounterKey from, CounterKey to) {
            await start.WaitAsync(Ct);
            var output = new CounterValue[2];
            for(int i = 0; i < 15; i++) {
                await Task.Yield();
                var moved = await storage.TryTransferAsync(CounterTransfer.Create(from, to, 1, 0, Units * 2, CounterExpiry.Infinite), output, Ct);
                Assert.True(moved.IsCommitted);
                if(i == 0) {
                    if(Interlocked.Increment(ref firsts) == 2) firstPair.TrySetResult();
                    await firstObservation.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
                }
            }
        }
        async Task ObserveAsync() {
            await start.WaitAsync(Ct);
            await firstPair.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            try {
                AssertConserved(Captured(await CounterSnapshotAggregation.TryCaptureAsync(keys, Ct)));
            }
            finally {
                firstObservation.TrySetResult();
            }
            for(int i = 0; i < 40; i++) {
                await Task.Yield();
                var result = await CounterSnapshotAggregation.TryCaptureAsync(keys, Ct);
                if(result.Status == CounterAggregateSnapshotStatus.Captured) AssertConserved(Captured(result));
                else {
                    Assert.Equal(CounterAggregateSnapshotStatus.Contended, result.Status);
                    Assert.Null(result.Aggregate);
                }
            }
        }

        Task left = MoveAsync(Available, Reserved);
        Task right = MoveAsync(Reserved, Available);
        Task observation = ObserveAsync();
        start.Release(3);
        await Task.WhenAll(left, right, observation);
        Assert.Equal(new CounterAggregate(2, Units * 2, Units, Units),
            Captured(await CounterSnapshotAggregation.TryCaptureAsync(keys, Ct)));

        static void AssertConserved(CounterAggregate aggregate) {
            Assert.Equal(2, aggregate.Count);
            Assert.Equal(Units * 2, aggregate.Sum.Value);
            Assert.InRange(aggregate.Minimum.Value, 0L, Units);
            Assert.InRange(aggregate.Maximum.Value, Units, Units * 2);
        }
    }

    [Fact]
    public async Task CallsTheCapabilityExactlyOnceAndNeverCallsALegacyRead() {
        SnapshotReadProbe storage = new();
        CounterAggregateSource[] input = [
            new(storage, Available), new(storage, Reserved), new(storage, new CounterKey(" available ")),
            new(storage, Missing)
        ];

        CounterAggregateSnapshotResult result = await CounterSnapshotAggregation.TryCaptureAsync(input, Ct);
        Assert.Equal(new CounterAggregate(3, 3, -1, 4), Captured(result));
        Assert.Equal(1, storage.SnapshotCalls);
        Assert.Equal(0, storage.LegacyReadCalls);
        Assert.Equal(new CounterKey[] { Available, Reserved, Missing }, storage.LastKeys);
    }

    private static CounterAggregate Captured(CounterAggregateSnapshotResult result) {
        Assert.Equal(CounterAggregateSnapshotStatus.Captured, result.Status);
        return Assert.IsType<CounterAggregate>(result.Aggregate);
    }

    private sealed class SnapshotReadProbe : IConsistentCounterReadStorage {
        public int SnapshotCalls { get; private set; }
        public int LegacyReadCalls { get; private set; }
        public CounterKey[] LastKeys { get; private set; } = [];

        public ValueTask<CounterSnapshotStatus> TryReadSnapshotAsync(ReadOnlyMemory<CounterKey> keys,
            Memory<CounterValue?> destination, CancellationToken cancellationToken) {
            cancellationToken.ThrowIfCancellationRequested();
            this.SnapshotCalls++;
            this.LastKeys = keys.ToArray();
            CounterValue?[] values = [new CounterValue(4), null, new CounterValue(-1)];
            values.AsMemory().CopyTo(destination);
            return ValueTask.FromResult(CounterSnapshotStatus.Captured);
        }

        private InvalidOperationException UnexpectedRead() {
            this.LegacyReadCalls++;
            return new InvalidOperationException("A consistent aggregate must not call a legacy read.");
        }

        public ValueTask<CounterValue> GetAsync(CounterKey key, CancellationToken cancellationToken) => throw this.UnexpectedRead();
        public ValueTask<TimeSpan?> GetTtlAsync(CounterKey key, CancellationToken cancellationToken) => throw this.UnexpectedRead();
        public ValueTask<IDictionary<CounterKey, CounterValue>> GetManyAsync(
            IEnumerable<CounterKey> keys, CancellationToken cancellationToken) => throw this.UnexpectedRead();
        public ValueTask GetManyAsync(ReadOnlyMemory<CounterKey> keys, Memory<CounterValue> destination,
            CancellationToken cancellationToken) => throw this.UnexpectedRead();
        public ValueTask<CounterValue> AtomicIncrementAsync(CounterKey key, long amount, CounterExpiry expiry,
            CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<CounterLimitResult> TryIncrementAsync(CounterKey key, long amount, long limit, CounterExpiry expiry,
            CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<CounterLimitResult> TryDecrementAsync(CounterKey key, long amount, long minLimit, CounterExpiry expiry,
            CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<bool> TryCompareExchangeAsync(CounterKey key, CounterValue expectedValue, CounterValue newValue,
            CounterExpiry expiry, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask DeleteAsync(CounterKey key, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask SetAsync(CounterKey key, CounterValue value, CounterExpiry expiry,
            CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask BatchIncrementAsync(ReadOnlyMemory<CounterUpdate> updates, Memory<long> resultDestination,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class NoReadClock : TimeProvider {
        public override DateTimeOffset GetUtcNow() => throw new InvalidOperationException("No provider read was expected.");
    }

    private sealed class CallbackClock : TimeProvider {
        private readonly FakeTimeProvider _clock = new();
        private Action? _next;

        public void OnNextSample(Action callback) => Interlocked.Exchange(ref this._next, callback);

        public override DateTimeOffset GetUtcNow() {
            DateTimeOffset sample = this._clock.GetUtcNow();
            Interlocked.Exchange(ref this._next, null)?.Invoke();
            return sample;
        }
    }
}
