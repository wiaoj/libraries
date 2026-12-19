using System.Globalization;
using System.Net;
using StackExchange.Redis;
using Testcontainers.Redis;
using Wiaoj.DistributedCounter.StackExchangeRedis.Internal;
using Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Fixtures;

namespace Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Storage;

public sealed class RedisGroupedCounterSnapshotTests {
    private static readonly CounterKey Available = new("available");
    private static readonly CounterKey Reserved = new("reserved");

    [Fact]
    public async Task OwnedRedisReadsOneConsistentGroupWithoutChangingBytesOrItsAbsoluteDeadline() {
        using CancellationTokenSource limit =
            CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromMinutes(3));
        CancellationToken ct = limit.Token;
        // This fixture cannot use WIAOJ_TEST_REDIS.
        await using RedisContainer redis = new RedisBuilder("redis:7-alpine").Build();
        await redis.StartAsync(ct);
        string connectionString = redis.GetConnectionString();
        await using ConnectionMultiplexer connection = await ConnectionMultiplexer.ConnectAsync(connectionString).WaitAsync(ct);
        await using ConnectionMultiplexer other = await ConnectionMultiplexer.ConnectAsync(connectionString).WaitAsync(ct);
        var storage = new RedisCounterStorage(connection, RedisScalarKeyspace.ReserveGroupedPrefix);
        var otherStorage = new RedisCounterStorage(other, RedisScalarKeyspace.ReserveGroupedPrefix);
        IDatabase db = connection.GetDatabase();

        await VerifyOrderExpiryAndNoMutationAsync(storage, db, ct);
        await VerifyRouteRejectionBeforeDispatchAsync(connectionString, ct);
        await VerifyTornControlAndConservationAsync(storage, otherStorage, ct);
        // INFO commandstats requires StackExchange.Redis AllowAdmin. Scope it to an
        // independent observer connected only to this disposable container, never
        // to either adapter client or the reply-suppressed connection.
        ConfigurationOptions observerOptions = ConfigurationOptions.Parse(connectionString);
        observerOptions.AllowAdmin = true;
        await using ConnectionMultiplexer commandCounter = await ConnectionMultiplexer.ConnectAsync(observerOptions).WaitAsync(ct);
        IServer server = commandCounter.GetServer(commandCounter.GetEndPoints()[0]);
        await VerifyDispatchedCancellationAsync(storage, db, server, connectionString, ct);
    }

    [Theory]
    [InlineData("01")]
    [InlineData("+1")]
    [InlineData("9223372036854775808")]
    public void NoncanonicalOrOutOfRangeSnapshotSlotIsNotPublished(string malformed) {
        var result = RedisGroupedCounterWriter.ParseSnapshotReply(["ok", "0", malformed], 2);
        Assert.Equal(RedisGroupedCounterWriter.SnapshotStatus.Unavailable, result.Status);
        Assert.Null(result.Values);
    }

    private static async Task VerifyOrderExpiryAndNoMutationAsync(RedisCounterStorage storage, IDatabase db,
        CancellationToken ct) {
        RedisGroupedCounterWriter route = storage.OpenGroup("read-only");
        RedisResult[] time = (RedisResult[])(await db.ExecuteAsync("TIME").WaitAsync(ct))!;
        string future = ((long)time[0] * 1_000 + (long)time[1] / 1_000 + 120_000).ToString(CultureInfo.InvariantCulture);
        // A valid preexisting g1 payload can still contain a logically expired member.
        RedisValue raw = $$"""g1:{"large":["9007199254740993",{{future}}],"zero":["0",{{future}}],"expired":["4",1]}""";
        await db.ExecuteAsync("SET", route.PackedKey.ToString(), raw.ToString(), "PXAT", future).WaitAsync(ct);
        long deadline = (long)await db.ExecuteAsync("PEXPIRETIME", route.PackedKey.ToString()).WaitAsync(ct);
        Assert.Equal(long.Parse(future, CultureInfo.InvariantCulture), deadline);

        var snapshot = await ReadAsync(route, ct, "zero", "missing", "expired", "large");
        Assert.Equal(new CounterValue?[] { new CounterValue(0), null, null, new CounterValue(9_007_199_254_740_993) }, snapshot);
        Assert.Equal(raw, await db.StringGetAsync(route.PackedKey).WaitAsync(ct));
        Assert.Equal(deadline, (long)await db.ExecuteAsync("PEXPIRETIME", route.PackedKey.ToString()).WaitAsync(ct));

        var malformed = storage.OpenGroup("not-g1");
        await db.StringSetAsync(malformed.PackedKey, "not a grouped record").WaitAsync(ct);
        var rejected = await malformed.ReadSnapshotAsync(new RedisGroupedCounterWriter.SnapshotKey[] {
            new(malformed, Available)
        }, ct);
        Assert.Equal(RedisGroupedCounterWriter.SnapshotStatus.Rejected, rejected.Status);
        Assert.Null(rejected.Values);
        Assert.Equal((RedisValue)"not a grouped record", await db.StringGetAsync(malformed.PackedKey).WaitAsync(ct));
    }

    private static async Task VerifyRouteRejectionBeforeDispatchAsync(string connectionString, CancellationToken ct) {
        ConfigurationOptions options = ConfigurationOptions.Parse(connectionString);
        options.BacklogPolicy = BacklogPolicy.FailFast;
        await using ConnectionMultiplexer connection = await ConnectionMultiplexer.ConnectAsync(options).WaitAsync(ct);
        var storage = new RedisCounterStorage(connection, RedisScalarKeyspace.ReserveGroupedPrefix);
        RedisGroupedCounterWriter route = storage.OpenGroup("left"), other = storage.OpenGroup("right");
        await connection.CloseAsync().WaitAsync(ct);

        RedisGroupedCounterWriter.SnapshotKey[] mixed = [new(route, Available), new(other, Reserved)];
        RedisGroupedCounterWriter.SnapshotKey[] duplicate = [new(route, Available), new(route, Available)];
        RedisGroupedCounterWriter.SnapshotKey[] emptyMember = [new(route, default)];
        RedisGroupedCounterWriter.SnapshotKey[] unsupportedName = [new(route, new CounterKey("invalid key"))];
        RedisGroupedCounterWriter.SnapshotKey[] tooMany = Enumerable.Range(0, RedisGroupedCounterWriter.MaxMembers + 1)
            .Select(i => new RedisGroupedCounterWriter.SnapshotKey(route, new CounterKey($"member-{i}"))).ToArray();
        foreach(var invalid in new[] { mixed, duplicate, emptyMember, unsupportedName, tooMany }) {
            var rejected = await route.ReadSnapshotAsync(invalid, ct);
            Assert.Equal(RedisGroupedCounterWriter.SnapshotStatus.Rejected, rejected.Status);
            Assert.Null(rejected.Values);
        }
        var cancelled = await route.ReadSnapshotAsync(new RedisGroupedCounterWriter.SnapshotKey[] { new(route, Available) },
            new CancellationToken(true));
        Assert.Equal(RedisGroupedCounterWriter.SnapshotStatus.Cancelled, cancelled.Status);
        var empty = await route.ReadSnapshotAsync(ReadOnlyMemory<RedisGroupedCounterWriter.SnapshotKey>.Empty, ct);
        Assert.Equal(RedisGroupedCounterWriter.SnapshotStatus.Captured, empty.Status);
        Assert.Empty(Assert.IsAssignableFrom<IReadOnlyList<CounterValue?>>(empty.Values));
    }

    private static async Task VerifyTornControlAndConservationAsync(RedisCounterStorage first, RedisCounterStorage second,
        CancellationToken ct) {
        const long Units = 20;
        RedisGroupedCounterWriter left = first.OpenGroup("conservation"), right = second.OpenGroup("conservation");
        var seeded = await left.IncrementAsync(new RedisGroupedCounterWriter.Entry[] {
            new(left, Available, Units, CounterExpiry.Infinite), new(left, Reserved, Units, CounterExpiry.Infinite)
        }, ct);
        Assert.Equal(RedisGroupedCounterWriter.Status.Committed, seeded.Status);

        var staleSource = await ReadAsync(left, ct, Available);
        var transferred = await right.TryTransferAsync(CounterTransfer.Create(Available, Reserved, 1, 0, null, CounterExpiry.Infinite), ct);
        Assert.Equal(RedisGroupedCounterWriter.Status.Committed, transferred.Status);
        var freshDestination = await ReadAsync(left, ct, Reserved);
        Assert.Equal(Units * 2 + 1, Required(staleSource[0]) + Required(freshDestination[0]));
        var coherent = await ReadAsync(left, ct, Available, Reserved);
        Assert.Equal(Units * 2, Required(coherent[0]) + Required(coherent[1]));

        using var start = new SemaphoreSlim(0, 3);
        var admitted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int firstTransfers = 0;
        async Task MoveAsync(RedisGroupedCounterWriter route, CounterKey source, CounterKey destination) {
            await start.WaitAsync(ct);
            for(int i = 0; i < 16; i++) {
                var transfer = await route.TryTransferAsync(CounterTransfer.Create(source, destination, 1, 0, Units * 2, CounterExpiry.Infinite), ct);
                Assert.Equal(RedisGroupedCounterWriter.Status.Committed, transfer.Status);
                if(i == 0) {
                    if(Interlocked.Increment(ref firstTransfers) == 2) admitted.TrySetResult();
                    await admitted.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
                }
            }
        }
        async Task ObserveAsync() {
            await start.WaitAsync(ct);
            for(int i = 0; i < 40; i++) {
                var values = await ReadAsync(left, ct, Available, Reserved);
                Assert.Equal(Units * 2, Required(values[0]) + Required(values[1]));
            }
        }

        Task forward = MoveAsync(left, Available, Reserved);
        Task reverse = MoveAsync(right, Reserved, Available);
        Task observations = ObserveAsync();
        start.Release(3);
        await Task.WhenAll(forward, reverse, observations);

        var final = await ReadAsync(left, ct, Available, Reserved);
        Assert.Equal(new CounterValue?[] { new CounterValue(Units - 1), new CounterValue(Units + 1) }, final);

        CounterKey[] maximum = Enumerable.Range(0, RedisGroupedCounterWriter.MaxMembers)
            .Select(i => new CounterKey($"absent-{i}")).ToArray();
        var missing = await ReadAsync(left, ct, maximum);
        Assert.Equal(RedisGroupedCounterWriter.MaxMembers, missing.Count);
        Assert.All(missing, value => Assert.Null(value));
    }

    private static async Task VerifyDispatchedCancellationAsync(RedisCounterStorage storage, IDatabase observer,
        IServer server, string connectionString, CancellationToken ct) {
        const string Group = "cancel-dispatched-snapshot";
        RedisGroupedCounterWriter direct = storage.OpenGroup(Group);
        var initial = await direct.IncrementAsync(new RedisGroupedCounterWriter.Entry[] {
            new(direct, Available, 8, CounterExpiry.FromMinutes(2))
        }, ct);
        Assert.Equal(RedisGroupedCounterWriter.Status.Committed, initial.Status);
        RedisValue before = await observer.StringGetAsync(direct.PackedKey).WaitAsync(ct);
        long deadline = (long)await observer.ExecuteAsync("PEXPIRETIME", direct.PackedKey.ToString()).WaitAsync(ct);
        Assert.True(deadline > 0);

        ConfigurationOptions options = ConfigurationOptions.Parse(connectionString);
        await using RedisTestRelay relay = new(RedisCounterProcessWorker.LoopbackEndpoint(options));
        options.EndPoints.Clear();
        options.EndPoints.Add(IPAddress.Loopback, relay.Port);
        options.BacklogPolicy = BacklogPolicy.FailFast;
        options.AsyncTimeout = 10000;
        await using ConnectionMultiplexer sender = await ConnectionMultiplexer.ConnectAsync(options).WaitAsync(ct);
        await sender.GetDatabase().PingAsync().WaitAsync(ct);
        RedisGroupedCounterWriter reader = new RedisCounterStorage(sender, RedisScalarKeyspace.ReserveGroupedPrefix).OpenGroup(Group);

        long initialCalls = await ReadOnlyCallsAsync(server, ct);
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(ct);
        relay.SuppressReplies();
        Task<RedisGroupedCounterWriter.SnapshotOutcome> pending = reader.ReadSnapshotAsync(
            new RedisGroupedCounterWriter.SnapshotKey[] { new(reader, Available) }, caller.Token).AsTask();
        try {
            using var observation = CancellationTokenSource.CreateLinkedTokenSource(ct);
            observation.CancelAfter(TimeSpan.FromSeconds(7));
            long actualCalls;
            while((actualCalls = await ReadOnlyCallsAsync(server, observation.Token)) == initialCalls) {
                Assert.False(pending.IsCompleted);
                await Task.Delay(20, observation.Token);
            }
            Assert.Equal(initialCalls + 1, actualCalls);
            Assert.False(pending.IsCompleted, "The owned server executed EVAL_RO before the caller saw its response.");
            await caller.CancelAsync();
            var cancelled = await pending.WaitAsync(ct);
            Assert.Equal(RedisGroupedCounterWriter.SnapshotStatus.Cancelled, cancelled.Status);
            Assert.Null(cancelled.Values);
        }
        finally {
            relay.Partition();
        }

        Assert.Equal(initialCalls + 1, await ReadOnlyCallsAsync(server, ct));
        Assert.Equal(before, await observer.StringGetAsync(direct.PackedKey).WaitAsync(ct));
        Assert.Equal(deadline, (long)await observer.ExecuteAsync("PEXPIRETIME", direct.PackedKey.ToString()).WaitAsync(ct));
    }

    private static async Task<long> ReadOnlyCallsAsync(IServer server, CancellationToken ct) {
        const string Prefix = "cmdstat_eval_ro:calls=";
        string commandStats = await server.InfoRawAsync("commandstats").WaitAsync(ct);
        foreach(string line in commandStats.Split('\n')) {
            if(!line.StartsWith(Prefix, StringComparison.Ordinal)) continue;
            int firstComma = line.IndexOf(',', Prefix.Length);
            return long.Parse(line.AsSpan(Prefix.Length, firstComma - Prefix.Length), CultureInfo.InvariantCulture);
        }
        return 0;
    }

    private static async Task<IReadOnlyList<CounterValue?>> ReadAsync(RedisGroupedCounterWriter route,
        CancellationToken ct, params CounterKey[] keys) {
        RedisGroupedCounterWriter.SnapshotKey[] request = keys
            .Select(key => new RedisGroupedCounterWriter.SnapshotKey(route, key)).ToArray();
        var read = await route.ReadSnapshotAsync(request, ct);
        Assert.Equal(RedisGroupedCounterWriter.SnapshotStatus.Captured, read.Status);
        return Assert.IsAssignableFrom<IReadOnlyList<CounterValue?>>(read.Values);
    }

    private static long Required(CounterValue? value) => Assert.IsType<CounterValue>(value).Value;
}
