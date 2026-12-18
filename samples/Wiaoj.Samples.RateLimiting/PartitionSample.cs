using Wiaoj.RateLimiting;

internal static class PartitionSample {
    private sealed record Request(string Tenant, int User);

    public static async Task RunAsync() {
        ServiceCollection services = new();
        services.AddWiaojRateLimiting(rl => rl.AddKeyedPartitionedPolicy<Request>("catalog", root => {
            TimeSpan minute = TimeSpan.FromMinutes(1);
            root.UseTokenBucket(100, minute);
            root.PartitionBy(x => x.Tenant, tenant => {
                tenant.UseTokenBucket(10, minute);
                tenant.PartitionBy(x => x.User, user => user.UseTokenBucket(1, minute));
            });
        }));

        using ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);
        var limiter = provider.GetRequiredKeyedService<IPartitionedRateLimiter<Request>>("catalog");
        foreach(string tenant in new[] { "A", "A", "B" }) {
            RateLimitDecision decision = await limiter.TryAcquireAsync(new Request(tenant, 1));
            Console.WriteLine($"{tenant}/1 allowed = {decision is RateLimitAdmission}");
        }
    }
}
