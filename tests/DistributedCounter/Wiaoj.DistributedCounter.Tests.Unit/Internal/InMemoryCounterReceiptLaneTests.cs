using Microsoft.Extensions.Time.Testing;
using Wiaoj.DistributedCounter.Internal.Memory;
using ReceiptStatus = Wiaoj.DistributedCounter.Internal.Memory.InMemoryCounterStorage.ReceiptStatus;

namespace Wiaoj.DistributedCounter.Tests.Unit.Internal;

public sealed class InMemoryCounterReceiptLaneTests {
    private static readonly CounterKey First = new("first");
    private static readonly CounterKey Second = new("second");
    private static readonly CounterKey Third = new("third");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ConcurrentClientsCommitOneReceiptAndRepeatedPayloadReturnsThatOriginalResult() {
        using var storage = new InMemoryCounterStorage(new FakeTimeProvider());
        var clientA = storage.OpenReceiptLane(TimeSpan.FromMinutes(1), 40);
        var clientB = storage.OpenReceiptLane(TimeSpan.FromMinutes(1), 40);
        Assert.Same(clientA, clientB);
        await storage.SetAsync(First, 11, CounterExpiry.FromMinutes(2), Ct);
        using var start = new SemaphoreSlim(0, 32);
        var requests = Enumerable.Range(0, 32).Select(async i => {
            await start.WaitAsync(Ct);
            return await (i % 2 == 0 ? clientA : clientB).IncrementAsync(First, "job-1", 3, CounterExpiry.Infinite, Ct);
        }).ToArray();
        start.Release(requests.Length);
        var outcomes = await Task.WhenAll(requests);
        Assert.Single(outcomes, result => result.Status == ReceiptStatus.Committed);
        Assert.Equal(31, outcomes.Count(result => result.Status == ReceiptStatus.Replayed));
        Assert.All(outcomes, result => Assert.Equal(new CounterValue(14), result.Value));
        Assert.Equal(14L, (await storage.GetAsync(First, Ct)).Value);
        Assert.Equal(TimeSpan.FromMinutes(2), await storage.GetTtlAsync(First, Ct));

        // Ignore the original response, change the balance, and retry as an application would.
        Expect(await clientA.IncrementAsync(First, "job-2", -2, CounterExpiry.Infinite, Ct), ReceiptStatus.Committed, 12);
        Expect(await clientB.IncrementAsync(First, "job-1", 3, CounterExpiry.Infinite, Ct), ReceiptStatus.Replayed, 14);
        Expect(await clientB.IncrementAsync(First, "job-1", 4, CounterExpiry.Infinite, Ct), ReceiptStatus.PayloadMismatch);
        Expect(await clientB.IncrementAsync(First, "job-1", 3, CounterExpiry.FromTicks(1), Ct), ReceiptStatus.PayloadMismatch);
        Assert.Equal(12L, (await storage.GetAsync(First, Ct)).Value);
    }

    [Fact]
    public async Task CapacityIsGlobalToTheStorageAndReplaysNeverExtendTheExclusiveDeadline() {
        FakeTimeProvider clock = new();
        using var storage = new InMemoryCounterStorage(clock);
        var lane = storage.OpenReceiptLane(TimeSpan.FromSeconds(10), 2);

        Expect(await lane.IncrementAsync(First, "same-id", 7, CounterExpiry.Infinite, Ct), ReceiptStatus.Committed, 7);
        clock.Advance(TimeSpan.FromSeconds(2));
        Expect(await lane.IncrementAsync(Second, "same-id", 3, CounterExpiry.Infinite, Ct), ReceiptStatus.Committed, 3);
        Expect(await lane.IncrementAsync(Third, "new", 5, CounterExpiry.Infinite, Ct), ReceiptStatus.CapacityReached);
        Assert.Equal(0L, (await storage.GetAsync(Third, Ct)).Value);

        clock.Advance(TimeSpan.FromSeconds(7));
        Expect(await lane.IncrementAsync(First, "same-id", 7, CounterExpiry.Infinite, Ct), ReceiptStatus.Replayed, 7);
        Expect(await lane.IncrementAsync(Second, "same-id", 3, CounterExpiry.Infinite, Ct), ReceiptStatus.Replayed, 3);
        clock.Advance(TimeSpan.FromSeconds(1)); // First expires exactly now, Second has two seconds left.
        Expect(await lane.IncrementAsync(First, "same-id", 2, CounterExpiry.Infinite, Ct), ReceiptStatus.Committed, 9);
        Expect(await lane.IncrementAsync(Second, "same-id", 3, CounterExpiry.Infinite, Ct), ReceiptStatus.Replayed, 3);
        Expect(await lane.IncrementAsync(Third, "new", 5, CounterExpiry.Infinite, Ct), ReceiptStatus.CapacityReached);

        clock.Advance(TimeSpan.FromSeconds(2));
        Expect(await lane.IncrementAsync(Third, "new", 5, CounterExpiry.Infinite, Ct), ReceiptStatus.Committed, 5);
        Expect(await lane.IncrementAsync(First, "same-id", 2, CounterExpiry.Infinite, Ct), ReceiptStatus.Replayed, 9);
    }

    [Fact]
    public async Task ReplayNeverRecreatesLogicallyDeletedOrExpiredDataAndDoesNotRefreshTtl() {
        FakeTimeProvider clock = new();
        using var storage = new InMemoryCounterStorage(clock);
        var lane = storage.OpenReceiptLane(TimeSpan.FromMinutes(1), 8);
        CounterExpiry shortLife = CounterExpiry.FromSeconds(2);
        Expect(await lane.IncrementAsync(First, "deletion", 5, shortLife, Ct), ReceiptStatus.Committed, 5);
        Expect(await lane.IncrementAsync(Second, "expiry", 6, shortLife, Ct), ReceiptStatus.Committed, 6);

        clock.Advance(TimeSpan.FromSeconds(1));
        Expect(await lane.IncrementAsync(Second, "expiry", 6, shortLife, Ct), ReceiptStatus.Replayed, 6);
        Assert.Equal(TimeSpan.FromSeconds(1), await storage.GetTtlAsync(Second, Ct));
        await storage.DeleteAsync(First, Ct);
        Expect(await lane.IncrementAsync(First, "deletion", 5, shortLife, Ct), ReceiptStatus.Replayed, 5);
        Assert.Equal(0L, (await storage.GetAsync(First, Ct)).Value);
        Assert.Null(await storage.GetTtlAsync(First, Ct));

        clock.Advance(TimeSpan.FromSeconds(1));
        Expect(await lane.IncrementAsync(Second, "expiry", 6, shortLife, Ct), ReceiptStatus.Replayed, 6);
        Assert.Equal(0L, (await storage.GetAsync(Second, Ct)).Value);
        Assert.Null(await storage.GetTtlAsync(Second, Ct));
        Expect(await lane.IncrementAsync(Second, "fresh", -1, CounterExpiry.Infinite, Ct), ReceiptStatus.Committed, -1);
    }

    [Fact]
    public async Task OverflowAndCancelledOrInvalidRequestsDoNotConsumeIdsOrWrite() {
        using var storage = new InMemoryCounterStorage(new FakeTimeProvider());
        Assert.Throws<ArgumentOutOfRangeException>(() => storage.OpenReceiptLane(TimeSpan.Zero, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => storage.OpenReceiptLane(TimeSpan.FromMinutes(1), 257));
        var lane = storage.OpenReceiptLane(TimeSpan.FromMinutes(1), 1);
        Assert.Throws<InvalidOperationException>(() => storage.OpenReceiptLane(TimeSpan.FromSeconds(30), 1));
        CounterExpiry expiry = CounterExpiry.FromMinutes(2);
        await storage.SetAsync(First, long.MaxValue, expiry, Ct);

        Expect(await lane.IncrementAsync(First, "kept-id", 1, CounterExpiry.Infinite, Ct), ReceiptStatus.Overflow);
        Assert.Equal(long.MaxValue, (await storage.GetAsync(First, Ct)).Value);
        Assert.Equal(TimeSpan.FromMinutes(2), await storage.GetTtlAsync(First, Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => lane.IncrementAsync(First, "invalid id", 1, expiry, Ct).AsTask());
        await Assert.ThrowsAsync<ArgumentException>(() => lane.IncrementAsync(new CounterKey(new string('k', 257)),
            "valid-id", 1, expiry, Ct).AsTask());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            lane.IncrementAsync(Second, "cancelled", 1, expiry, new CancellationToken(true)).AsTask());
        Assert.Equal(0L, (await storage.GetAsync(Second, Ct)).Value);

        await storage.AtomicIncrementAsync(First, -1, CounterExpiry.Infinite, Ct);
        Expect(await lane.IncrementAsync(First, "kept-id", 1, CounterExpiry.Infinite, Ct), ReceiptStatus.Committed, long.MaxValue);
        Assert.Equal(TimeSpan.FromMinutes(2), await storage.GetTtlAsync(First, Ct));
    }

    [Fact]
    public async Task LateClockCancellationDoesNotPublishEitherBalanceOrReceipt() {
        CancellingClock clock = new();
        using var storage = new InMemoryCounterStorage(clock);
        var lane = storage.OpenReceiptLane(TimeSpan.FromMinutes(1), 1);
        CounterExpiry expiry = CounterExpiry.FromMinutes(2);
        await storage.SetAsync(First, 10, expiry, Ct);
        using CancellationTokenSource caller = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        clock.OnNextSample(caller.Cancel);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            lane.IncrementAsync(First, "late-cancel", 2, CounterExpiry.Infinite, caller.Token).AsTask());

        Assert.Equal(10L, (await storage.GetAsync(First, Ct)).Value);
        Assert.Equal(TimeSpan.FromMinutes(2), await storage.GetTtlAsync(First, Ct));
        Expect(await lane.IncrementAsync(First, "late-cancel", 2, CounterExpiry.Infinite, Ct), ReceiptStatus.Committed, 12);
        Assert.Equal(TimeSpan.FromMinutes(2), await storage.GetTtlAsync(First, Ct));
    }

    [Fact]
    public async Task SignedUnderflowLeavesBalanceAndDeadlineAndDoesNotRecordAReceipt() {
        using var storage = new InMemoryCounterStorage(new FakeTimeProvider());
        var lane = storage.OpenReceiptLane(TimeSpan.FromMinutes(1), 1);
        CounterExpiry expiry = CounterExpiry.FromMinutes(2);
        await storage.SetAsync(First, long.MinValue, expiry, Ct);

        Expect(await lane.IncrementAsync(First, "underflow", -1, CounterExpiry.Infinite, Ct), ReceiptStatus.Overflow);
        Assert.Equal(long.MinValue, (await storage.GetAsync(First, Ct)).Value);
        Assert.Equal(TimeSpan.FromMinutes(2), await storage.GetTtlAsync(First, Ct));

        await storage.AtomicIncrementAsync(First, 1, CounterExpiry.Infinite, Ct);
        Expect(await lane.IncrementAsync(First, "underflow", -1, CounterExpiry.Infinite, Ct), ReceiptStatus.Committed, long.MinValue);
        Assert.Equal(TimeSpan.FromMinutes(2), await storage.GetTtlAsync(First, Ct));
    }

    private sealed class CancellingClock : TimeProvider {
        private readonly FakeTimeProvider _clock = new();
        private Action? _nextSample;

        public void OnNextSample(Action callback) => Interlocked.Exchange(ref this._nextSample, callback);

        public override DateTimeOffset GetUtcNow() {
            DateTimeOffset sample = this._clock.GetUtcNow();
            Interlocked.Exchange(ref this._nextSample, null)?.Invoke();
            return sample;
        }
    }

    private static void Expect(InMemoryCounterStorage.ReceiptResult result, ReceiptStatus status, long? value = null) {
        Assert.Equal(status, result.Status);
        Assert.Equal(value is long actual ? new CounterValue(actual) : (CounterValue?)null, result.Value);
    }
}
