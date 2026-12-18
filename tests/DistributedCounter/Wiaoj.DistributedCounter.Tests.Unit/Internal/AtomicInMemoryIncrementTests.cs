using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Wiaoj.DistributedCounter.Tests.Unit.Internal;

public sealed class AtomicInMemoryIncrementTests {
    private static readonly CounterKey First = new("first");
    private static readonly CounterKey Second = new("second");
    private static readonly CounterKey Third = new("third");
    private static readonly DateTimeOffset Beginning = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SuccessfulBatchPublishesResultsInOrderAndRetainsLiveExpirations() {
        FakeTimeProvider clock = new(Beginning);
        using var provider = Provider(clock);
        var storage = GetStorage(provider);
        await storage.SetAsync(First, 10, CounterExpiry.From(Window), Ct);
        await storage.SetAsync(Second, 20, CounterExpiry.From(TimeSpan.FromSeconds(1)), Ct);
        clock.Advance(TimeSpan.FromSeconds(5));

        CounterUpdate[] updates = [
            new(Second, -4, CounterExpiry.From(Window)),
            new(First, 2, CounterExpiry.Infinite),
            new(Third, 0, CounterExpiry.Infinite)
        ];
        CounterValue[] output = new CounterValue[updates.Length];
        await storage.IncrementAtomicallyAsync(updates, output, Ct);

        Assert.Equal(new long[] { -4, 12, 0 }, output.Select(result => result.Value));
        Assert.Equal(TimeSpan.FromSeconds(55), await storage.GetTtlAsync(First, Ct));
        Assert.Equal(Window, await storage.GetTtlAsync(Second, Ct));
        Assert.Null(await storage.GetTtlAsync(Third, Ct));
        Assert.Equal(12, (await storage.GetAsync(First, Ct)).Value);
    }

    [Fact]
    public async Task LateOverflowAndInvalidExpirationLeaveEveryValueTtlAndResultUnchanged() {
        FakeTimeProvider clock = new(Beginning);
        using var provider = Provider(clock);
        var storage = GetStorage(provider);
        await storage.SetAsync(First, 4, CounterExpiry.From(Window), Ct);
        await storage.SetAsync(Second, long.MaxValue, CounterExpiry.From(Window * 2), Ct);
        CounterValue[] output = [new(111), new(222)];
        CounterUpdate[] overflow = [new(First, 3, CounterExpiry.Infinite), new(Second, 1, CounterExpiry.Infinite)];
        CounterUpdate[] badExpiry = [new(First, 3, CounterExpiry.Infinite), new(Third, 1, CounterExpiry.From(TimeSpan.MaxValue))];

        await Assert.ThrowsAsync<OverflowException>(() => storage.IncrementAtomicallyAsync(overflow, output, Ct).AsTask());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => storage.IncrementAtomicallyAsync(badExpiry, output, Ct).AsTask());

        Assert.Equal(4, (await storage.GetAsync(First, Ct)).Value);
        Assert.Equal(Window, await storage.GetTtlAsync(First, Ct));
        Assert.Equal(long.MaxValue, (await storage.GetAsync(Second, Ct)).Value);
        Assert.Equal(Window * 2, await storage.GetTtlAsync(Second, Ct));
        Assert.Equal(0, (await storage.GetAsync(Third, Ct)).Value);
        Assert.Equal(new long[] { 111, 222 }, output.Select(result => result.Value));
    }

    [Fact]
    public async Task LateUnderflowOrExactExpirySentinelDoesNotPublishEarlierKeys() {
        FakeTimeProvider clock = new(Beginning);
        using var provider = Provider(clock);
        var storage = GetStorage(provider);
        await storage.SetAsync(First, 4, CounterExpiry.From(Window), Ct);
        await storage.SetAsync(Second, long.MinValue + 1, CounterExpiry.From(Window * 2), Ct);
        CounterValue[] output = [new(111), new(222)];
        CounterUpdate[] validBoundary = [new(Second, -1, CounterExpiry.Infinite)];
        await storage.IncrementAtomicallyAsync(validBoundary, new CounterValue[1], Ct);
        CounterUpdate[] underflow = [new(First, -3, CounterExpiry.Infinite), new(Second, -1, CounterExpiry.Infinite)];
        CounterUpdate[] sentinel = [new(First, -3, CounterExpiry.Infinite),
            new(Third, 1, CounterExpiry.From(DateTimeOffset.MaxValue - Beginning))];

        await Assert.ThrowsAsync<OverflowException>(() => storage.IncrementAtomicallyAsync(underflow, output, Ct).AsTask());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => storage.IncrementAtomicallyAsync(sentinel, output, Ct).AsTask());

        Assert.Equal(4, (await storage.GetAsync(First, Ct)).Value);
        Assert.Equal(Beginning + Window, clock.GetUtcNow() + (await storage.GetTtlAsync(First, Ct))!.Value);
        Assert.Equal(long.MinValue, (await storage.GetAsync(Second, Ct)).Value);
        Assert.Equal(Beginning + Window * 2, clock.GetUtcNow() + (await storage.GetTtlAsync(Second, Ct))!.Value);
        Assert.Equal(0, (await storage.GetAsync(Third, Ct)).Value);
        Assert.Equal(new long[] { 111, 222 }, output.Select(result => result.Value));
    }

    [Fact]
    public async Task InjectedClockCanInspectSameStorageBeforeAtomicAcquisition() {
        PreflightClock clock = new();
        using var provider = Provider(clock);
        var storage = GetStorage(provider);
        await storage.SetAsync(First, 5, CounterExpiry.From(Window), Ct);
        CounterValue? observed = null;
        clock.BeforeSampling = () => observed = storage.GetAsync(First, Ct).GetAwaiter().GetResult();
        CounterValue[] output = new CounterValue[1];

        await storage.IncrementAtomicallyAsync(new[] { new CounterUpdate(First, 2, CounterExpiry.Infinite) }, output, Ct);

        Assert.Equal(5, observed!.Value.Value);
        Assert.Equal(7, output[0].Value);
    }

    [Fact]
    public async Task ScalarDeleteAndGroupCommitSerializeInEitherOrder() {
        using var provider = Provider(new FakeTimeProvider(Beginning));
        var storage = GetStorage(provider);
        for(int round = 0; round < 50; round++) {
            CounterKey reset = new($"reset-{round}"), other = new($"other-{round}");
            await storage.SetAsync(reset, 7, CounterExpiry.Infinite, Ct);
            CounterUpdate[] updates = [new(reset, 1, CounterExpiry.Infinite), new(other, 1, CounterExpiry.Infinite)];
            CounterValue[] output = new CounterValue[2];
            TaskCompletionSource<bool> start = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task group = Task.Run(async () => {
                await start.Task.WaitAsync(Ct);
                await storage.IncrementAtomicallyAsync(updates, output, Ct);
            }, Ct);
            Task delete = Task.Run(async () => {
                await start.Task.WaitAsync(Ct);
                await storage.DeleteAsync(reset, Ct);
            }, Ct);

            start.SetResult(true);
            await Task.WhenAll(group, delete);
            long resetAfter = (await storage.GetAsync(reset, Ct)).Value;
            Assert.True((output[0].Value, resetAfter) is (8, 0) or (1, 1));
            Assert.Equal(1, output[1].Value);
            Assert.Equal(1, (await storage.GetAsync(other, Ct)).Value);
        }
    }

    [Fact]
    public async Task DuplicateAndDefaultPhysicalKeysAndShortOutputAreRejectedBeforeMutation() {
        using var provider = Provider(new FakeTimeProvider(Beginning));
        var storage = GetStorage(provider);
        CounterValue[] output = [new(7), new(8)];

        await storage.IncrementAtomicallyAsync(ReadOnlyMemory<CounterUpdate>.Empty, output, Ct);
        await Assert.ThrowsAsync<ArgumentException>(() => storage.IncrementAtomicallyAsync(
            new CounterUpdate[] { new(First, 1, CounterExpiry.Infinite), new(new CounterKey(" first "), 1, CounterExpiry.Infinite) },
            output, Ct).AsTask());
        await Assert.ThrowsAsync<ArgumentException>(() => storage.IncrementAtomicallyAsync(
            new CounterUpdate[] { new(First, 1, CounterExpiry.Infinite), new(default, 1, CounterExpiry.Infinite) }, output, Ct).AsTask());
        await Assert.ThrowsAsync<ArgumentException>(() => storage.IncrementAtomicallyAsync(
            new CounterUpdate[] { new(First, 1, CounterExpiry.Infinite) }, Memory<CounterValue>.Empty, Ct).AsTask());
        CounterUpdate[] beyondBound = Enumerable.Range(0, IAtomicCounterIncrementStorage.MaxKeys + 1)
            .Select(i => new CounterUpdate(new CounterKey($"excess-{i}"), 1, CounterExpiry.Infinite)).ToArray();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => storage.IncrementAtomicallyAsync(
            beyondBound, new CounterValue[beyondBound.Length], Ct).AsTask());

        Assert.Equal(0, (await storage.GetAsync(First, Ct)).Value);
        Assert.Equal(new long[] { 7, 8 }, output.Select(result => result.Value));
    }

    [Fact]
    public async Task CancellationDuringPreflightLeavesCounterAndOutputUntouched() {
        PreflightClock clock = new();
        using var provider = Provider(clock);
        var storage = GetStorage(provider);
        await storage.SetAsync(First, 5, CounterExpiry.From(Window), Ct);
        using CancellationTokenSource caller = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        clock.BeforeSampling = caller.Cancel;
        CounterValue[] output = [new(44), new(55)];
        CounterUpdate[] updates = [new(First, 1, CounterExpiry.Infinite), new(Second, 1, CounterExpiry.From(Window))];

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => storage.IncrementAtomicallyAsync(updates, output, caller.Token).AsTask());

        Assert.Equal(5, (await storage.GetAsync(First, Ct)).Value);
        Assert.Equal(Window, await storage.GetTtlAsync(First, Ct));
        Assert.Equal(0, (await storage.GetAsync(Second, Ct)).Value);
        Assert.Equal(new long[] { 44, 55 }, output.Select(result => result.Value));
    }

    [Fact]
    public async Task ReverseOrderTransactionsAndScalarWriterPreserveEveryDeltaAndReaderSnapshot() {
        using var provider = Provider(new FakeTimeProvider(Beginning));
        var storage = GetStorage(provider);
        for(int round = 0; round < 50; round++) {
            CounterKey scalar = new($"scalar-{round}"), left = new($"left-{round}"), right = new($"right-{round}");
            CounterKey[] observed = [left, right];
            CounterUpdate[] forward = [Add(scalar), Add(left), Add(right)];
            CounterUpdate[] reverse = [Add(right), Add(left), Add(scalar)];
            TaskCompletionSource<bool> gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task a = Run(() => storage.IncrementAtomicallyAsync(forward, new CounterValue[3], Ct));
            Task b = Run(() => storage.IncrementAtomicallyAsync(reverse, new CounterValue[3], Ct));
            Task c = Run(async () => { await storage.AtomicIncrementAsync(scalar, 1, CounterExpiry.Infinite, Ct); });
            Task reader = Run(async () => {
                CounterValue[] output = new CounterValue[2];
                for(int i = 0; i < 16; i++) {
                    await storage.GetManyAsync(observed, output, Ct);
                    Assert.Equal(output[0], output[1]);
                    var snapshot = await storage.GetManyAsync(observed, Ct);
                    Assert.Equal(snapshot[left], snapshot[right]);
                }
            });
            gate.SetResult(true);
            await Task.WhenAll(a, b, c, reader);
            Assert.Equal(3, (await storage.GetAsync(scalar, Ct)).Value);
            Assert.Equal(2, (await storage.GetAsync(left, Ct)).Value);
            Assert.Equal(2, (await storage.GetAsync(right, Ct)).Value);

            static CounterUpdate Add(CounterKey key) => new(key, 1, CounterExpiry.Infinite);

            Task Run(Func<ValueTask> action) => Task.Run(async () => {
                await gate.Task.WaitAsync(Ct);
                await action();
            }, Ct);
        }
    }

    [Fact]
    public async Task BufferedFlushKeepsItsPendingDeltaAndLegacyBatchRemainsPerItem() {
        using var provider = Provider(new FakeTimeProvider(Beginning));
        var storage = GetStorage(provider);
        var buffered = provider.GetRequiredService<IDistributedCounterFactory>().Create("fixture-buffered");
        Assert.Equal(CounterStrategy.Buffered, buffered.Strategy);
        await buffered.IncrementAsync(2, CounterExpiry.Infinite, Ct);
        Assert.Equal(0, (await storage.GetAsync(buffered.Key, Ct)).Value);
        await storage.IncrementAtomicallyAsync(new CounterUpdate[] { new(buffered.Key, 3, CounterExpiry.Infinite) },
            new CounterValue[1], Ct);
        await provider.GetRequiredService<IDistributedCounterService>().FlushAllAsync(Ct);
        Assert.Equal(5, (await storage.GetAsync(buffered.Key, Ct)).Value);
        await storage.SetAsync(Second, long.MaxValue, CounterExpiry.Infinite, Ct);

        CounterBatchOutcome[] outcomes = new CounterBatchOutcome[2];
        await Assert.IsAssignableFrom<ICounterBatchOutcomeStorage>(storage).BatchIncrementWithOutcomesAsync(
            new CounterUpdate[] { new(First, 1, CounterExpiry.Infinite), new(Second, 1, CounterExpiry.Infinite) }, outcomes, Ct);
        Assert.Equal(CounterBatchOutcomeStatus.Applied, outcomes[0].Status);
        Assert.Equal(CounterBatchOutcomeStatus.NotApplied, outcomes[1].Status);
        Assert.Equal(1, (await storage.GetAsync(First, Ct)).Value);
        Assert.Equal(long.MaxValue, (await storage.GetAsync(Second, Ct)).Value);
    }

    [Fact]
    public async Task ReservedFiniteDeadlineIsRejectedOnlyWhenInstallingThatDeadline() {
        using var provider = Provider(new FakeTimeProvider(Beginning));
        var storage = GetStorage(provider);
        CounterExpiry reserved = CounterExpiry.From(DateTimeOffset.MaxValue - Beginning);
        CounterUpdate[] updates = [new(First, 1, reserved)];
        long[] legacyResult = [99];

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => storage.SetAsync(First, 1, reserved, Ct).AsTask());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => storage.AtomicIncrementAsync(First, 1, reserved, Ct).AsTask());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => storage.BatchIncrementAsync(updates, legacyResult, Ct).AsTask());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => storage.TryIncrementAsync(First, 1, 10, reserved, Ct).AsTask());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => storage.TryDecrementAsync(First, 1, -10, reserved, Ct).AsTask());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => storage.TryCompareExchangeAsync(First, 0, 1, reserved, Ct).AsTask());
        Assert.Equal(99, legacyResult[0]);
        Assert.Equal(0, (await storage.GetAsync(First, Ct)).Value);

        await storage.SetAsync(Second, 3, CounterExpiry.From(Window), Ct);
        Assert.Equal(4, (await storage.AtomicIncrementAsync(Second, 1, reserved, Ct)).Value);
        Assert.True((await storage.TryIncrementAsync(Second, 1, 10, reserved, Ct)).IsAllowed);
        Assert.True((await storage.TryDecrementAsync(Second, 1, 0, reserved, Ct)).IsAllowed);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => storage.TryCompareExchangeAsync(Second, 4, 5, reserved, Ct).AsTask());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => storage.SetAsync(Second, 5, reserved, Ct).AsTask());
        Assert.Equal(4, (await storage.GetAsync(Second, Ct)).Value);
        Assert.Equal(Window, await storage.GetTtlAsync(Second, Ct));

        CounterBatchOutcome[] outcomes = new CounterBatchOutcome[2];
        await Assert.IsAssignableFrom<ICounterBatchOutcomeStorage>(storage).BatchIncrementWithOutcomesAsync(
            new CounterUpdate[] { new(First, 1, reserved), new(Third, 1, CounterExpiry.Infinite) }, outcomes, Ct);
        Assert.Equal(new CounterBatchOutcome(CounterBatchOutcomeStatus.NotApplied, 0), outcomes[0]);
        Assert.Equal(new CounterBatchOutcome(CounterBatchOutcomeStatus.Applied, 1), outcomes[1]);
        Assert.Equal(0, (await storage.GetAsync(First, Ct)).Value);
        Assert.Null(await storage.GetTtlAsync(Third, Ct));
    }

    [Fact]
    public async Task All64KeysCommitTogetherInInputOrder() {
        using var provider = Provider(new FakeTimeProvider(Beginning));
        var storage = GetStorage(provider);
        CounterUpdate[] inputs = Enumerable.Range(1, 64)
            .Select(i => new CounterUpdate(new CounterKey($"boundary-{i}"), i, CounterExpiry.From(Window))).ToArray();
        CounterValue[] results = new CounterValue[inputs.Length];
        await storage.IncrementAtomicallyAsync(inputs, results, Ct);
        var snapshot = await storage.GetManyAsync(inputs.Select(x => x.Key), Ct);
        Assert.Equal(inputs.Length, snapshot.Count);
        for(int i = 0; i < inputs.Length; i++) {
            Assert.Equal(inputs[i].Amount, results[i].Value);
            Assert.Equal(results[i], snapshot[inputs[i].Key]);
            Assert.Equal(Window, await storage.GetTtlAsync(inputs[i].Key, Ct));
        }
    }

    [Fact]
    public async Task AtomicGroupCanCommitBetweenTwoIndividuallyReportedBufferedUpdates() {
        PreflightClock clock = new();
        using var provider = Provider(clock);
        var storage = GetStorage(provider);
        var buffered = Assert.IsAssignableFrom<ICounterBatchOutcomeStorage>(storage);
        TaskCompletionSource<bool> samplingSecond = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim resume = new();
        TimeSpan timeout = TimeSpan.FromSeconds(10);
        clock.BeforeSampling = () => clock.BeforeSampling = () => {
            samplingSecond.SetResult(true);
            if(!resume.Wait(timeout, Ct)) throw new TimeoutException("Second buffered write was not resumed.");
        };
        CounterBatchOutcome[] outcomes = new CounterBatchOutcome[2];
        Task batch = Task.Run(async () => await buffered.BatchIncrementWithOutcomesAsync(
            new CounterUpdate[] { new(First, 1, CounterExpiry.Infinite), new(Second, 1, CounterExpiry.Infinite) }, outcomes, Ct), Ct);
        CounterValue[] group = new CounterValue[2];
        try {
            await samplingSecond.Task.WaitAsync(timeout, Ct);
            await storage.IncrementAtomicallyAsync(
                new CounterUpdate[] { new(First, 10, CounterExpiry.Infinite), new(Second, 10, CounterExpiry.Infinite) }, group, Ct);
        }
        finally {
            resume.Set();
            await batch;
        }
        Assert.Equal(new long[] { 11, 10 }, group.Select(x => x.Value));
        Assert.Equal(new CounterBatchOutcome(CounterBatchOutcomeStatus.Applied, 1), outcomes[0]);
        Assert.Equal(new CounterBatchOutcome(CounterBatchOutcomeStatus.Applied, 11), outcomes[1]);
        Assert.Equal(11, (await storage.GetAsync(First, Ct)).Value);
        Assert.Equal(11, (await storage.GetAsync(Second, Ct)).Value);
    }

    private static ServiceProvider Provider(TimeProvider clock) {
        ServiceCollection services = new();
        services.AddSingleton<TimeProvider>(clock);
        services.AddDistributedCounter(builder => builder.UseInMemory());
        return services.BuildServiceProvider();
    }

    private static IAtomicCounterIncrementStorage GetStorage(IServiceProvider provider) =>
        Assert.IsAssignableFrom<IAtomicCounterIncrementStorage>(provider.GetRequiredService<ICounterStorage>());

    private sealed class PreflightClock : TimeProvider {
        internal Action? BeforeSampling { get; set; }
        public override DateTimeOffset GetUtcNow() {
            Action? callback = this.BeforeSampling;
            this.BeforeSampling = null;
            callback?.Invoke();
            return Beginning;
        }
    }
}
