using GroupRejectionReason = Wiaoj.DistributedCounter.StackExchangeRedis.Internal.RedisGroupedCounterWriter.GroupRejectionReason;
using System.Globalization;
using System.Net;
using System.Text.Json;
using StackExchange.Redis;
using Testcontainers.Redis;
using Wiaoj.DistributedCounter.StackExchangeRedis.Internal;
using Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Fixtures;

namespace Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Storage;

public sealed class RedisGroupedCounterTransferTests {
    private static readonly CounterKey Available = new("available");
    private static readonly CounterKey Reserved = new("reserved");

    [Fact]
    public async Task TransfersOnAnOwnedRedisGroupAreAtomicAndDoNotReplayAmbiguousCompletion() {
        using CancellationTokenSource limit =
            CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromMinutes(3));
        CancellationToken ct = limit.Token;
        // Never uses WIAOJ_TEST_REDIS, even when configured by the test runner.
        await using RedisContainer redis = new RedisBuilder("redis:7-alpine").Build();
        await redis.StartAsync(ct);
        string connectionString = redis.GetConnectionString();
        await using ConnectionMultiplexer firstConnection = await ConnectionMultiplexer.ConnectAsync(connectionString).WaitAsync(ct);
        await using ConnectionMultiplexer secondConnection = await ConnectionMultiplexer.ConnectAsync(connectionString).WaitAsync(ct);
        var first = new RedisCounterStorage(firstConnection, RedisScalarKeyspace.ReserveGroupedPrefix);
        var second = new RedisCounterStorage(secondConnection, RedisScalarKeyspace.ReserveGroupedPrefix);
        IDatabase observer = firstConnection.GetDatabase();

        await VerifyBoundsAndDeadlinesAsync(first, observer, ct);
        await VerifyOppositeDirectionsAsync(first, second, observer, ct);
        await VerifyAmbiguousCompletionAsync(first, observer, connectionString, ct);
    }

    [Theory]
    [InlineData("source", "2")]
    [InlineData("floor", "2")]
    [InlineData("floor", "01")]
    public void ImpossibleOrNoncanonicalTransferReceiptIsUnknown(string kind, string ordinal) {
        RedisValue[] arguments = ["available", -1, 0, "", 0, "reserved", 1, 0, 20, ""];
        Assert.Equal(RedisGroupedCounterWriter.Status.Unknown, RedisGroupedCounterWriter.ParseReply([kind, ordinal], arguments).Status);
    }

    private static async Task VerifyBoundsAndDeadlinesAsync(RedisCounterStorage storage, IDatabase observer,
        CancellationToken ct) {
        RedisGroupedCounterWriter group = storage.OpenGroup("bounds");
        const long Large = 9_007_199_254_740_993;
        CounterExpiry initial = CounterExpiry.FromMinutes(2);
        CounterTransfer transfer = CounterTransfer.Create(Available, Reserved, 3, Large - 3, 10, CounterExpiry.FromMinutes(1));
        var absent = await group.TryTransferAsync(transfer, ct);
        Rejected(absent, 0, GroupRejectionReason.SourceMissing);
        Assert.False(await observer.KeyExistsAsync(group.PackedKey).WaitAsync(ct));
        var seeded = await group.IncrementAsync(new RedisGroupedCounterWriter.Entry[] {
            new(group, Available, Large, initial),
            new(group, Reserved, 7, CounterExpiry.FromSeconds(90))
        }, ct);
        Assert.Equal(RedisGroupedCounterWriter.Status.Committed, seeded.Status);
        RedisValue before = await observer.StringGetAsync(group.PackedKey).WaitAsync(ct);
        long expiresAt = await ExpiryTimeAsync(observer, group, ct);
        Assert.True(expiresAt > 0);

        Rejected(await group.TryTransferAsync(CounterTransfer.Create(Available, Reserved, transfer.Amount,
            Large - 2, transfer.DestinationCeiling, transfer.DestinationInitialExpiry), ct), 0,
            GroupRejectionReason.FloorNotMet);
        Rejected(await group.TryTransferAsync(CounterTransfer.Create(Available, Reserved, transfer.Amount,
            transfer.SourceMinimum, 9, transfer.DestinationInitialExpiry), ct), 1,
            GroupRejectionReason.CeilingExceeded);
        var cancelled = await group.TryTransferAsync(transfer, new CancellationToken(true));
        Assert.Equal(RedisGroupedCounterWriter.Status.NotDispatched, cancelled.Status);
        Assert.Equal(before, await observer.StringGetAsync(group.PackedKey).WaitAsync(ct));
        Assert.Equal(expiresAt, await ExpiryTimeAsync(observer, group, ct));

        var admitted = await group.TryTransferAsync(transfer, ct);
        Assert.Equal(RedisGroupedCounterWriter.Status.Committed, admitted.Status);
        Assert.Equal(new long[] { Large - 3, 10 }, admitted.Values);
        using JsonDocument original = Parse(before);
        using JsonDocument after = Parse(await observer.StringGetAsync(group.PackedKey).WaitAsync(ct));
        Assert.Equal(Deadlines(original), Deadlines(after));
        Assert.Equal(expiresAt, await ExpiryTimeAsync(observer, group, ct));

        RedisGroupedCounterWriter overflow = storage.OpenGroup("overflow");
        await overflow.IncrementAsync(new RedisGroupedCounterWriter.Entry[] {
            new(overflow, Available, 4, initial), new(overflow, Reserved, long.MaxValue, initial)
        }, ct);
        RedisValue unchanged = await observer.StringGetAsync(overflow.PackedKey).WaitAsync(ct);
        long overflowExpiry = await ExpiryTimeAsync(observer, overflow, ct);
        Rejected(await overflow.TryTransferAsync(CounterTransfer.Create(Available, Reserved, 1, 0, null, initial), ct), 1,
            GroupRejectionReason.Int64Overflow);
        Assert.Equal(unchanged, await observer.StringGetAsync(overflow.PackedKey).WaitAsync(ct));
        Assert.Equal(overflowExpiry, await ExpiryTimeAsync(observer, overflow, ct));

        RedisGroupedCounterWriter expired = storage.OpenGroup("expired-source");
        // Compatibility with an existing g1 record: left member already expired at server time,
        // right remains live, so only the grouped script decides liveness without refreshing it.
        RedisValue stored = """g1:{"available":["4",1],"reserved":["7",0]}""";
        Assert.True(await observer.StringSetAsync(expired.PackedKey, stored).WaitAsync(ct));
        Rejected(await expired.TryTransferAsync(CounterTransfer.Create(Available, Reserved, 1, 0, null, initial), ct), 0,
            GroupRejectionReason.SourceMissing);
        Assert.Equal(stored, await observer.StringGetAsync(expired.PackedKey).WaitAsync(ct));

        RedisGroupedCounterWriter creation = storage.OpenGroup("creation");
        await creation.IncrementAsync(new RedisGroupedCounterWriter.Entry[] {
            new(creation, Available, 4, CounterExpiry.Infinite)
        }, ct);
        var created = await creation.TryTransferAsync(CounterTransfer.Create(Available, Reserved, 1, 0, null, initial), ct);
        Assert.Equal(new long[] { 3, 1 }, created.Values);
        using JsonDocument createdValues = Parse(await observer.StringGetAsync(creation.PackedKey).WaitAsync(ct));
        (long sourceExpiry, long newExpiry) = Deadlines(createdValues);
        Assert.Equal(0L, sourceExpiry);
        Assert.True(newExpiry > 0);
    }

    private static async Task VerifyOppositeDirectionsAsync(RedisCounterStorage first, RedisCounterStorage second,
        IDatabase observer, CancellationToken ct) {
        const long Initial = 11;
        for(int round = 0; round < 16; round++) {
            RedisGroupedCounterWriter left = first.OpenGroup($"ring-{round}");
            RedisGroupedCounterWriter right = second.OpenGroup($"ring-{round}");
            var seeded = await left.IncrementAsync(new RedisGroupedCounterWriter.Entry[] {
                new(left, Available, Initial, CounterExpiry.Infinite),
                new(left, Reserved, Initial, CounterExpiry.Infinite)
            }, ct);
            Assert.Equal(RedisGroupedCounterWriter.Status.Committed, seeded.Status);
            using var start = new SemaphoreSlim(0, 3);
            var firstPair = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int arrivals = 0;
            async Task RunDirectionAsync(RedisGroupedCounterWriter writer, CounterKey source, CounterKey destination) {
                await start.WaitAsync(ct);
                for(int i = 0; i < 8; i++) {
                    var result = await writer.TryTransferAsync(CounterTransfer.Create(source, destination, 1, 0, Initial * 2, CounterExpiry.Infinite), ct);
                    Assert.Equal(RedisGroupedCounterWriter.Status.Committed, result.Status);
                    Assert.NotNull(result.Values);
                    Assert.Equal(Initial * 2, result.Values[0] + result.Values[1]);
                    if(i == 0) {
                        if(Interlocked.Increment(ref arrivals) == 2) firstPair.TrySetResult();
                        await firstPair.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
                    }
                }
            }
            async Task ObserveAsync() {
                await start.WaitAsync(ct);
                for(int i = 0; i < 8; i++) {
                    using JsonDocument state = Parse(await observer.StringGetAsync(left.PackedKey).WaitAsync(ct));
                    Assert.Equal(Initial * 2, Value(state, Available) + Value(state, Reserved));
                }
            }

            Task forward = RunDirectionAsync(left, Available, Reserved);
            Task reverse = RunDirectionAsync(right, Reserved, Available);
            Task observations = ObserveAsync();
            start.Release(3);
            await Task.WhenAll(forward, reverse, observations);
            using JsonDocument final = Parse(await observer.StringGetAsync(left.PackedKey).WaitAsync(ct));
            Assert.Equal(Initial, Value(final, Available));
            Assert.Equal(Initial, Value(final, Reserved));
        }
    }

    private static async Task VerifyAmbiguousCompletionAsync(RedisCounterStorage direct, IDatabase observer,
        string connectionString, CancellationToken ct) {
        const string Group = "lost-reply";
        RedisGroupedCounterWriter witness = direct.OpenGroup(Group);
        await witness.IncrementAsync(new RedisGroupedCounterWriter.Entry[] {
            new(witness, Available, 10, CounterExpiry.Infinite), new(witness, Reserved, 1, CounterExpiry.Infinite)
        }, ct);
        ConfigurationOptions options = ConfigurationOptions.Parse(connectionString);
        await using RedisTestRelay relay = new(RedisCounterProcessWorker.LoopbackEndpoint(options));
        options.EndPoints.Clear();
        options.EndPoints.Add(IPAddress.Loopback, relay.Port);
        options.BacklogPolicy = BacklogPolicy.FailFast;
        options.AsyncTimeout = 10000;
        await using ConnectionMultiplexer sender = await ConnectionMultiplexer.ConnectAsync(options).WaitAsync(ct);
        await sender.GetDatabase().PingAsync().WaitAsync(ct);
        var managed = new RedisCounterStorage(sender, RedisScalarKeyspace.ReserveGroupedPrefix);
        RedisGroupedCounterWriter writer = managed.OpenGroup(Group);

        relay.SuppressReplies();
        using CancellationTokenSource caller = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task<RedisGroupedCounterWriter.Outcome> pending =
            writer.TryTransferAsync(CounterTransfer.Create(Available, Reserved, 2, 0, null, CounterExpiry.Infinite), caller.Token).AsTask();
        try {
            using CancellationTokenSource observation = CancellationTokenSource.CreateLinkedTokenSource(ct);
            observation.CancelAfter(TimeSpan.FromSeconds(7));
            while(true) {
                using JsonDocument state = Parse(await observer.StringGetAsync(witness.PackedKey).WaitAsync(observation.Token));
                if(Value(state, Reserved) == 3) break;
                Assert.Equal(1L, Value(state, Reserved));
                Assert.False(pending.IsCompleted);
                await Task.Delay(20, observation.Token);
            }
            Assert.False(pending.IsCompleted, "The committed transfer has not been acknowledged.");
            await caller.CancelAsync();
            var unknown = await pending.WaitAsync(ct);
            Assert.Equal(RedisGroupedCounterWriter.Status.Unknown, unknown.Status);
            Assert.Null(unknown.Rejection);
            Assert.Null(unknown.Values);
        }
        finally {
            relay.Partition();
        }
        using JsonDocument final = Parse(await observer.StringGetAsync(witness.PackedKey).WaitAsync(ct));
        Assert.Equal(8L, Value(final, Available));
        Assert.Equal(3L, Value(final, Reserved));
    }

    private static void Rejected(RedisGroupedCounterWriter.Outcome outcome, int index, GroupRejectionReason reason) {
        Assert.Equal(RedisGroupedCounterWriter.Status.Rejected, outcome.Status);
        Assert.Null(outcome.Values);
        Assert.Equal(new RedisGroupedCounterWriter.BoundRejection(index, reason), outcome.Rejection);
    }

    private static JsonDocument Parse(RedisValue value) {
        string raw = value.ToString();
        Assert.StartsWith("g1:", raw);
        return JsonDocument.Parse(raw.AsMemory(3));
    }

    private static long Value(JsonDocument state, CounterKey key) =>
        long.Parse(state.RootElement.GetProperty(key.Value)[0].GetString()!, CultureInfo.InvariantCulture);

    private static (long Source, long Destination) Deadlines(JsonDocument state) =>
        (state.RootElement.GetProperty(Available.Value)[1].GetInt64(),
            state.RootElement.GetProperty(Reserved.Value)[1].GetInt64());

    private static async Task<long> ExpiryTimeAsync(IDatabase db, RedisGroupedCounterWriter group, CancellationToken ct) =>
        (long)await db.ExecuteAsync("PEXPIRETIME", group.PackedKey.ToString()).WaitAsync(ct);
}
