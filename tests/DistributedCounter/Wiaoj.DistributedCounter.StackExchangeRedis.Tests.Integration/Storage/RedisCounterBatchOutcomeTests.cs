using StackExchange.Redis;
using Wiaoj.DistributedCounter.StackExchangeRedis.Internal;
using Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Fixtures;

namespace Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Storage;

[Collection(RedisTestCollection.Name)]
public sealed class RedisCounterBatchOutcomeTests(RedisTestFixture fixture) {
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly RedisCounterStorage _storage = new(fixture.Connection);

    [Fact]
    public async Task Partial_batch_retains_confirmed_redis_values_but_does_not_promise_non_application_for_errors() {
        string prefix = $"outcomes:{Guid.NewGuid():N}";
        CounterKey first = prefix + ":first";
        CounterKey failed = prefix + ":failed";
        CounterKey last = prefix + ":last";
        CounterExpiry expiry = CounterExpiry.FromMinutes(3);
        CounterBatchOutcome[] results = new CounterBatchOutcome[3];

        try {
            await this._storage.SetAsync(failed, new(long.MaxValue), CounterExpiry.Infinite, Ct);

            await Assert.ThrowsAsync<RedisServerException>(() => this._storage.BatchIncrementWithOutcomesAsync(
                new CounterUpdate[] { new(first, 2, expiry), new(failed, 1, expiry), new(last, 4, expiry) },
                results, Ct).AsTask());

            Assert.Equal(new CounterBatchOutcome(CounterBatchOutcomeStatus.Applied, 2), results[0]);
            Assert.Equal(CounterBatchOutcomeStatus.Unknown, results[1].Status);
            Assert.Equal(new CounterBatchOutcome(CounterBatchOutcomeStatus.Applied, 4), results[2]);
            Assert.Equal(2, (await this._storage.GetAsync(first, Ct)).Value);
            Assert.Equal(long.MaxValue, (await this._storage.GetAsync(failed, Ct)).Value);
            Assert.Equal(4, (await this._storage.GetAsync(last, Ct)).Value);
        }
        finally {
            await this._storage.DeleteAsync(first, CancellationToken.None);
            await this._storage.DeleteAsync(failed, CancellationToken.None);
            await this._storage.DeleteAsync(last, CancellationToken.None);
        }
    }
}
