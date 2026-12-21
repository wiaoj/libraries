using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StackExchange.Redis;

namespace Wiaoj.Idempotency.StackExchangeRedis.Tests.Integration;

/// <summary>The builder bridge registers the Redis store without connecting. Needs no Redis.</summary>
[Trait("Category", "Integration")]
[Trait("Component", "Idempotency")]
[Trait("Feature", "RedisBuilder")]
public sealed class RedisIdempotencyBuilderTests {
    private sealed class MarkerException : Exception;

    [Fact]
    public void TheBuilderBridgeReplacesTheStoreForwardsOptionsAndReturnsTheBuilder() {
        ServiceCollection services = new();
        ServiceDescriptor existing = ServiceDescriptor.Singleton<IIdempotencyStore>(
            _ => throw new InvalidOperationException("must be replaced"));
        services.Add(existing);
        bool configured = false;

        services.AddWiaojIdempotency(builder =>
            Assert.Same(builder, builder.UseRedis(_ => configured = true)));
        services.AddWiaojIdempotency(builder => Assert.Same(builder, builder.UseRedis()));

        Assert.True(configured);
        Assert.DoesNotContain(existing, services);
        Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IIdempotencyStore));
    }

    [Fact]
    public void TheKeyedBuilderBridgeResolvesTheMultiplexerAtTheGivenKey() {
        ServiceCollection services = new();
        services.AddKeyedSingleton<IConnectionMultiplexer>("claims", (_, _) => throw new MarkerException());
        bool configured = false;

        services.AddWiaojIdempotency(builder =>
            Assert.Same(builder, builder.UseKeyedRedis("claims", _ => configured = true)));
        services.AddWiaojIdempotency(builder => Assert.Same(builder, builder.UseKeyedRedis("claims")));

        Assert.True(configured);
        Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IIdempotencyStore));
        using ServiceProvider provider = services.BuildServiceProvider();
        Assert.Throws<MarkerException>(() => provider.GetRequiredService<IIdempotencyStore>());
    }
}
