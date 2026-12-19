using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Fixtures;
using Wiaoj.DistributedCounter.Tests.Contracts;

namespace Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Storage;

[Collection(RedisTestCollection.Name)]
public sealed class RedisConditionalCounterContractTests(RedisTestFixture fixture) {
    [Fact]
    public async Task ShippedRedisCounterSupportsBoundedAdmissionAndExactStateTransition() {
        string prefix = $"conditional:{Guid.NewGuid():N}:";
        ServiceCollection services = new();
        services.AddDistributedCounter(builder => {
            builder.Configure(options => options.GlobalKeyPrefix = prefix);
            builder.UseRedisConnection(fixture.Connection);
            builder.AddImmediateCounter("atomic");
            builder.AddImmediateCounter("cas");
            builder.AddImmediateCounter("intake");
        });
        await using ServiceProvider provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IDistributedCounterFactory>();
        IDistributedCounter atomic = factory.Create("atomic");
        IDistributedCounter cas = factory.Create("cas");
        IDistributedCounter intake = factory.Create("intake");
        // WIAOJ_TEST_REDIS can supply a persistent database. Delete just the physical keys
        // of this run, even after a failure or caller cancellation.
        RedisKey[] keys = [atomic.Key.Value, cas.Key.Value, intake.Key.Value];
        Exception? primaryFailure = null;
        try {
            await ConditionalCounterContract.VerifyAsync(atomic, cas, intake, TestContext.Current.CancellationToken);
        }
        catch(Exception error) {
            primaryFailure = error;
            throw;
        }
        finally {
            try {
                IDatabase db = fixture.Connection.GetDatabase();
                // Separate single-key deletes also work when these test keys span cluster slots.
                await Task.WhenAll(keys.Select(key => db.KeyDeleteAsync(key))).WaitAsync(TimeSpan.FromSeconds(10));
            }
            catch(Exception cleanupError) when(primaryFailure is not null) {
                primaryFailure.Data["Redis cleanup failure"] = cleanupError;
            }
        }
    }
}
