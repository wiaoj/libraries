using Microsoft.Extensions.DependencyInjection;
using Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Fixtures;

namespace Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Storage;

[Collection(RedisTestCollection.Name)]
public sealed class RedisCounterAggregateTests(RedisTestFixture fixture) {
    [Fact]
    public async Task ConcurrentCounterWritesAndBatchedSummariesMatchRealRedisValues() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string prefix = $"aggregate:{Guid.NewGuid():N}:";
        ServiceCollection services = new();
        services.AddDistributedCounter(builder => {
            builder.Configure(options => options.GlobalKeyPrefix = prefix);
            builder.UseRedisConnection(fixture.Connection);
            builder.AddImmediateCounter("fixed");
            builder.AddImmediateCounter("moving");
        });
        await using ServiceProvider provider = services.BuildServiceProvider();
        var counters = provider.GetRequiredService<IDistributedCounterFactory>();
        var service = provider.GetRequiredService<IDistributedCounterService>();
        IDistributedCounter stationary = counters.Create("fixed");
        IDistributedCounter moving = counters.Create("moving");
        CounterExpiry expiry = CounterExpiry.FromMinutes(2);
        await stationary.IncrementAsync(-7, expiry, ct);

        for(int round = 1; round <= 50; round++) {
            using var start = new SemaphoreSlim(0, 2);
            async Task<CounterValue> WriteAsync() {
                await start.WaitAsync(ct);
                return await moving.IncrementAsync(1, expiry, ct);
            }
            async Task<CounterAggregate> ReadAsync() {
                await start.WaitAsync(ct);
                return await service.GetAggregateAsync(["fixed", "moving", "fixed", "missing"], ct);
            }

            Task<CounterValue> write = WriteAsync();
            Task<CounterAggregate> read = ReadAsync();
            start.Release(2);
            await Task.WhenAll(write, read);
            Assert.Equal((long)round, (await write).Value);
            CounterAggregate observation = await read;
            Assert.Equal(3, observation.Count);
            Assert.InRange(observation.Sum.Value, round - 8L, round - 7L);
            Assert.Equal(-7L, observation.Minimum.Value);
            Assert.Equal(observation.Sum.Value + 7L, observation.Maximum.Value);
        }

        Assert.Equal(new CounterAggregate(3, 43, -7, 50), await service.GetAggregateAsync(["fixed", "moving", "missing"], ct));
    }
}
