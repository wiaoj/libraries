using System.Net;
using System.Text.Json;
using StackExchange.Redis;
using Wiaoj.DistributedCounter.StackExchangeRedis.Internal;
using Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Fixtures;

namespace Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Storage;

[Collection(RedisTestCollection.Name)]
public sealed class RedisGroupedCounterWriterTests(RedisTestFixture fixture) {
    [Fact]
    public async Task MixedRoutesAndPreCancellationDoNotCreateEitherGroup() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        IDatabase db = fixture.Connection.GetDatabase();
        RedisKey aKey = $"grouped-v1:{Guid.NewGuid():N}", bKey = $"grouped-v1:{Guid.NewGuid():N}";
        RedisGroupedCounterWriter a = new(db, aKey), b = new(db, bKey);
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
        RedisKey key = $"grouped-v1:{Guid.NewGuid():N}";
        ConfigurationOptions options = ConfigurationOptions.Parse(fixture.ConnectionString);
        IPEndPoint endpoint = RedisCounterProcessWorker.LoopbackEndpoint(options);
        await using RedisTestRelay relay = new(endpoint);
        options.EndPoints.Clear();
        options.EndPoints.Add(IPAddress.Loopback, relay.Port);
        options.BacklogPolicy = BacklogPolicy.FailFast;
        options.AsyncTimeout = 7000;
        await using ConnectionMultiplexer sender = await ConnectionMultiplexer.ConnectAsync(options).WaitAsync(ct);
        IDatabase senderDb = sender.GetDatabase();
        RedisGroupedCounterWriter writer = new(senderDb, key);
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
                relay.Restore();
            }

            await senderDb.PingAsync().WaitAsync(ct);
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
