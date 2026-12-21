#pragma warning disable IDE0130 // Namespace does not match folder structure
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Idempotency.StackExchangeRedis;
using Wiaoj.Preconditions;

namespace Wiaoj.Idempotency;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>Idempotency builder extensions for the Redis-backed store.</summary>
public static class RedisIdempotencyBuilderExtensions {
    /// <summary>Registers the Redis store over the unkeyed <see cref="StackExchange.Redis.IConnectionMultiplexer"/>.</summary>
    /// <param name="builder">The idempotency builder.</param>
    /// <returns>The same builder, for chaining.</returns>
    public static IIdempotencyBuilder UseRedis(this IIdempotencyBuilder builder) =>
        UseRedisCore(builder, configure: null);

    /// <summary>Registers the Redis store over the unkeyed <see cref="StackExchange.Redis.IConnectionMultiplexer"/>.</summary>
    /// <param name="builder">The idempotency builder.</param>
    /// <param name="configure">Key prefix and database configuration.</param>
    /// <returns>The same builder, for chaining.</returns>
    public static IIdempotencyBuilder UseRedis(this IIdempotencyBuilder builder,
        Action<RedisIdempotencyOptions> configure) {
        Preca.ThrowIfNull(configure);
        return UseRedisCore(builder, configure);
    }

    /// <summary>Registers the Redis store over the multiplexer registered at <paramref name="serviceKey"/>.</summary>
    /// <param name="builder">The idempotency builder.</param>
    /// <param name="serviceKey">The key the multiplexer is registered under.</param>
    /// <returns>The same builder, for chaining.</returns>
    public static IIdempotencyBuilder UseKeyedRedis(this IIdempotencyBuilder builder,
        object serviceKey) =>
        UseKeyedRedisCore(builder, serviceKey, configure: null);

    /// <summary>Registers the Redis store over the multiplexer registered at <paramref name="serviceKey"/>.</summary>
    /// <param name="builder">The idempotency builder.</param>
    /// <param name="serviceKey">The key the multiplexer is registered under.</param>
    /// <param name="configure">Key prefix and database configuration.</param>
    /// <returns>The same builder, for chaining.</returns>
    public static IIdempotencyBuilder UseKeyedRedis(this IIdempotencyBuilder builder,
        object serviceKey, Action<RedisIdempotencyOptions> configure) {
        Preca.ThrowIfNull(configure);
        return UseKeyedRedisCore(builder, serviceKey, configure);
    }

    private static IIdempotencyBuilder UseRedisCore(IIdempotencyBuilder builder,
        Action<RedisIdempotencyOptions>? configure) {
        Preca.ThrowIfNull(builder);
        builder.Services.AddRedisIdempotencyStore(configure);
        return builder;
    }

    private static IIdempotencyBuilder UseKeyedRedisCore(IIdempotencyBuilder builder,
        object serviceKey, Action<RedisIdempotencyOptions>? configure) {
        Preca.ThrowIfNull(builder);
        builder.Services.AddKeyedRedisIdempotencyStore(serviceKey, configure);
        return builder;
    }
}
