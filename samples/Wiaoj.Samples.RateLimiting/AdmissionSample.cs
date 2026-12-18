using Wiaoj.DistributedCounter;
using Wiaoj.RateLimiting;

internal static class AdmissionSample {
    private sealed record Upload(string Tenant, int User);

    public static async Task RunAsync() {
        ServiceCollection services = new();
        var minute = TimeSpan.FromMinutes(1);
        services.AddWiaojRateLimiting(rate => {
            rate.ConfigureCounters(counters => counters.UseInMemory());
            rate.AddPolicy("total", p => p.UseFixedWindow(100, minute));
            rate.AddPolicy("tenant", p => p.UseSlidingWindow(10, minute));
            rate.AddAdmissionPolicy<Upload>("uploads", root => {
                root.MaxConcurrency(8).UsePolicy("total")
                    .OnStoreFailure(StoreFailureBehavior.FailClosed, ex => ex is TimeoutException);
                root.PartitionBy(x => x.Tenant, tenant => {
                    tenant.MaxConcurrency(2).UsePolicy("tenant");
                    tenant.PartitionBy(x => x.User).UseTokenBucket(1, minute).MaxConcurrency(1);
                });
            });
        });
        using var provider = services.BuildServiceProvider(validateScopes: true);
        var limiter = provider.GetRequiredKeyedService<IAdmissionLimiter<Upload>>("uploads");
        Upload first = new("A", 1);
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
