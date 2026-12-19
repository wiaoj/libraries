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
        CounterTransfer move = new(Source, Target, 3, 2, 9, CounterExpiry.FromMinutes(8));
        var missing = await storage.TryTransferAsync(move, output, Ct);
        Rejected(missing, Source, CounterGroupLimitRejectionReason.SourceMissing);
        Assert.Equal(new CounterValue[] { 111, 222 }, output);
        Assert.Equal(0L, (await storage.GetAsync(Target, Ct)).Value);

        await storage.SetAsync(Source, 5, CounterExpiry.FromMinutes(2), Ct);
        await storage.SetAsync(Target, 6, CounterExpiry.FromMinutes(3), Ct);
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True((await storage.TryTransferAsync(move, output, Ct)).IsAllowed);
        Assert.Equal(new CounterValue[] { 2, 9 }, output);
        Assert.Equal(TimeSpan.FromMinutes(1), await storage.GetTtlAsync(Source, Ct));
        Assert.Equal(TimeSpan.FromMinutes(2), await storage.GetTtlAsync(Target, Ct));

        clock.Advance(TimeSpan.FromMinutes(1));
        Rejected(await storage.TryTransferAsync(move, output, Ct), Source, CounterGroupLimitRejectionReason.SourceMissing);
        Assert.Equal(new CounterValue[] { 2, 9 }, output);
        Assert.Equal(9L, (await storage.GetAsync(Target, Ct)).Value);
        Assert.Equal(TimeSpan.FromMinutes(1), await storage.GetTtlAsync(Target, Ct));
    }

    [Theory]
    [InlineData(2L, 8L, 3L, long.MaxValue, CounterGroupLimitRejectionReason.FloorNotMet)]
    [InlineData(7L, 8L, 3L, 10L, CounterGroupLimitRejectionReason.CeilingExceeded)]
    [InlineData(7L, long.MaxValue, 1L, long.MaxValue, CounterGroupLimitRejectionReason.Int64Overflow)]
    [InlineData(long.MinValue, 8L, 1L, long.MaxValue, CounterGroupLimitRejectionReason.Int64Overflow)]
    public async Task RejectionChangesNeitherBalanceAbsoluteDeadlineNorOutput(long source, long destination,
        long amount, long ceiling, CounterGroupLimitRejectionReason reason) {
        using var storage = new InMemoryCounterStorage(new FakeTimeProvider());
        await storage.SetAsync(Source, source, CounterExpiry.FromMinutes(2), Ct);
        await storage.SetAsync(Target, destination, CounterExpiry.FromMinutes(3), Ct);
        var before = new CounterValue[] { 12, 34 };
        CounterValue[] output = [.. before];
        CounterTransfer transfer = new(Source, Target, amount, 0, ceiling, CounterExpiry.Infinite);
        CounterKey failing = reason == CounterGroupLimitRejectionReason.FloorNotMet || source == long.MinValue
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
        CounterTransfer move = new(Source, Target, 1, 0, null, CounterExpiry.FromMinutes(3));
        CounterValue[] output = [123, 456];
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            storage.TryTransferAsync(move with { Amount = 0 }, output, Ct).AsTask());
        await Assert.ThrowsAsync<ArgumentException>(() =>
            storage.TryTransferAsync(move with { Destination = Source }, output, Ct).AsTask());
        await Assert.ThrowsAsync<ArgumentException>(() =>
            storage.TryTransferAsync(move, Memory<CounterValue>.Empty, Ct).AsTask());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            storage.TryTransferAsync(move, output, new CancellationToken(true)).AsTask());
        Assert.Equal(new CounterValue[] { 123, 456 }, output);
        Assert.Equal(2L, (await storage.GetAsync(Source, Ct)).Value);

        Assert.True((await storage.TryTransferAsync(move, output, Ct)).IsAllowed);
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
            async Task MoveManyAsync(CounterKey from, CounterKey to) {
                await start.WaitAsync(Ct);
                CounterValue[] results = new CounterValue[2];
                for(int i = 0; i < 32; i++) {
                    await Task.Yield();
                    var move = new CounterTransfer(from, to, 1, 0, Units * 2, CounterExpiry.Infinite);
                    var outcome = await storage.TryTransferAsync(move, results, Ct);
                    if(outcome.IsAllowed) {
                        Assert.InRange(results[0].Value, 0L, Units * 2);
                        Assert.InRange(results[1].Value, 0L, Units * 2);
                        Assert.Equal(Units * 2, results[0].Value + results[1].Value);
                    }
                    else Rejected(outcome, from, CounterGroupLimitRejectionReason.FloorNotMet);
                }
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
            Task left = MoveManyAsync(Source, Target);
            Task right = MoveManyAsync(Target, Source);
            Task observations = ObserveAsync();
            start.Release(3);
            await Task.WhenAll(left, right, observations);
            Assert.Equal(Units * 2, (await storage.GetAsync(Source, Ct)).Value + (await storage.GetAsync(Target, Ct)).Value);
        }
    }

    private static void Rejected(CounterGroupLimitResult result, CounterKey key,
        CounterGroupLimitRejectionReason reason) {
        Assert.False(result.IsAllowed);
        Assert.Equal(new CounterGroupLimitRejection(key, reason), result.Rejection);
    }
}
