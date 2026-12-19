using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Wiaoj.DistributedCounter.Tests.Unit.Internal;

public sealed class AtomicInMemoryLimitTests {
    private static readonly CounterKey Root = new("root");
    private static readonly CounterKey Tenant = new("tenant");
    private static readonly CounterKey User = new("user");
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task LastTierDenialPreservesEveryValueDeadlineAndOutput() {
        FakeTimeProvider clock = new();
        using var provider = Provider(clock);
        var storage = GetStorage(provider);
        await storage.SetAsync(Root, 2, CounterExpiry.From(Window), Ct);
        await storage.SetAsync(Tenant, 3, CounterExpiry.From(Window * 2), Ct);
        await storage.SetAsync(User, 4, CounterExpiry.From(Window * 3), Ct);
        clock.Advance(TimeSpan.FromSeconds(15));
        CounterLimitUpdate[] updates = [
            new(Root, 1, 5, CounterExpiry.Infinite),
            new(Tenant, 1, 5, CounterExpiry.Infinite),
            new(User, 1, 4, CounterExpiry.Infinite)
        ];
        CounterValue[] output = [new(11), new(22), new(33)];

        var decision = await storage.TryIncrementAtomicallyAsync(updates, output, Ct);

        Assert.False(decision.IsAllowed);
        Assert.Equal(new CounterGroupLimitRejection(User, CounterGroupLimitRejectionReason.CeilingExceeded), decision.Rejection);
        Assert.Equal(new long[] { 11, 22, 33 }, output.Select(value => value.Value));
        Assert.Equal(2, (await storage.GetAsync(Root, Ct)).Value);
        Assert.Equal(3, (await storage.GetAsync(Tenant, Ct)).Value);
        Assert.Equal(4, (await storage.GetAsync(User, Ct)).Value);
        Assert.Equal(Window - TimeSpan.FromSeconds(15), await storage.GetTtlAsync(Root, Ct));
        Assert.Equal(Window * 2 - TimeSpan.FromSeconds(15), await storage.GetTtlAsync(Tenant, Ct));
        Assert.Equal(Window * 3 - TimeSpan.FromSeconds(15), await storage.GetTtlAsync(User, Ct));
    }

    [Fact]
    public async Task AdmissionIncludesEqualCeilingsAndReportsResultsInInputOrder() {
        FakeTimeProvider clock = new();
        using var provider = Provider(clock);
        var storage = GetStorage(provider);
        await storage.SetAsync(Root, 14, CounterExpiry.From(Window * 2), Ct);
        await storage.SetAsync(Tenant, 99, CounterExpiry.From(TimeSpan.FromSeconds(1)), Ct);
        clock.Advance(TimeSpan.FromSeconds(2));
        CounterLimitUpdate[] updates = [
            new(User, 8, 8, CounterExpiry.Infinite),
            new(Root, -4, 10, CounterExpiry.From(Window)),
            new(Tenant, 2, 2, CounterExpiry.From(Window))
        ];
        CounterValue[] output = new CounterValue[3];

        Assert.True((await storage.TryIncrementAtomicallyAsync(updates, output, Ct)).IsAllowed);

        Assert.Equal(new long[] { 8, 10, 2 }, output.Select(value => value.Value));
        Assert.Null(await storage.GetTtlAsync(User, Ct));
        Assert.Equal(Window * 2 - TimeSpan.FromSeconds(2), await storage.GetTtlAsync(Root, Ct));
        Assert.Equal(Window, await storage.GetTtlAsync(Tenant, Ct));
    }

    [Theory]
    [InlineData(long.MaxValue, 1)]
    [InlineData(long.MinValue, -1)]
    public async Task LateOverflowIsDifferentFromCeilingDenialAndCommitsNothing(long startingValue, long amount) {
        using var provider = Provider(new FakeTimeProvider());
        var storage = GetStorage(provider);
        await storage.SetAsync(Root, 2, CounterExpiry.From(Window), Ct);
        await storage.SetAsync(User, startingValue, CounterExpiry.From(Window * 2), Ct);
        CounterLimitUpdate[] updates = [new(Root, 1, 5, CounterExpiry.Infinite), new(User, amount, long.MaxValue, CounterExpiry.Infinite)];
        CounterValue[] output = [new(111), new(222)];

        var decision = await storage.TryIncrementAtomicallyAsync(updates, output, Ct);

        Assert.Equal(new CounterGroupLimitRejection(User, CounterGroupLimitRejectionReason.Int64Overflow), decision.Rejection);
        Assert.Equal(new long[] { 111, 222 }, output.Select(value => value.Value));
        Assert.Equal(2, (await storage.GetAsync(Root, Ct)).Value);
        Assert.Equal(startingValue, (await storage.GetAsync(User, Ct)).Value);
        Assert.Equal(Window, await storage.GetTtlAsync(Root, Ct));
        Assert.Equal(Window * 2, await storage.GetTtlAsync(User, Ct));
    }

    [Fact]
    public async Task TheFirstFailureIsDeterministicAndInvalidRequestsDoNotWrite() {
        using var provider = Provider(new FakeTimeProvider());
        var storage = GetStorage(provider);
        CounterValue[] output = [new(111), new(222)];
        CounterLimitUpdate[] bothDenied = [new(Tenant, 3, 2, CounterExpiry.Infinite), new(User, 4, 1, CounterExpiry.Infinite)];
        var denial = await storage.TryIncrementAtomicallyAsync(bothDenied, output, Ct);
        Assert.Equal(new CounterGroupLimitRejection(Tenant, CounterGroupLimitRejectionReason.CeilingExceeded), denial.Rejection);

        CounterLimitUpdate[] duplicate = [new(Root, 1, 3, CounterExpiry.Infinite), new(new CounterKey(" root "), 1, 3, CounterExpiry.Infinite)];
        await Assert.ThrowsAsync<ArgumentException>(() => storage.TryIncrementAtomicallyAsync(duplicate, output, Ct).AsTask());
        await Assert.ThrowsAsync<ArgumentException>(() => storage.TryIncrementAtomicallyAsync(bothDenied, Memory<CounterValue>.Empty, Ct).AsTask());
        CounterLimitUpdate[] badExpiry = [new(Root, 1, 3, CounterExpiry.Infinite), new(User, 1, 3, CounterExpiry.From(TimeSpan.MaxValue))];
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => storage.TryIncrementAtomicallyAsync(badExpiry, output, Ct).AsTask());
        CounterLimitUpdate[] excess = Enumerable.Range(0, IAtomicCounterIncrementStorage.MaxKeys + 1)
            .Select(i => new CounterLimitUpdate(new CounterKey($"excess-{i}"), 1, 1, CounterExpiry.Infinite)).ToArray();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => storage.TryIncrementAtomicallyAsync(excess, new CounterValue[excess.Length], Ct).AsTask());
        Assert.True((await storage.TryIncrementAtomicallyAsync(ReadOnlyMemory<CounterLimitUpdate>.Empty, output, Ct)).IsAllowed);
        Assert.Equal(new long[] { 111, 222 }, output.Select(value => value.Value));
        Assert.Equal(0, (await storage.GetAsync(Root, Ct)).Value);
        Assert.Equal(0, (await storage.GetAsync(User, Ct)).Value);
    }

    [Fact]
    public async Task All64CeilingsCanBeAdmittedInOneGroup() {
        using var provider = Provider(new FakeTimeProvider());
        var storage = GetStorage(provider);
        var updates = Enumerable.Range(1, 64)
            .Select(i => new CounterLimitUpdate(new CounterKey($"boundary-{i}"), i, i, CounterExpiry.From(Window))).ToArray();
        CounterValue[] output = new CounterValue[updates.Length];

        Assert.True((await storage.TryIncrementAtomicallyAsync(updates, output, Ct)).IsAllowed);

        var snapshot = await storage.GetManyAsync(updates.Select(update => update.Key), Ct);
        Assert.Equal(64, snapshot.Count);
        for(int i = 0; i < updates.Length; i++) {
            Assert.Equal(updates[i].Ceiling, output[i].Value);
            Assert.Equal(output[i], snapshot[updates[i].Key]);
            Assert.Equal(Window, await storage.GetTtlAsync(updates[i].Key, Ct));
        }
    }

    [Fact]
    public async Task PreflightCancellationNeverConsumesAGroupOrItsOutput() {
        using CancellationTokenSource canceled = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        using var provider = Provider(new CancelingClock(canceled));
        var storage = GetStorage(provider);
        CounterValue[] output = [new(111), new(222)];

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => storage.TryIncrementAtomicallyAsync(
            new CounterLimitUpdate[] { new(Root, 1, 2, CounterExpiry.Infinite), new(User, 1, 2, CounterExpiry.Infinite) },
            output, canceled.Token).AsTask());

        Assert.Equal(new long[] { 111, 222 }, output.Select(value => value.Value));
        Assert.Equal(0, (await storage.GetAsync(Root, Ct)).Value);
        Assert.Equal(0, (await storage.GetAsync(User, Ct)).Value);
    }

    [Fact]
    public async Task FiftyContestsAdmitOneGroupAcrossOppositeInputOrders() {
        ContentionClock clock = new(Ct);
        using var provider = Provider(clock);
        var storage = GetStorage(provider);
        for(int round = 0; round < 50; round++) {
            CounterKey shared = new($"root-{round}");
            CounterKey left = new($"left-{round}");
            CounterKey right = new($"right-{round}");
            CounterLimitUpdate[] forward = [Limit(shared), Limit(left)];
            CounterLimitUpdate[] reverse = [Limit(right), Limit(shared)];
            CounterValue[] leftOutput = [new(111), new(111)];
            CounterValue[] rightOutput = [new(222), new(222)];
            using Barrier preflight = new(participantCount: 2);
            clock.Preflight = preflight;
            CounterGroupLimitResult[] decisions;
            try {
                decisions = await Task.WhenAll(Run(forward, leftOutput), Run(reverse, rightOutput));
            }
            finally {
                clock.Preflight = null;
            }
            bool leftWon = decisions[0].IsAllowed;

            Assert.NotEqual(leftWon, decisions[1].IsAllowed);
            Assert.Equal(new CounterGroupLimitRejection(shared, CounterGroupLimitRejectionReason.CeilingExceeded),
                decisions[leftWon ? 1 : 0].Rejection);
            Assert.Equal(1, (await storage.GetAsync(shared, Ct)).Value);
            Assert.Equal(leftWon ? 1 : 0, (await storage.GetAsync(left, Ct)).Value);
            Assert.Equal(leftWon ? 0 : 1, (await storage.GetAsync(right, Ct)).Value);
            Assert.Equal(leftWon ? new long[] { 1, 1 } : new long[] { 111, 111 }, leftOutput.Select(value => value.Value));
            Assert.Equal(leftWon ? new long[] { 222, 222 } : new long[] { 1, 1 }, rightOutput.Select(value => value.Value));

            Task<CounterGroupLimitResult> Run(CounterLimitUpdate[] updates, CounterValue[] output) =>
                Task.Run(async () => await storage.TryIncrementAtomicallyAsync(updates, output, Ct), Ct);
        }

        static CounterLimitUpdate Limit(CounterKey key) => new(key, 1, 1, CounterExpiry.From(Window));
    }

    private static ServiceProvider Provider(TimeProvider clock) {
        ServiceCollection services = new();
        services.AddSingleton<TimeProvider>(clock);
        services.AddDistributedCounter(builder => builder.UseInMemory());
        return services.BuildServiceProvider();
    }

    private static IAtomicCounterGroupLimitStorage GetStorage(IServiceProvider provider) =>
        Assert.IsAssignableFrom<IAtomicCounterGroupLimitStorage>(provider.GetRequiredService<ICounterStorage>());

    private sealed class ContentionClock(CancellationToken ct) : TimeProvider {
        internal Barrier? Preflight { get; set; }

        public override DateTimeOffset GetUtcNow() {
            if(Preflight is { } barrier && !barrier.SignalAndWait(TimeSpan.FromSeconds(10), ct)) {
                throw new TimeoutException("Both contenders did not reach the preflight clock before the deadline.");
            }
            return DateTimeOffset.UnixEpoch;
        }
    }

    private sealed class CancelingClock(CancellationTokenSource target) : TimeProvider {
        public override DateTimeOffset GetUtcNow() {
            target.Cancel();
            return DateTimeOffset.UnixEpoch;
        }
    }
}
