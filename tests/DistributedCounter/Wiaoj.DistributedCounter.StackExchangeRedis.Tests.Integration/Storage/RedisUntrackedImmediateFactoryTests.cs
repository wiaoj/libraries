using Microsoft.Extensions.DependencyInjection;
using Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Fixtures;

namespace Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Storage;

[Collection(RedisTestCollection.Name)]
public sealed class RedisUntrackedImmediateFactoryTests(RedisTestFixture fixture) {
    [Fact]
    public async Task FiftyReacquisitionsShareRedisBalanceAndUntrackedKeysSurviveFactoryReset() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string name = $"untracked:{Guid.NewGuid():N}";
        ServiceCollection services = new();
        services.AddDistributedCounter(builder => {
            builder.UseRedisConnection(fixture.Connection);
            builder.AddImmediateCounter(name);
        });
        await using ServiceProvider provider = services.BuildServiceProvider();
        var untracked = Assert.IsAssignableFrom<IUntrackedImmediateCounterFactory>(
            provider.GetRequiredService<IDistributedCounterFactory>());
        IDistributedCounter a = untracked.CreateUntrackedImmediate(name, "window");
        IDistributedCounter b = untracked.CreateUntrackedImmediate(name, "window");
        CounterExpiry ttl = CounterExpiry.FromMinutes(2);
        try {
            for(int round = 1; round <= 50; round++) {
                IDistributedCounter reacquired = untracked.CreateUntrackedImmediate(name, "window");
                await Task.WhenAll(a.IncrementAsync(1, ttl, ct).AsTask(), reacquired.IncrementAsync(1, ttl, ct).AsTask());
                Assert.Equal(2 * round, (await b.GetValueAsync(ct)).Value);
            }
            Assert.NotSame(a, b);
            await provider.GetRequiredService<IDistributedCounterService>().ResetAllAsync(ct);
            Assert.Equal(100, (await a.GetValueAsync(ct)).Value);
            Assert.True(await fixture.Connection.GetDatabase().KeyTimeToLiveAsync(a.Key.Value).WaitAsync(ct) > TimeSpan.Zero);
        }
        finally {
            await a.ResetAsync(CancellationToken.None);
        }
    }
}
