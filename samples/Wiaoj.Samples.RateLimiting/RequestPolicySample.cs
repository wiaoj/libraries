using Wiaoj.DistributedCounter;
using Wiaoj.RateLimiting;

internal static class RequestPolicySample {
    private sealed record Upload(string Tenant, int User);

    public static async Task RunAsync() {
        ServiceCollection services = new();
        var minute = TimeSpan.FromMinutes(1);
        services.AddWiaojRateLimiting(rate => {
            rate.ConfigureCounters(counters => counters.UseInMemory());
            rate.AddNamedPolicy("total", p => p.UseFixedWindow(100, minute));
            rate.AddPolicy<Upload>(p => p.MaxConcurrency(1));
            rate.AddKeyedPolicy<Upload>("uploads", root => {
                root.MaxConcurrency(8).UseNamedPolicy("total")
                    .OnStoreFailure(StoreFailureBehavior.FailClosed, ex => ex is TimeoutException);
                root.PartitionBy(x => x.Tenant, tenant => {
                    tenant.MaxConcurrency(2).UseSlidingWindow(10, minute);
                    tenant.PartitionBy(x => x.User).UseTokenBucket(1, minute).MaxConcurrency(1);
                });
            });
        });
        using var provider = services.BuildServiceProvider(validateScopes: true);
        var limiter = provider.GetRequiredKeyedService<IRequestLimiter<Upload>>("uploads");
        var defaultLimiter = provider.GetRequiredService<IRequestLimiter<Upload>>();
        Upload first = new("A", 1);
        if(await defaultLimiter.TryAcquireAsync(first) is not IConcurrencyPermit slot) throw new InvalidOperationException();
        slot.Dispose();
        if(await limiter.TryAcquireAsync(first) is not IConcurrencyPermit permit) throw new InvalidOperationException();
        using(permit) {
            await Attempt(first);
            await Attempt(new("B", 1));
        }
        await Attempt(first);

        async Task Attempt(Upload request) {
            var result = await limiter.TryAcquireAsync(request);
            switch(result) {
                case IConcurrencyPermit owned:
                    using(owned) Console.WriteLine($"Accepted {request.Tenant}/{request.User}");
                    break;
                case RateLimitRejection rejection:
                    Console.WriteLine($"{rejection.Reason} at scope {result.RejectedScope}");
                    break;
            }
        }
    }
}
