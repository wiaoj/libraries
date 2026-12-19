using Microsoft.Extensions.DependencyInjection;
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
            builder.UseRedis(fixture.Connection);
            builder.AddImmediateCounter("atomic");
            builder.AddImmediateCounter("cas");
            builder.AddImmediateCounter("intake");
        });
        await using ServiceProvider provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IDistributedCounterFactory>();
        await ConditionalCounterContract.VerifyAsync(factory.Create("atomic"), factory.Create("cas"),
            factory.Create("intake"), TestContext.Current.CancellationToken);
    }
}
