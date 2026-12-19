using Microsoft.Extensions.DependencyInjection;
using Wiaoj.DistributedCounter.Tests.Contracts;

namespace Wiaoj.DistributedCounter.Tests.Unit.Memory;

public sealed class ConditionalCounterContractTests {
    [Fact]
    public async Task ShippedInMemoryCounterSupportsBoundedAdmissionAndExactStateTransition() {
        ServiceCollection services = new();
        services.AddDistributedCounter(builder => {
            builder.UseInMemory();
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
