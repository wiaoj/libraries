using GroupRejectionReason = Wiaoj.DistributedCounter.StackExchangeRedis.Internal.RedisGroupedCounterWriter.GroupRejectionReason;
using StackExchange.Redis;
using Testcontainers.Redis;
using Wiaoj.DistributedCounter.StackExchangeRedis.Internal;

namespace Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Storage;

public sealed class RedisGroupedCounterCeilingTests {
    [Fact]
    public async Task InclusiveCeilingsRejectWholeGroupsAndRetainOriginalState() {
        using CancellationTokenSource deadline =
            CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(2));
        CancellationToken ct = deadline.Token;
        // This test cannot target WIAOJ_TEST_REDIS or leave keys in a shared instance.
        await using RedisContainer redis = new RedisBuilder("redis:7-alpine").Build();
        await redis.StartAsync(ct);
        await using ConnectionMultiplexer firstConnection = await ConnectionMultiplexer.ConnectAsync(redis.GetConnectionString());
        await using ConnectionMultiplexer secondConnection = await ConnectionMultiplexer.ConnectAsync(redis.GetConnectionString());
        IDatabase firstDb = firstConnection.GetDatabase();
        var firstStorage = new RedisCounterStorage(firstConnection, RedisScalarKeyspace.ReserveGroupedPrefix);
        var secondStorage = new RedisCounterStorage(secondConnection, RedisScalarKeyspace.ReserveGroupedPrefix);

        RedisGroupedCounterWriter exact = firstStorage.OpenGroup("exact");
        async Task<long> ExpiryAsync() =>
            (long)await firstDb.ExecuteAsync("PEXPIRETIME", exact.PackedKey.ToString()).WaitAsync(ct);
        const long high = 9_007_199_254_740_993;
        CounterExpiry finite = CounterExpiry.FromMinutes(2);
        var seeded = await exact.IncrementAsync(new RedisGroupedCounterWriter.Entry[] {
            new(exact, "first", long.MaxValue, finite),
            new(exact, "last", -high, finite) { Ceiling = -high }
        }, ct);
        Assert.Equal(RedisGroupedCounterWriter.Status.Committed, seeded.Status);
        Assert.Equal(new long[] { long.MaxValue, -high }, seeded.Values);
        Assert.Null(seeded.Rejection);
        RedisValue original = await firstDb.StringGetAsync(exact.PackedKey).WaitAsync(ct);
        long originalExpiry = await ExpiryAsync();
        Assert.True(originalExpiry > 0);

        var denied = await exact.IncrementAsync(new RedisGroupedCounterWriter.Entry[] {
            new(exact, "first", -1, CounterExpiry.Infinite),
            new(exact, "last", 1, CounterExpiry.Infinite) { Ceiling = -high }
        }, ct);
        AssertRejected(denied, 1, GroupRejectionReason.CeilingExceeded);
        Assert.Equal(original, await firstDb.StringGetAsync(exact.PackedKey).WaitAsync(ct));
        Assert.Equal(originalExpiry, await ExpiryAsync());

        var overflow = await exact.IncrementAsync(new RedisGroupedCounterWriter.Entry[] {
            new(exact, "last", 1, CounterExpiry.Infinite),
            new(exact, "first", 1, CounterExpiry.Infinite) { Ceiling = long.MaxValue }
        }, ct);
        AssertRejected(overflow, 1, GroupRejectionReason.Int64Overflow);
        Assert.Equal(original, await firstDb.StringGetAsync(exact.PackedKey).WaitAsync(ct));
        Assert.Equal(originalExpiry, await ExpiryAsync());

        for(int round = 0; round < 24; round++) {
            string group = $"race-{round}";
            RedisGroupedCounterWriter first = firstStorage.OpenGroup(group);
            RedisGroupedCounterWriter second = secondStorage.OpenGroup(group);
            using var start = new SemaphoreSlim(0, 2);
            async Task<RedisGroupedCounterWriter.Outcome> ChargeAsync(RedisGroupedCounterWriter writer, string before,
                string last) {
                await start.WaitAsync(ct);
                return await writer.IncrementAsync(new RedisGroupedCounterWriter.Entry[] {
                    new(writer, before, 1, finite) { Ceiling = 1 },
                    new(writer, last, 1, finite) { Ceiling = 1 }
                }, ct);
            }
            Task<RedisGroupedCounterWriter.Outcome> left = ChargeAsync(first, "global", "user");
            Task<RedisGroupedCounterWriter.Outcome> right = ChargeAsync(second, "user", "global");
            start.Release(2);
            var outcomes = await Task.WhenAll(left, right);
            var committed = Assert.Single(outcomes, outcome => outcome.Status == RedisGroupedCounterWriter.Status.Committed);
            Assert.Equal(new long[] { 1, 1 }, committed.Values);
            var rejected = Assert.Single(outcomes, outcome => outcome.Status == RedisGroupedCounterWriter.Status.Rejected);
            AssertRejected(rejected, 0, GroupRejectionReason.CeilingExceeded);
            var final = await first.IncrementAsync(new RedisGroupedCounterWriter.Entry[] {
                new(first, "global", 0, finite),
                new(first, "user", 0, finite)
            }, ct);
            Assert.Equal(new long[] { 1, 1 }, final.Values);
        }
    }

    [Theory]
    [InlineData("ceiling", "01")]
    [InlineData("ceiling", "02")]
    [InlineData("ceiling", "+2")]
    [InlineData("ceiling", "2 ")]
    [InlineData("ceiling", "0")]
    [InlineData("ceiling", "3")]
    [InlineData("ceiling", "1")]
    [InlineData("overflow", "01")]
    [InlineData("overflow", "2147483648")]
    public void MalformedOrImpossibleRejectionIsUnknown(string reason, string ordinal) {
        RedisValue[] submitted = ["unbounded", 1, 0, "", "", "limited", 1, 0, 0, ""];
        var outcome = RedisGroupedCounterWriter.ParseReply([reason, ordinal], submitted);
        Assert.Equal(RedisGroupedCounterWriter.Status.Unknown, outcome.Status);
        Assert.Null(outcome.Rejection);
        Assert.Null(outcome.Values);
    }

    [Fact]
    public void CanonicalRejectionMatchesTheCapturedArguments() {
        RedisValue[] submitted = ["unbounded", 1, 0, "", "", "limited", 1, 0, 0, ""];
        AssertRejected(RedisGroupedCounterWriter.ParseReply(["ceiling", "2"], submitted), 1,
            GroupRejectionReason.CeilingExceeded);
        AssertRejected(RedisGroupedCounterWriter.ParseReply(["overflow", "1"], submitted), 0,
            GroupRejectionReason.Int64Overflow);
    }

    private static void AssertRejected(RedisGroupedCounterWriter.Outcome outcome, int index,
        GroupRejectionReason reason) {
        Assert.Equal(RedisGroupedCounterWriter.Status.Rejected, outcome.Status);
        Assert.Null(outcome.Values);
        Assert.Equal(new RedisGroupedCounterWriter.BoundRejection(index, reason), outcome.Rejection);
    }
}
