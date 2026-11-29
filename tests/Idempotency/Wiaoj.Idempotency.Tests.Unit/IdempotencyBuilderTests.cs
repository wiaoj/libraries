using Microsoft.Extensions.DependencyInjection;

namespace Wiaoj.Idempotency.Tests.Unit;

public sealed class IdempotencyBuilderTests {
    [Fact]
    public void No_store_is_selected_without_a_provider() {
        var services = new ServiceCollection();
        IIdempotencyBuilder builder = services.AddWiaojIdempotency();

        Assert.Same(services, builder.Services);
        Assert.Empty(services);
    }

    [Fact]
    public void Both_overloads_share_registration_and_do_not_duplicate_the_store() {
        var services = new ServiceCollection();
        IIdempotencyBuilder fluent = services.AddWiaojIdempotency();
        Assert.Same(fluent, fluent.UseInMemory());

        var returned = services.AddWiaojIdempotency(builder => {
            Assert.Same(services, builder.Services);
            builder.UseInMemory();
        });

        Assert.Same(services, returned);
        using var provider = services.BuildServiceProvider();
        Assert.IsType<InMemoryIdempotencyStore>(Assert.Single(provider.GetServices<IIdempotencyStore>()));
    }

    [Fact]
    public void Existing_store_registration_is_not_replaced() {
        var services = new ServiceCollection();
        var custom = new InMemoryIdempotencyStore(TimeProvider.System);
        services.AddIdempotencyStore(_ => custom);

        services.AddWiaojIdempotency(builder => builder.UseInMemory());

        using var provider = services.BuildServiceProvider();
        Assert.Same(custom, Assert.Single(provider.GetServices<IIdempotencyStore>()));
    }
}
