using Microsoft.Extensions.DependencyInjection;
using Wiaoj.LoadBalancing.RateLimiting;
using Wiaoj.RateLimiting;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.Integration.Configuration;

[Trait("Category", "Configuration")]
public sealed class ModularAdapterCallbackTests {
    private static readonly TimeSpan Window = TimeSpan.FromHours(1);
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task PoolAndEndpointBuildersConfigureTheAdapterWithoutRepeatingTheirIdentity() {
        const string poolKey = "orders";
        EndpointId endpointId = EndpointId.From("orders-a");
        var services = new ServiceCollection();
        services.AddWiaojRateLimiting(rate => {
            rate.AddPolicy("logical", policy => policy.UseTokenBucket(2, Window));
            rate.AddPolicy("endpoint", policy => policy.UseTokenBucket(1, Window));
        });
        services.AddLoadBalancing(lb => lb.AddKeyedPool<string>(poolKey, pool => {
            pool.AddEndpoint(endpointId, "first", endpoint => {
                Assert.Equal(poolKey, endpoint.ServiceKey);
                Assert.Equal(endpointId, endpoint.Id);
                Assert.Same(endpoint, endpoint.UseRateLimiting(limits => {
                    Assert.Equal(poolKey, limits.ServiceKey);
                    Assert.Equal(endpointId, limits.EndpointId);
                    limits.UseEndpointPolicy("endpoint");
                }));
            });
            Assert.Same(pool, pool.UseRateLimiting(limits => {
                Assert.Equal(poolKey, limits.ServiceKey);
                Assert.Null(limits.EndpointId);
                limits.UseLogicalPolicy("logical");
            }));
        }));

        using var provider = services.BuildServiceProvider();
        var quota = provider.GetRequiredKeyedService<ILoadBalancingRateLimited<string>>(poolKey);
        using(var lease = (await quota.AcquireAsync("tenant", new LoadBalancingContext(), Cancellation)).Lease)
            Assert.Equal(endpointId, lease?.EndpointId);

        var denied = await quota.AcquireAsync("tenant", new LoadBalancingContext(), Cancellation);
        Assert.Equal(LoadBalancingRateLimitOutcome.EndpointDenied, denied.Outcome);
        Assert.Null(denied.Lease);
        Assert.Equal(0, Assert.Single(provider.GetRequiredKeyedService<IEndpointPool<string>>(poolKey).Endpoints).InFlight);
    }
}
