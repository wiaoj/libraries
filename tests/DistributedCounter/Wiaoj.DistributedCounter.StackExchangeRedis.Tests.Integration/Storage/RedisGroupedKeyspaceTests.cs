using StackExchange.Redis;
using Wiaoj.DistributedCounter.StackExchangeRedis.Internal;
using Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Fixtures;

namespace Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Storage;

[Collection(RedisTestCollection.Name)]
public sealed class RedisGroupedKeyspaceTests(RedisTestFixture fixture) {
    [Fact]
    public async Task ScalarReservationIsExplicitAndNeverMigratesExistingBytes() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        RedisCounterStorage legacy = new(fixture.Connection);
        RedisCounterStorage managed = new(fixture.Connection, RedisScalarKeyspace.ReserveGroupedPrefix);
        string groupId = Guid.NewGuid().ToString("N");
        RedisGroupedCounterWriter grouped = managed.OpenGroup(groupId);
        RedisKey key = grouped.PackedKey;
        CounterKey scalar = key.ToString();
        Assert.Throws<InvalidOperationException>(() => legacy.OpenGroup(groupId));
        try {
            await legacy.SetAsync(scalar, new(7), CounterExpiry.Infinite, ct);
            Assert.Equal(8, (await legacy.AtomicIncrementAsync(scalar, 1, CounterExpiry.Infinite, ct)).Value);
            Assert.Equal(8, (await legacy.GetAsync(scalar, ct)).Value);
            RedisGroupedCounterWriter.Outcome conflict = await grouped.IncrementAsync(new RedisGroupedCounterWriter.Entry[] {
                new(grouped, "member", 1, CounterExpiry.Infinite)
            }, ct);
            Assert.Equal(RedisGroupedCounterWriter.Status.Rejected, conflict.Status);
            Assert.Equal(8, (await legacy.GetAsync(scalar, ct)).Value);
        }
        finally {
            await legacy.DeleteAsync(scalar, CancellationToken.None);
        }
    }

    [Fact]
    public async Task EveryManagedScalarRouteRejectsGroupAndLateBatchNeverWritesEarlierEntry() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        RedisCounterStorage managed = new(fixture.Connection, RedisScalarKeyspace.ReserveGroupedPrefix);
        IDatabase db = fixture.Connection.GetDatabase();
        RedisGroupedCounterWriter grouped = managed.OpenGroup(Guid.NewGuid().ToString("N"));
        RedisKey key = grouped.PackedKey;
        CounterKey reserved = key.ToString();
        CounterKey ordinary = $"scalar:{Guid.NewGuid():N}";
        CounterExpiry expiry = CounterExpiry.FromSeconds(30);
        try {
            RedisGroupedCounterWriter.Outcome seed = await grouped.IncrementAsync(new RedisGroupedCounterWriter.Entry[] {
                new(grouped, "member", 3, expiry)
            }, ct);
            Assert.Equal(RedisGroupedCounterWriter.Status.Committed, seed.Status);
            RedisValue original = await db.StringGetAsync(key).WaitAsync(ct);
            long absoluteExpiry = (long)await db.ExecuteAsync("PEXPIRETIME", key.ToString()).WaitAsync(ct);
            Assert.True(absoluteExpiry > 0);
            await managed.SetAsync(ordinary, new(11), CounterExpiry.Infinite, ct);

            Func<Task>[] blocked = [
                () => managed.AtomicIncrementAsync(reserved, 1, CounterExpiry.Infinite, ct).AsTask(),
                () => managed.AtomicIncrementAsync(reserved, 1, expiry, ct).AsTask(),
                () => managed.TryIncrementAsync(reserved, 1, 10, expiry, ct).AsTask(),
                () => managed.TryDecrementAsync(reserved, 1, 0, expiry, ct).AsTask(),
                () => managed.TryCompareExchangeAsync(reserved, new(3), new(7), expiry, ct).AsTask(),
                () => managed.GetAsync(reserved, ct).AsTask(),
                () => managed.GetManyAsync(new CounterKey[] { ordinary, reserved }, ct).AsTask(),
                () => managed.GetManyAsync(new CounterKey[] { ordinary, reserved }, new CounterValue[2], ct).AsTask(),
                () => managed.GetTtlAsync(reserved, ct).AsTask(),
                () => managed.SetAsync(reserved, new(7), expiry, ct).AsTask(),
                () => managed.DeleteAsync(reserved, ct).AsTask()
            ];
            foreach(Func<Task> operation in blocked)
                await Assert.ThrowsAsync<ArgumentException>(operation);

            CounterUpdate[] updates = [new(ordinary, 5, expiry), new(reserved, 1, expiry)];
            long[] results = [-1, -1];
            await Assert.ThrowsAsync<ArgumentException>(() => managed.BatchIncrementAsync(updates, results, ct).AsTask());
            Assert.Equal(new long[] { -1, -1 }, results);
            CounterBatchOutcome[] outcomes = new CounterBatchOutcome[2];
            await Assert.ThrowsAsync<ArgumentException>(() => managed.BatchIncrementWithOutcomesAsync(updates, outcomes, ct).AsTask());
            Assert.All(outcomes, outcome => Assert.Equal(CounterBatchOutcomeStatus.NotApplied, outcome.Status));
            Assert.Equal(11, (await managed.GetAsync(ordinary, ct)).Value);
            Assert.Null(await managed.GetTtlAsync(ordinary, ct));
            Assert.Equal(original, await db.StringGetAsync(key).WaitAsync(ct));
            Assert.Equal(absoluteExpiry, (long)await db.ExecuteAsync("PEXPIRETIME", key.ToString()).WaitAsync(ct));
        }
        finally {
            await db.KeyDeleteAsync([key, ordinary.Value]);
        }
    }
}
