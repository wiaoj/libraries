using System.Net;
using System.Text.Json;
using StackExchange.Redis;
using Wiaoj.DistributedCounter.StackExchangeRedis.Internal;
using Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Fixtures;

namespace Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Storage;

[Collection(RedisTestCollection.Name)]
public sealed class RedisGroupedCounterWriterTests(RedisTestFixture fixture) {

    [Theory]
    [InlineData("+1")]
    [InlineData("01")]
    [InlineData("-0")]
    [InlineData(" 1")]
    [InlineData("1 ")]
    [InlineData("1\0")]
    public void NoncanonicalReplyValuesAreNotAccepted(string reply) =>
        Assert.False(RedisGroupedCounterWriter.TryParseCanonicalReplyValue(reply, out _));

    [Fact]
    public async Task ProductionScriptRejectsMalformedStateAndLateUnderflowWithoutChangingBytesOrExpiry() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        IDatabase db = fixture.Connection.GetDatabase();
        RedisGroupedCounterWriter writer = new(db, Guid.NewGuid().ToString("N"));
        RedisKey key = writer.PackedKey;
        async Task<long> ExpiryAsync() => (long)await db.ExecuteAsync("PEXPIRETIME", key.ToString()).WaitAsync(ct);
        Task<RedisGroupedCounterWriter.Outcome> IncrementAsync(long left, long last, CounterExpiry expiry) =>
            writer.IncrementAsync(new RedisGroupedCounterWriter.Entry[] {
                new(writer, "left", left, expiry), new(writer, "last", last, expiry)
            }, ct).AsTask();
        try {
            foreach(string bad in new[] { "g1:[]", "g1:{broken" }) {
                Assert.True(await db.StringSetAsync(key, bad, TimeSpan.FromSeconds(30)).WaitAsync(ct));
                long badExpiry = await ExpiryAsync();
                Assert.True(badExpiry > 0);
                Assert.Equal(RedisGroupedCounterWriter.Status.Rejected,
                    (await IncrementAsync(1, 1, CounterExpiry.Infinite)).Status);
                Assert.Equal((RedisValue)bad, await db.StringGetAsync(key).WaitAsync(ct));
                Assert.Equal(badExpiry, await ExpiryAsync());
            }
            await db.KeyDeleteAsync(key).WaitAsync(ct);
            RedisGroupedCounterWriter.Outcome seeded =
                await IncrementAsync(-9_007_199_254_740_993, long.MinValue, CounterExpiry.FromSeconds(30));
            Assert.Equal(RedisGroupedCounterWriter.Status.Committed, seeded.Status);
            Assert.Equal(new long[] { -9_007_199_254_740_993, long.MinValue }, seeded.Values);
            RedisValue initial = await db.StringGetAsync(key).WaitAsync(ct);
            long seedExpiry = await ExpiryAsync();
            RedisGroupedCounterWriter.Outcome rejected = await IncrementAsync(1, -1, CounterExpiry.FromSeconds(60));
            Assert.Equal(RedisGroupedCounterWriter.Status.Rejected, rejected.Status);
            Assert.Null(rejected.Values);
            Assert.Equal(initial, await db.StringGetAsync(key).WaitAsync(ct));
            Assert.Equal(seedExpiry, await ExpiryAsync());
            RedisGroupedCounterWriter.Outcome next = await IncrementAsync(1, 1, CounterExpiry.Infinite);
            Assert.Equal(RedisGroupedCounterWriter.Status.Committed, next.Status);
            Assert.Equal(new long[] { -9_007_199_254_740_992, long.MinValue + 1 }, next.Values);
            Assert.Equal(seedExpiry, await ExpiryAsync());
        }
        finally {
            await db.KeyDeleteAsync(key);
        }
    }

    [Fact]
    public async Task MixedRoutesAndPreCancellationDoNotCreateEitherGroup() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        IDatabase db = fixture.Connection.GetDatabase();
        RedisGroupedCounterWriter a = new(db, Guid.NewGuid().ToString("N")), b = new(db, Guid.NewGuid().ToString("N"));
        RedisKey aKey = a.PackedKey, bKey = b.PackedKey;
        try {
            RedisGroupedCounterWriter.Outcome mixed = await a.IncrementAsync(new RedisGroupedCounterWriter.Entry[] {
                new(a, "left", 1, CounterExpiry.Infinite), new(b, "right", 1, CounterExpiry.Infinite)
            }, ct);
            Assert.Equal(RedisGroupedCounterWriter.Status.Rejected, mixed.Status);
            Assert.Null(mixed.Values);
            RedisGroupedCounterWriter.Outcome preCancelled = await a.IncrementAsync(new RedisGroupedCounterWriter.Entry[] {
                new(a, "left", 1, CounterExpiry.Infinite)
            }, new CancellationToken(true));
            Assert.Equal(RedisGroupedCounterWriter.Status.NotDispatched, preCancelled.Status);
            Assert.False(await db.KeyExistsAsync(aKey).WaitAsync(ct));
            Assert.False(await db.KeyExistsAsync(bKey).WaitAsync(ct));
        }
        finally {
            await db.KeyDeleteAsync([aKey, bKey]);
        }
    }

    [Fact]
    public async Task LostReplyLeavesOneCommittedGroupAndNoReplay() {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        CancellationToken ct = limit.Token;
        IDatabase observer = fixture.Connection.GetDatabase();
        ConfigurationOptions options = ConfigurationOptions.Parse(fixture.ConnectionString);
        IPEndPoint endpoint = RedisCounterProcessWorker.LoopbackEndpoint(options);
        await using RedisTestRelay relay = new(endpoint);
        options.EndPoints.Clear();
        options.EndPoints.Add(IPAddress.Loopback, relay.Port);
        options.BacklogPolicy = BacklogPolicy.FailFast;
        options.AsyncTimeout = 7000;
        await using ConnectionMultiplexer sender = await ConnectionMultiplexer.ConnectAsync(options).WaitAsync(ct);
        IDatabase senderDb = sender.GetDatabase();
        RedisGroupedCounterWriter writer = new(senderDb, Guid.NewGuid().ToString("N"));
        RedisKey key = writer.PackedKey;
        try {
            await senderDb.PingAsync().WaitAsync(ct);
            relay.SuppressReplies();
            Task<RedisGroupedCounterWriter.Outcome> pending = writer.IncrementAsync(new RedisGroupedCounterWriter.Entry[] {
                new(writer, "left", 1, CounterExpiry.Infinite), new(writer, "right", 2, CounterExpiry.FromSeconds(20))
            }, ct).AsTask();
            try {
                while(!await observer.KeyExistsAsync(key).WaitAsync(ct)) {
                    Assert.False(pending.IsCompleted);
                    await Task.Delay(20, ct);
                }
                Assert.False(pending.IsCompleted, "Redis committed before the reply was delivered.");
                RedisGroupedCounterWriter.Outcome unknown = await pending.WaitAsync(ct);
                Assert.Equal(RedisGroupedCounterWriter.Status.Unknown, unknown.Status);
                Assert.Null(unknown.Values);
            }
            finally {
                relay.Partition();
            }

            // Observe using the unaffected direct connection, not the suppressed socket.
            string raw = (await observer.StringGetAsync(key).WaitAsync(ct)).ToString();
            Assert.StartsWith("g1:", raw);
            using JsonDocument group = JsonDocument.Parse(raw.AsMemory(3));
            Assert.Equal("1", group.RootElement.GetProperty("left")[0].GetString());
            Assert.Equal("2", group.RootElement.GetProperty("right")[0].GetString());
        }
        finally {
            await observer.KeyDeleteAsync(key);
        }
    }
}
