using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using Wiaoj.RateLimiting.StackExchangeRedis;

#pragma warning disable IDE0130 // Namespace follows the policy builder receiver.
namespace Wiaoj.RateLimiting;
#pragma warning restore IDE0130

/// <summary>Configures explicitly distributed, fail-closed rate limit policies.</summary>
public static class StackExchangeRedisRateLimitPolicyBuilderExtensions {
    /// <summary>Uses one Redis primary key per policy partition, sharing refill and spend across processes.</summary>
    /// <param name="builder">The owning rate limit policy builder.</param>
    /// <param name="scope">Operator-owned domain shared by replicas, distinct from unrelated deployments.</param>
    /// <param name="capacity">The full burst in whole cost units.</param>
    /// <param name="refillPeriod">The time to refill from empty; positive whole milliseconds.</param>
    /// <param name="database">The configured Redis logical database, or -1 for the connection default.</param>
    /// <returns>The same policy builder.</returns>
    /// <remarks>The host owns the singleton <see cref="IConnectionMultiplexer"/>. This policy rejects
    /// generic decorators and built-in composition, performs no automatic resend or local fallback, and uses StoreUnavailable
    /// when an outcome cannot be confirmed.</remarks>
    public static IRateLimitPolicyBuilder UseStackExchangeRedisTokenBucket(this IRateLimitPolicyBuilder builder,
        string scope, int capacity, TimeSpan refillPeriod, int database = -1) {
        ArgumentNullException.ThrowIfNull(builder);
        RedisTokenBucketKey.ValidateText(scope, nameof(scope));
        string policy = builder.PolicyName;
        RedisTokenBucketKey.ValidateText(policy, nameof(builder));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        if(capacity > 1_000_000 || refillPeriod.Ticks % TimeSpan.TicksPerMillisecond != 0 ||
           refillPeriod <= TimeSpan.Zero || refillPeriod > TimeSpan.FromDays(1) ||
           capacity * (refillPeriod.Ticks / TimeSpan.TicksPerMillisecond) > (1L << 40))
            throw new ArgumentOutOfRangeException(nameof(refillPeriod), "Capacity and whole-millisecond period exceed the Redis bucket envelope.");
        ArgumentOutOfRangeException.ThrowIfLessThan(database, -1);
        long periodMilliseconds = refillPeriod.Ticks / TimeSpan.TicksPerMillisecond;

        return builder.UseStandaloneNamedAlgorithm(services => new RedisTokenBucketRateLimiter(
            services.GetRequiredService<IConnectionMultiplexer>().GetDatabase(database), scope, policy, capacity, periodMilliseconds));
    }
}
