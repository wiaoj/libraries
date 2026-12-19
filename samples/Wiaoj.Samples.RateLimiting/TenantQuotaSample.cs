using Wiaoj.DistributedCounter.StackExchangeRedis;
using System.Globalization;
using System.Threading.RateLimiting;
using StackExchange.Redis;
using Wiaoj.DistributedCounter;
using Wiaoj.RateLimiting;
using FixedWindowRateLimiter = Wiaoj.RateLimiting.FixedWindowRateLimiter;
using TokenBucketRateLimiter = System.Threading.RateLimiting.TokenBucketRateLimiter;

internal static class TenantQuotaSample {
    private const int SharedLimit = 2;
    private const int RedisAsyncTimeoutMs = 1500;
    private static readonly TimeSpan SharedWindow = TimeSpan.FromMinutes(1);

    internal static void Configure(WebApplicationBuilder builder, string redis, string policy = "sample-tenant-quota",
        int localLimit = 4, bool autoReplenish = true) {
        builder.Services.AddSingleton(_ => new TokenBucketRateLimiter(new TokenBucketRateLimiterOptions {
            TokenLimit = localLimit,
            TokensPerPeriod = localLimit,
            ReplenishmentPeriod = TimeSpan.FromSeconds(5),
            AutoReplenishment = autoReplenish,
            QueueLimit = 0
        }));
        builder.Services.AddDistributedCounter(counter => counter.UseRedisConnection(_ => {
            ConfigurationOptions options = ConfigurationOptions.Parse(redis);
            options.AbortOnConnectFail = false;
            options.BacklogPolicy = BacklogPolicy.FailFast;
            options.AsyncTimeout = RedisAsyncTimeoutMs;
            return options;
        }));
        builder.Services.AddSingleton(sp => new FixedWindowRateLimiter(
            sp.GetRequiredService<IDistributedCounterFactory>(), policy, SharedLimit, SharedWindow));
        builder.Services.AddSingleton<IRateLimitAlgorithm>(sp => sp.GetRequiredService<FixedWindowRateLimiter>());
    }

    internal static void Map(WebApplication app, Func<HttpContext, string?> resolveTenant) {
        app.MapGet("/api/tenant-quota", async (HttpContext context, TokenBucketRateLimiter burst) => {
            string? tenant = resolveTenant(context);
            if(string.IsNullOrEmpty(tenant))
                return Results.Unauthorized();

            // This is a spent rate token, not a refundable concurrency lease.
            using RateLimitLease local = burst.AttemptAcquire(1);
            if(!local.IsAcquired) {
                TimeSpan? retryAfter = local.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan retry) ? retry : null;
                return Deny(context, "local-burst", retryAfter);
            }

            RateLimitDecision shared;
            try {
                // Resolve only after the local permit: this can initialize the Redis multiplexer.
                var quota = context.RequestServices.GetRequiredService<IRateLimitAlgorithm>();
                shared = await quota.TryAcquireAsync(tenant, 1, context.RequestAborted);
            }
            catch(Exception e) when(e is RedisConnectionException or RedisTimeoutException or TimeoutException) {
                // Unknown outcome: Redis may already have spent the permit. Do not retry or allow.
                return Results.Json(new { outcome = "shared-quota-unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            return shared.IsAllowed
                ? Results.Json(new { outcome = "allowed" })
                : Deny(context, "shared-quota", shared.RetryAfter);
        });
    }

    private static IResult Deny(HttpContext context, string outcome, TimeSpan? retryAfter) {
        if(retryAfter is { } delay)
            context.Response.Headers.RetryAfter = Math.Ceiling(delay.TotalSeconds).ToString(CultureInfo.InvariantCulture);

        return Results.Json(new { outcome }, statusCode: StatusCodes.Status429TooManyRequests);
    }
}
