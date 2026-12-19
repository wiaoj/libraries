using Microsoft.Extensions.Time.Testing;
using Wiaoj.DistributedCounter.Internal.Memory;

namespace Wiaoj.DistributedCounter.Tests.Unit.Internal;

public sealed class AtomicInMemoryTransferTests {
    private static readonly CounterKey Source = new("available");
    private static readonly CounterKey Target = new("reserved");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task RejectsMissingSourceThenTransfersAtBothInclusiveLimitsWithoutResettingLiveDeadlines() {
        FakeTimeProvider clock = new();
        using var storage = new InMemoryCounterStorage(clock);
        CounterValue[] output = [111, 222];
        CounterTransfer move = CounterTransfer.Create(Source, Target, 3, 2, 9, CounterExpiry.FromMinutes(8));
        var missing = await storage.TryTransferAsync(move, output, Ct);
        Rejected(missing, Source, CounterTransferRejectionReason.SourceMissing);
        Assert.Equal(new CounterValue[] { 111, 222 }, output);
        Assert.Equal(0L, (await storage.GetAsync(Target, Ct)).Value);

        await storage.SetAsync(Source, 5, CounterExpiry.FromMinutes(2), Ct);
        await storage.SetAsync(Target, 6, CounterExpiry.FromMinutes(3), Ct);
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True((await storage.TryTransferAsync(move, output, Ct)).IsCommitted);
        Assert.Equal(new CounterValue[] { 2, 9 }, output);
        Assert.Equal(TimeSpan.FromMinutes(1), await storage.GetTtlAsync(Source, Ct));
        Assert.Equal(TimeSpan.FromMinutes(2), await storage.GetTtlAsync(Target, Ct));

        clock.Advance(TimeSpan.FromMinutes(1));
        Rejected(await storage.TryTransferAsync(move, output, Ct), Source, CounterTransferRejectionReason.SourceMissing);
        Assert.Equal(new CounterValue[] { 2, 9 }, output);
        Assert.Equal(9L, (await storage.GetAsync(Target, Ct)).Value);
        Assert.Equal(TimeSpan.FromMinutes(1), await storage.GetTtlAsync(Target, Ct));
    }

    [Theory]
    [InlineData(2L, 8L, 3L, long.MaxValue, CounterTransferRejectionReason.FloorNotMet)]
    [InlineData(7L, 8L, 3L, 10L, CounterTransferRejectionReason.CeilingExceeded)]
    [InlineData(7L, long.MaxValue, 1L, long.MaxValue, CounterTransferRejectionReason.Int64Overflow)]
    [InlineData(long.MinValue, 8L, 1L, long.MaxValue, CounterTransferRejectionReason.Int64Overflow)]
    public async Task RejectionChangesNeitherBalanceAbsoluteDeadlineNorOutput(long source, long destination,
        long amount, long ceiling, CounterTransferRejectionReason reason) {
        using var storage = new InMemoryCounterStorage(new FakeTimeProvider());
        await storage.SetAsync(Source, source, CounterExpiry.FromMinutes(2), Ct);
        await storage.SetAsync(Target, destination, CounterExpiry.FromMinutes(3), Ct);
        var before = new CounterValue[] { 12, 34 };
        CounterValue[] output = [.. before];
        CounterTransfer transfer = CounterTransfer.Create(Source, Target, amount, 0, ceiling, CounterExpiry.Infinite);
        CounterKey failing = reason == CounterTransferRejectionReason.FloorNotMet || source == long.MinValue
            ? Source : Target;

        Rejected(await storage.TryTransferAsync(transfer, output, Ct), failing, reason);
        Assert.Equal(before, output);
        Assert.Equal(source, (await storage.GetAsync(Source, Ct)).Value);
        Assert.Equal(destination, (await storage.GetAsync(Target, Ct)).Value);
        Assert.Equal(TimeSpan.FromMinutes(2), await storage.GetTtlAsync(Source, Ct));
        Assert.Equal(TimeSpan.FromMinutes(3), await storage.GetTtlAsync(Target, Ct));
    }

    [Fact]
    public async Task IncompatibleInputCancellationAndDestinationCreationAreExplicit() {
        using var storage = new InMemoryCounterStorage(new FakeTimeProvider());
        await storage.SetAsync(Source, 2, CounterExpiry.Infinite, Ct);
        CounterTransfer move = CounterTransfer.Create(Source, Target, 1, 0, null, CounterExpiry.FromMinutes(3));
        CounterValue[] output = [123, 456];
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            CounterTransfer.Create(Source, Target, 0, 0, null, CounterExpiry.FromMinutes(3)));
        Assert.Throws<ArgumentException>(() =>
            CounterTransfer.Create(Source, Source, 1, 0, null, CounterExpiry.FromMinutes(3)));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            storage.TryTransferAsync(move, Memory<CounterValue>.Empty, Ct).AsTask());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            storage.TryTransferAsync(move, output, new CancellationToken(true)).AsTask());
        Assert.Equal(new CounterValue[] { 123, 456 }, output);
        Assert.Equal(2L, (await storage.GetAsync(Source, Ct)).Value);

        Assert.True((await storage.TryTransferAsync(move, output, Ct)).IsCommitted);
        Assert.Equal(new CounterValue[] { 1, 1 }, output);
        Assert.Null(await storage.GetTtlAsync(Source, Ct));
        Assert.Equal(TimeSpan.FromMinutes(3), await storage.GetTtlAsync(Target, Ct));
    }

    [Fact]
    public async Task OppositeOrdersAndConcurrentObservationsNeverLoseAUnit() {
        using var storage = new InMemoryCounterStorage();
        const long Units = 17;
        CounterKey[] keys = [Source, Target];
        for(int round = 0; round < 25; round++) {
            await storage.SetAsync(Source, Units, CounterExpiry.Infinite, Ct);
            await storage.SetAsync(Target, Units, CounterExpiry.Infinite, Ct);
            using var start = new SemaphoreSlim(0, 3);
            int firstTransfers = 0;
            var firstPairAdmitted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            async Task<int> MoveManyAsync(CounterKey from, CounterKey to) {
                await start.WaitAsync(Ct);
                CounterValue[] results = new CounterValue[2];
                int admitted = 0;
                for(int i = 0; i < 32; i++) {
                    await Task.Yield();
                    var move = CounterTransfer.Create(from, to, 1, 0, Units * 2, CounterExpiry.Infinite);
                    var outcome = await storage.TryTransferAsync(move, results, Ct);
                    if(outcome.IsCommitted) {
                        admitted++;
                        Assert.InRange(results[0].Value, 0L, Units * 2);
                        Assert.InRange(results[1].Value, 0L, Units * 2);
                        Assert.Equal(Units * 2, results[0].Value + results[1].Value);
                    }
                    else Rejected(outcome, from, CounterTransferRejectionReason.FloorNotMet);
                    if(i == 0) {
                        Assert.True(outcome.IsCommitted);
                        if(Interlocked.Increment(ref firstTransfers) == 2) firstPairAdmitted.TrySetResult();
                        await firstPairAdmitted.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
                    }
                }
                return admitted;
            }
            async Task ObserveAsync() {
                await start.WaitAsync(Ct);
                CounterValue[] values = new CounterValue[2];
                for(int i = 0; i < 32; i++) {
                    await Task.Yield();
                    // Existing GetMany fences atomic groups; this is not a claim about independent scalar writes.
                    await storage.GetManyAsync(keys.AsMemory(), values, Ct);
                    Assert.Equal(Units * 2, values[0].Value + values[1].Value);
                }
            }
            Task<int> left = MoveManyAsync(Source, Target);
            Task<int> right = MoveManyAsync(Target, Source);
            Task observations = ObserveAsync();
            start.Release(3);
            await Task.WhenAll(left, right, observations);
            Assert.InRange(await left, 1, 32);
            Assert.InRange(await right, 1, 32);
            Assert.Equal(Units * 2, (await storage.GetAsync(Source, Ct)).Value + (await storage.GetAsync(Target, Ct)).Value);
        }
    }

    [Fact]
    public async Task SourceLivenessUsesTheSingleSampleTakenBeforePublication() {
        PausableClock clock = new();
        using var storage = new InMemoryCounterStorage(clock);
        await storage.SetAsync(Source, 10, CounterExpiry.FromSeconds(5), Ct);
        CounterValue[] output = new CounterValue[2];
        CounterTransfer transfer = CounterTransfer.Create(Source, Target, 4, 0, null, CounterExpiry.Infinite);

        clock.PauseNextSample();
        Task<CounterTransferResult> pending = Task.Run(
            async () => await storage.TryTransferAsync(transfer, output, Ct), Ct);
        try {
            await clock.Sampled.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            clock.Advance(TimeSpan.FromSeconds(6));
        }
        finally {
            clock.Resume.TrySetResult();
        }

        Assert.True((await pending).IsCommitted);
        Assert.Equal(new CounterValue[] { 6, 4 }, output);
        Assert.Equal(0L, (await storage.GetAsync(Source, Ct)).Value);
        Assert.Equal(4L, (await storage.GetAsync(Target, Ct)).Value);
    }

    [Fact]
    public async Task SeparateReadsCanTearWhereTheGroupedReadCannot() {
        using var storage = new InMemoryCounterStorage();
        await storage.SetAsync(Source, 6, CounterExpiry.Infinite, Ct);
        await storage.SetAsync(Target, 4, CounterExpiry.Infinite, Ct);
        CounterValue staleSource = await storage.GetAsync(Source, Ct);
        CounterTransfer move = CounterTransfer.Create(Source, Target, 2, 0, null, CounterExpiry.Infinite);
        Assert.True((await storage.TryTransferAsync(move, new CounterValue[2], Ct)).IsCommitted);
        CounterValue freshTarget = await storage.GetAsync(Target, Ct);
        Assert.Equal(12L, staleSource.Value + freshTarget.Value);

        CounterValue[] pair = new CounterValue[2];
        await storage.GetManyAsync(new CounterKey[] { Source, Target }.AsMemory(), pair, Ct);
        Assert.Equal(new CounterValue[] { 4, 6 }, pair);
    }

    private static void Rejected(CounterTransferResult result, CounterKey key,
        CounterTransferRejectionReason reason) {
        Assert.False(result.IsCommitted);
        Assert.Equal(new CounterTransferRejection(key, reason), result.Rejection);
    }

    private sealed class PausableClock : TimeProvider {
        private readonly FakeTimeProvider _clock = new();
        private int _pause;
        public TaskCompletionSource Sampled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void PauseNextSample() => Interlocked.Exchange(ref this._pause, 1);
        public void Advance(TimeSpan time) => this._clock.Advance(time);

        public override DateTimeOffset GetUtcNow() {
            DateTimeOffset sampled = this._clock.GetUtcNow();
            if(Interlocked.Exchange(ref this._pause, 0) != 0) {
                this.Sampled.TrySetResult();
                this.Resume.Task.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
            }
            return sampled;
        }
    }
}
