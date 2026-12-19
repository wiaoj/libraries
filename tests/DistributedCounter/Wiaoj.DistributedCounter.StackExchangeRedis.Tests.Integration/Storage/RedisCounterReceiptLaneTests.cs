using System.Globalization;
using System.Net;
using System.Text.Json;
using StackExchange.Redis;
using Testcontainers.Redis;
using Wiaoj.DistributedCounter.StackExchangeRedis.Internal;
using Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Fixtures;
using Lane = Wiaoj.DistributedCounter.StackExchangeRedis.Internal.RedisCounterStorage.ReceiptLane;
using ReceiptOperation = Wiaoj.DistributedCounter.StackExchangeRedis.Internal.RedisCounterStorage.ReceiptOperation;
using ReceiptOutcome = Wiaoj.DistributedCounter.StackExchangeRedis.Internal.RedisCounterStorage.ReceiptOutcome;
using ReceiptStatus = Wiaoj.DistributedCounter.StackExchangeRedis.Internal.RedisCounterStorage.ReceiptStatus;

namespace Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Storage;

public sealed class RedisCounterReceiptLaneTests {
    [Fact]
    public async Task OwnedRedisCommitsBalanceAndScopedReceiptsWithoutReplayingAmbiguousDispatch() {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromMinutes(3));
        CancellationToken ct = limit.Token;
        // This fixture never uses WIAOJ_TEST_REDIS.
        await using RedisContainer redis = new RedisBuilder("redis:7-alpine").Build();
        await redis.StartAsync(ct);
        string connection = redis.GetConnectionString();
        await using ConnectionMultiplexer clientA = await ConnectionMultiplexer.ConnectAsync(connection).WaitAsync(ct);
        await using ConnectionMultiplexer clientB = await ConnectionMultiplexer.ConnectAsync(connection).WaitAsync(ct);
        var first = new RedisCounterStorage(clientA, RedisScalarKeyspace.ReserveGroupedPrefix);
        var second = new RedisCounterStorage(clientB, RedisScalarKeyspace.ReserveGroupedPrefix);
        IDatabase observer = clientA.GetDatabase();

        await VerifyIsolationAsync(first, clientB, observer, ct);
        await VerifyCompetingReceiptsAsync(first, second, observer, ct);
        await VerifyResetExpiryAndOverflowAsync(first, observer, ct);
        await VerifyLostAcknowledgementAsync(first, second, observer, connection, ct);
    }

    [Theory]
    [InlineData(false, "committed", "-9223372036854775808", (int)ReceiptStatus.Committed, long.MinValue)]
    [InlineData(false, "replayed", "0", (int)ReceiptStatus.Replayed, 0L)]
    [InlineData(true, "committed", "1", (int)ReceiptStatus.Unknown, null)]
    [InlineData(true, "replayed", "0", (int)ReceiptStatus.Unknown, null)]
    [InlineData(false, "committed", "01", (int)ReceiptStatus.Unknown, null)]
    [InlineData(false, "replayed", "9223372036854775808", (int)ReceiptStatus.Unknown, null)]
    [InlineData(true, "reset", "0", (int)ReceiptStatus.Unknown, null)]
    public void ValueReplyMustMatchCapturedModeAndCanonicalValue(bool isReset, string status, string value,
        int expected, long? number) =>
        Expect(Lane.Parse(isReset ? ReceiptOperation.Reset : ReceiptOperation.Increment, [status, value]),
            (ReceiptStatus)expected, number);

    [Theory]
    [InlineData(false, "mismatch", (int)ReceiptStatus.PayloadMismatch)]
    [InlineData(false, "capacity", (int)ReceiptStatus.CapacityReached)]
    [InlineData(false, "overflow", (int)ReceiptStatus.Overflow)]
    [InlineData(false, "invalid", (int)ReceiptStatus.InvalidState)]
    [InlineData(false, "policy", (int)ReceiptStatus.PolicyMismatch)]
    [InlineData(false, "reset", (int)ReceiptStatus.Unknown)]
    [InlineData(true, "reset", (int)ReceiptStatus.Reset)]
    [InlineData(true, "invalid", (int)ReceiptStatus.InvalidState)]
    [InlineData(true, "policy", (int)ReceiptStatus.PolicyMismatch)]
    [InlineData(true, "mismatch", (int)ReceiptStatus.Unknown)]
    [InlineData(true, "capacity", (int)ReceiptStatus.Unknown)]
    [InlineData(true, "overflow", (int)ReceiptStatus.Unknown)]
    public void StatusReplyMustBeReachableForCapturedMode(bool isReset, string status, int expected) =>
        Expect(Lane.Parse(isReset ? ReceiptOperation.Reset : ReceiptOperation.Increment, [status]), (ReceiptStatus)expected);

    private static async Task VerifyIsolationAsync(RedisCounterStorage managed, IConnectionMultiplexer connection,
        IDatabase observer, CancellationToken ct) {
        TimeSpan retention = TimeSpan.FromMinutes(2);
        var legacy = new RedisCounterStorage(connection);
        Assert.Throws<InvalidOperationException>(() => legacy.OpenReceiptLane("isolation", retention, 2));
        Assert.Throws<ArgumentException>(() => managed.OpenReceiptLane("receipt:r1:isolation", retention, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => managed.OpenReceiptLane("isolation", TimeSpan.FromTicks(1), 2));
        Lane lane = managed.OpenReceiptLane("isolation", retention, 2);
        RedisGroupedCounterWriter group = managed.OpenGroup("isolation");
        Assert.NotEqual(group.PackedKey, lane.PackedKey);
        await Assert.ThrowsAsync<ArgumentException>(() => managed.AtomicIncrementAsync(new CounterKey(lane.PackedKey.ToString()),
            1, CounterExpiry.Infinite, ct).AsTask());

        var added = await group.IncrementAsync(new RedisGroupedCounterWriter.Entry[] {
            new(group, new CounterKey("value"), 7, CounterExpiry.Infinite)
        }, ct);
        Assert.Equal(RedisGroupedCounterWriter.Status.Committed, added.Status);
        RedisValue g1 = await observer.StringGetAsync(group.PackedKey).WaitAsync(ct);
        Expect(await lane.IncrementAsync("separate", 3, CounterExpiry.Infinite, ct), ReceiptStatus.Committed, 3);
        Assert.Equal(g1, await observer.StringGetAsync(group.PackedKey).WaitAsync(ct));

        Lane foreign = managed.OpenReceiptLane("foreign", retention, 2);
        Assert.True(await observer.StringSetAsync(foreign.PackedKey, g1).WaitAsync(ct));
        Expect(await foreign.IncrementAsync("must-not-migrate", 1, CounterExpiry.Infinite, ct), ReceiptStatus.InvalidState);
        Assert.Equal(g1, await observer.StringGetAsync(foreign.PackedKey).WaitAsync(ct));
    }

    private static async Task VerifyCompetingReceiptsAsync(RedisCounterStorage first, RedisCounterStorage second,
        IDatabase observer, CancellationToken ct) {
        TimeSpan retention = TimeSpan.FromMinutes(2);
        CounterExpiry expiry = CounterExpiry.FromSeconds(30);
        Lane a = first.OpenReceiptLane("contended", retention, 3), b = second.OpenReceiptLane("contended", retention, 3);
        const long Large = 9_007_199_254_740_993;
        var duplicate = await RaceAsync(() => a.IncrementAsync("same", Large, expiry, ct),
            () => b.IncrementAsync("same", Large, expiry, ct), ct);
        Expect(Assert.Single(duplicate, item => item.Status == ReceiptStatus.Committed), ReceiptStatus.Committed, Large);
        Expect(Assert.Single(duplicate, item => item.Status == ReceiptStatus.Replayed), ReceiptStatus.Replayed, Large);

        var independent = await RaceAsync(() => a.IncrementAsync("different-a", -3, expiry, ct),
            () => b.IncrementAsync("different-b", 2, expiry, ct), ct);
        Assert.All(independent, item => Assert.Equal(ReceiptStatus.Committed, item.Status));
        RedisValue before = await observer.StringGetAsync(a.PackedKey).WaitAsync(ct);
        long deadline = await ExpiryAsync(observer, a, ct);
        Assert.Equal(Large - 1, Balance(before));
        Assert.True(deadline > 0);

        Expect(await b.IncrementAsync("same", Large, expiry, ct), ReceiptStatus.Replayed, Large);
        Expect(await b.IncrementAsync("same", Large + 1, expiry, ct), ReceiptStatus.PayloadMismatch);
        Expect(await b.IncrementAsync("same", Large, CounterExpiry.Infinite, ct), ReceiptStatus.PayloadMismatch);
        Expect(await b.IncrementAsync("no-room", 1, expiry, ct), ReceiptStatus.CapacityReached);
        Lane incompatible = second.OpenReceiptLane("contended", retention + TimeSpan.FromMilliseconds(1), 3);
        Expect(await incompatible.IncrementAsync("same", Large, expiry, ct), ReceiptStatus.PolicyMismatch);
        Expect(await a.IncrementAsync("cancelled", 1, expiry, new CancellationToken(true)), ReceiptStatus.NotDispatched);
        Assert.Equal(before, await observer.StringGetAsync(a.PackedKey).WaitAsync(ct));
        Assert.Equal(deadline, await ExpiryAsync(observer, a, ct));
    }

    private static async Task VerifyResetExpiryAndOverflowAsync(RedisCounterStorage storage, IDatabase observer,
        CancellationToken ct) {
        TimeSpan retention = TimeSpan.FromMinutes(2);
        CounterExpiry expiry = CounterExpiry.FromSeconds(30);
        Lane reset = storage.OpenReceiptLane("reset", retention, 3);
        Expect(await reset.IncrementAsync("before-reset", 7, expiry, ct), ReceiptStatus.Committed, 7);
        long receiptExpiry = await ExpiryAsync(observer, reset, ct);
        Expect(await reset.ResetAsync(ct), ReceiptStatus.Reset);
        RedisValue cleared = await observer.StringGetAsync(reset.PackedKey).WaitAsync(ct);
        Assert.Null(Balance(cleared));
        Expect(await reset.IncrementAsync("before-reset", 7, expiry, ct), ReceiptStatus.Replayed, 7);
        Assert.Equal(cleared, await observer.StringGetAsync(reset.PackedKey).WaitAsync(ct));
        Assert.Equal(receiptExpiry, await ExpiryAsync(observer, reset, ct));

        Lane expired = storage.OpenReceiptLane("expired", retention, 3);
        RedisResult[] time = (RedisResult[])(await observer.ExecuteAsync("TIME").WaitAsync(ct))!;
        string future = ((long)time[0] * 1_000 + (long)time[1] / 1_000 + 120_000).ToString(CultureInfo.InvariantCulture);
        RedisValue seeded = $$"""r1:[1,120000,3,["9",1],["r",["live","5",0,"17",{{future}}],["old","1",0,"9",1],["prune","-1",0,"2",1]]]""";
        await observer.ExecuteAsync("SET", expired.PackedKey.ToString(), seeded.ToString(), "PXAT", future).WaitAsync(ct);
        Expect(await expired.IncrementAsync("live", 5, CounterExpiry.Infinite, ct), ReceiptStatus.Replayed, 17);
        Assert.Equal(seeded, await observer.StringGetAsync(expired.PackedKey).WaitAsync(ct));
        Assert.Equal(long.Parse(future, CultureInfo.InvariantCulture), await ExpiryAsync(observer, expired, ct));
        Expect(await expired.IncrementAsync("old", -3, expiry, ct), ReceiptStatus.Committed, -3);
        using JsonDocument pruned = Parse(await observer.StringGetAsync(expired.PackedKey).WaitAsync(ct));
        Assert.Equal(3, pruned.RootElement[4].GetArrayLength()); // tag + live receipt + reused ID
        Assert.DoesNotContain(pruned.RootElement[4].EnumerateArray().Skip(1), entry => entry[0].GetString() == "prune");

        Lane overflow = storage.OpenReceiptLane("overflow", retention, 3);
        Expect(await overflow.IncrementAsync("min", long.MinValue, expiry, ct), ReceiptStatus.Committed, long.MinValue);
        RedisValue untouched = await observer.StringGetAsync(overflow.PackedKey).WaitAsync(ct);
        long untouchedDeadline = await ExpiryAsync(observer, overflow, ct);
        Expect(await overflow.IncrementAsync("underflow", -1, expiry, ct), ReceiptStatus.Overflow);
        Assert.Equal(untouched, await observer.StringGetAsync(overflow.PackedKey).WaitAsync(ct));
        Assert.Equal(untouchedDeadline, await ExpiryAsync(observer, overflow, ct));
        Expect(await overflow.ResetAsync(ct), ReceiptStatus.Reset);
        Expect(await overflow.IncrementAsync("underflow", -1, expiry, ct), ReceiptStatus.Committed, -1);

        Lane duplicateIds = storage.OpenReceiptLane("duplicate-ids", retention, 3);
        RedisValue malformed = $$"""r1:[1,120000,3,false,["r",["dup","1",0,"1",{{future}}],["dup","1",0,"1",{{future}}]]]""";
        Assert.True(await observer.StringSetAsync(duplicateIds.PackedKey, malformed).WaitAsync(ct));
        Expect(await duplicateIds.IncrementAsync("new", 1, expiry, ct), ReceiptStatus.InvalidState);
        Assert.Equal(malformed, await observer.StringGetAsync(duplicateIds.PackedKey).WaitAsync(ct));
    }

    private static async Task VerifyLostAcknowledgementAsync(RedisCounterStorage first, RedisCounterStorage second,
        IDatabase observer, string connection, CancellationToken ct) {
        const string Group = "dropped-ack";
        TimeSpan retention = TimeSpan.FromMinutes(2);
        CounterExpiry expiry = CounterExpiry.FromSeconds(30);
        Lane direct = first.OpenReceiptLane(Group, retention, 4);
        Expect(await direct.IncrementAsync("initial", 10, expiry, ct), ReceiptStatus.Committed, 10);

        ConfigurationOptions adminOptions = ConfigurationOptions.Parse(connection);
        adminOptions.AllowAdmin = true; // Count commands only on the isolated disposable server.
        await using ConnectionMultiplexer commandObserver = await ConnectionMultiplexer.ConnectAsync(adminOptions).WaitAsync(ct);
        IServer server = commandObserver.GetServer(commandObserver.GetEndPoints()[0]);
        ConfigurationOptions options = ConfigurationOptions.Parse(connection);
        await using RedisTestRelay relay = new(RedisCounterProcessWorker.LoopbackEndpoint(options));
        options.EndPoints.Clear();
        options.EndPoints.Add(IPAddress.Loopback, relay.Port);
        options.BacklogPolicy = BacklogPolicy.FailFast;
        options.AsyncTimeout = 10000;
        await using ConnectionMultiplexer sender = await ConnectionMultiplexer.ConnectAsync(options).WaitAsync(ct);
        await sender.GetDatabase().PingAsync().WaitAsync(ct);
        Lane suspended = new RedisCounterStorage(sender, RedisScalarKeyspace.ReserveGroupedPrefix).OpenReceiptLane(Group, retention, 4);

        long baseline = await EvalCallsAsync(server, ct);
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(ct);
        relay.SuppressReplies();
        Task<ReceiptOutcome> pending = suspended.IncrementAsync("lost", 3, expiry, caller.Token).AsTask();
        try {
            using var observation = CancellationTokenSource.CreateLinkedTokenSource(ct);
            observation.CancelAfter(TimeSpan.FromSeconds(7));
            while(Balance(await observer.StringGetAsync(direct.PackedKey).WaitAsync(observation.Token)) != 13) {
                Assert.False(pending.IsCompleted);
                await Task.Delay(20, observation.Token);
            }
            Assert.False(pending.IsCompleted);
            Assert.Equal(baseline + 1, await EvalCallsAsync(server, ct));
            await caller.CancelAsync();
            Expect(await pending.WaitAsync(ct), ReceiptStatus.Unknown);
        }
        finally {
            relay.Partition();
        }

        Assert.Equal(baseline + 1, await EvalCallsAsync(server, ct));
        RedisValue committed = await observer.StringGetAsync(direct.PackedKey).WaitAsync(ct);
        long expectedExpiry = await ExpiryAsync(observer, direct, ct);
        Lane retry = second.OpenReceiptLane(Group, retention, 4);
        Expect(await retry.IncrementAsync("lost", 3, expiry, ct), ReceiptStatus.Replayed, 13);
        Assert.Equal(baseline + 2, await EvalCallsAsync(server, ct));
        Assert.Equal(committed, await observer.StringGetAsync(direct.PackedKey).WaitAsync(ct));
        Assert.Equal(expectedExpiry, await ExpiryAsync(observer, direct, ct));
    }

    private static async Task<ReceiptOutcome[]> RaceAsync(Func<ValueTask<ReceiptOutcome>> first,
        Func<ValueTask<ReceiptOutcome>> second, CancellationToken ct) {
        using var gate = new SemaphoreSlim(0, 2);
        async Task<ReceiptOutcome> RunAsync(Func<ValueTask<ReceiptOutcome>> send) {
            await gate.WaitAsync(ct);
            return await send();
        }
        Task<ReceiptOutcome> a = RunAsync(first), b = RunAsync(second);
        gate.Release(2);
        return await Task.WhenAll(a, b);
    }

    private static void Expect(ReceiptOutcome outcome, ReceiptStatus status, long? value = null) {
        Assert.Equal(status, outcome.Status);
        Assert.Equal(value is long number ? new CounterValue(number) : (CounterValue?)null, outcome.Value);
    }

    private static JsonDocument Parse(RedisValue value) {
        string raw = value.ToString();
        Assert.StartsWith("r1:", raw);
        return JsonDocument.Parse(raw.AsMemory(3));
    }

    private static long? Balance(RedisValue value) {
        using JsonDocument state = Parse(value);
        JsonElement balance = state.RootElement[3];
        return balance.ValueKind == JsonValueKind.False
            ? null : long.Parse(balance[0].GetString()!, CultureInfo.InvariantCulture);
    }

    private static async Task<long> ExpiryAsync(IDatabase db, Lane lane, CancellationToken ct) =>
        (long)await db.ExecuteAsync("PEXPIRETIME", lane.PackedKey.ToString()).WaitAsync(ct);

    private static async Task<long> EvalCallsAsync(IServer server, CancellationToken ct) {
        const string Prefix = "cmdstat_eval:calls=";
        string stats = await server.InfoRawAsync("commandstats").WaitAsync(ct);
        foreach(string line in stats.Split('\n')) {
            if(line.StartsWith(Prefix, StringComparison.Ordinal))
                return long.Parse(line.AsSpan(Prefix.Length, line.IndexOf(',', Prefix.Length) - Prefix.Length),
                    CultureInfo.InvariantCulture);
        }
        return 0;
    }
}
