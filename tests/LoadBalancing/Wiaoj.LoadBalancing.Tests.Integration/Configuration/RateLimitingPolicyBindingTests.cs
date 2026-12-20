using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.LoadBalancing.Policies;
using Wiaoj.LoadBalancing.RateLimiting;
using Wiaoj.RateLimiting;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.Integration.Configuration;

[Trait("Category", "Configuration")]
public sealed class RateLimitingPolicyBindingTests {
    private static readonly EndpointId A = EndpointId.From("a");
    private static readonly EndpointId B = EndpointId.From("b");
    private static readonly TimeSpan Window = TimeSpan.FromHours(1);
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private sealed record LogicalRequest(string Tenant);
    private sealed record EndpointRequest(EndpointId Id);

    [Fact]
    public async Task TwoUriPoolsKeepIndependentQuotasForTheSameEndpointIdAndPolicyName() {
        var services = new ServiceCollection();
        services.AddWiaojRateLimiting(rate =>
            rate.AddPolicy("endpoint", policy => policy.UseTokenBucket(1, Window)));
        services.AddLoadBalancing(lb => {
            lb.AddKeyedPool<Uri>("first", pool => {
                pool.AddEndpoint("shared", new Uri("https://first.example"));
                pool.UseRateLimiting(limits => limits.UseEndpointPolicy("endpoint"));
            });
            lb.AddKeyedPool<Uri>("second", pool => {
                pool.AddEndpoint("shared", new Uri("https://second.example"));
                pool.UseRateLimiting(limits => limits.UseEndpointPolicy("endpoint"));
            });
        });
        using var provider = services.BuildServiceProvider();
        var first = provider.GetRequiredKeyedService<ILoadBalancingRateLimited<Uri>>("first");
        var second = provider.GetRequiredKeyedService<ILoadBalancingRateLimited<Uri>>("second");

        using(var lease = (await first.AcquireAsync(new LoadBalancingContext(), Cancellation)).Lease)
            Assert.Equal(new Uri("https://first.example"), lease?.Endpoint);

        var denied = await first.AcquireAsync(new LoadBalancingContext(), Cancellation);
        Assert.Equal(LoadBalancingRateLimitOutcome.EndpointDenied, denied.Outcome);
        Assert.Null(denied.Lease);

        using(var lease = (await second.AcquireAsync(new LoadBalancingContext(), Cancellation)).Lease)
            Assert.Equal(new Uri("https://second.example"), lease?.Endpoint);
    }

    [Fact]
    public async Task LogicalDenialReturnsBeforeEndpointSelection() {
        var picks = new FirstPolicy();
        var services = new ServiceCollection();
        services.AddWiaojRateLimiting(rate => {
            rate.AddPolicy("logical", policy => policy.UseTokenBucket(1, Window));
            rate.AddPolicy("endpoint", policy => policy.UseTokenBucket(10, Window));
        });
        services.AddLoadBalancing(lb => lb.AddPool<string>(pool => {
            pool.AddEndpoint(A, "first");
            pool.AddEndpoint(B, "second");
            pool.UsePolicy(_ => picks);
            pool.UseRateLimiting(limits => limits.UseLogicalPolicy("logical").UseEndpointPolicy("endpoint"));
        }));
        using var provider = services.BuildServiceProvider();
        var quota = provider.GetRequiredService<ILoadBalancingRateLimited<string>>();
        var pool = provider.GetRequiredService<IEndpointPool<string>>();

        using(var lease = (await quota.AcquireAsync("tenant", new LoadBalancingContext(), Cancellation)).Lease)
            Assert.Equal(A, lease?.EndpointId);
        Assert.Equal(new[] { A }, picks.Picks);

        var denied = await quota.AcquireAsync("tenant", new LoadBalancingContext(), Cancellation);
        Assert.Equal(LoadBalancingRateLimitOutcome.LogicalDenied, denied.Outcome);
        Assert.NotNull(denied.LogicalRejection);
        Assert.Null(denied.Lease);
        // No reselection after a global (logical) refusal.
        Assert.Equal(new[] { A }, picks.Picks);
        Assert.All(pool.Endpoints, endpoint => Assert.Equal(0, endpoint.InFlight));
    }

    [Fact]
    public async Task EndpointRefusalReleasesTheLeaseAndMayReselectWhileExhaustionStops() {
        var picks = new FirstPolicy();
        var services = new ServiceCollection();
        services.AddWiaojRateLimiting(rate =>
            rate.AddPolicy("endpoint", policy => policy.UseTokenBucket(1, Window)));
        services.AddLoadBalancing(lb => lb.AddPool<string>(pool => {
            pool.AddEndpoint(A, "first");
            pool.AddEndpoint(B, "second");
            pool.UsePolicy(_ => picks);
            pool.UseRateLimiting(limits => limits.UseEndpointPolicy("endpoint"));
        }));
        using var provider = services.BuildServiceProvider();
        var quota = provider.GetRequiredService<ILoadBalancingRateLimited<string>>();
        var pool = provider.GetRequiredService<IEndpointPool<string>>();

        using(var first = (await quota.AcquireAsync(new LoadBalancingContext(), Cancellation)).Lease)
            Assert.Equal(A, first?.EndpointId);

        var second = await quota.AcquireAsync(new LoadBalancingContext(), Cancellation);
        using(second.Lease) {
            Assert.Equal(LoadBalancingRateLimitOutcome.Acquired, second.Outcome);
            Assert.Equal(B, second.Lease?.EndpointId);
        }
        Assert.Equal(new[] { A, A, B }, picks.Picks);
        Assert.All(pool.Endpoints, endpoint => Assert.Equal(0, endpoint.InFlight));

        var exhausted = await quota.AcquireAsync(new LoadBalancingContext(), Cancellation);
        Assert.Equal(LoadBalancingRateLimitOutcome.EndpointDenied, exhausted.Outcome);
        Assert.NotNull(exhausted.EndpointRejection);
        Assert.Null(exhausted.Lease);
        Assert.All(pool.Endpoints, endpoint => Assert.Equal(0, endpoint.InFlight));
    }

    [Fact]
    public async Task TypedLogicalAndEndpointPolicyReferencesUseTheirOwnRequestTypes() {
        var picks = new FirstPolicy();
        var services = new ServiceCollection();
        services.AddWiaojRateLimiting(rate => {
            rate.AddPolicy<LogicalRequest>(policy => policy.UseTokenBucket(1, Window));
            rate.AddPolicy<EndpointRequest>(policy => policy
                .PartitionBy(request => request.Id.Value).UseTokenBucket(1, Window));
        });
        services.AddLoadBalancing(lb => lb.AddPool<string>(pool => {
            pool.AddEndpoint(A, "first");
            pool.AddEndpoint(B, "second");
            pool.UsePolicy(_ => picks);
            pool.UseRateLimiting(limits => limits
                .UseLogicalPolicy<LogicalRequest>(context => new((string)context.State!))
                .UseEndpointPolicy<EndpointRequest>((_, id) => new(id)));
        }));
        using var provider = services.BuildServiceProvider();
        var quota = provider.GetRequiredService<ILoadBalancingRateLimited<string>>();

        var context = new LoadBalancingContext { State = "tenant" };
        using((await quota.AcquireAsync(context, Cancellation)).Lease) { }
        Assert.Equal(new[] { A }, picks.Picks);
        var logicalDenied = await quota.AcquireAsync(context, Cancellation);
        Assert.Equal(LoadBalancingRateLimitOutcome.LogicalDenied, logicalDenied.Outcome);
        Assert.Equal(new[] { A }, picks.Picks);
    }

    [Fact]
    public void ConflictingReferencesAreRejectedWithoutAddingDescriptors() {
        var services = new ServiceCollection();
        var builder = services.AddLoadBalancing();
        builder.AddKeyedPool<string>("orders", pool => {
            Assert.Equal("orders", pool.ServiceKey);
            ILoadBalancingEndpointBuilder<string>? endpointBuilder = null;
            pool.AddEndpoint("a", "first", endpoint => {
                endpointBuilder = endpoint;
                endpoint.UseRateLimiting(limits => {
                    Assert.Equal("orders", limits.ServiceKey);
                    Assert.Equal(A, limits.EndpointId);
                    limits.UseEndpointPolicy("endpoint-a");
                });
            });
            pool.UseRateLimiting(limits => {
                Assert.Equal("orders", limits.ServiceKey);
                Assert.Null(limits.EndpointId);
                limits.UseLogicalPolicy("logical-one");
                limits.UseEndpointPolicy("endpoint-one");
            });

            var before = services.ToArray();
            Assert.Throws<InvalidOperationException>(() =>
                pool.UseRateLimiting(limits => limits.UseLogicalPolicy("logical-two")));
            Assert.Equal(before, services.ToArray());
            Assert.Throws<InvalidOperationException>(() =>
                pool.UseRateLimiting(limits => limits.UseEndpointPolicy("endpoint-two")));
            Assert.Equal(before, services.ToArray());
            Assert.Throws<InvalidOperationException>(() =>
                pool.UseRateLimiting(limits => limits.UseLogicalPolicy<LogicalRequest>(_ => new("tenant"))));
            Assert.Equal(before, services.ToArray());
            Assert.Throws<InvalidOperationException>(() =>
                endpointBuilder!.UseRateLimiting(limits => limits.UseEndpointPolicy("endpoint-b")));
            Assert.Equal(before, services.ToArray());
            Assert.Throws<InvalidOperationException>(() =>
                endpointBuilder!.UseRateLimiting(limits => limits.UseLogicalPolicy("pool-only")));
            Assert.Equal(before, services.ToArray());

            // Repeating the exact reference is a no-op.
            pool.UseRateLimiting(limits => limits.UseLogicalPolicy("logical-one").UseEndpointPolicy("endpoint-one"));
            Assert.Equal(before, services.ToArray());
        });
    }

    private sealed class FirstPolicy : ILoadBalancingPolicy<string> {
        private readonly ConcurrentQueue<EndpointId> _picks = new();
        public EndpointId[] Picks => _picks.ToArray();
        public string Name => "First";

        public IEndpointState<string>? Select(ReadOnlySpan<IEndpointState<string>> candidates, in LoadBalancingContext context) {
            if(candidates.IsEmpty)
                return null;
            _picks.Enqueue(candidates[0].Id);
            return candidates[0];
        }
    }
}
