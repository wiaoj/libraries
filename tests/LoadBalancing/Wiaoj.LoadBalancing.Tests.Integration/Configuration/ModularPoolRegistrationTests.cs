using Microsoft.Extensions.DependencyInjection;
using Wiaoj.LoadBalancing.Policies;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.Integration.Configuration;

[Trait("Category", "Configuration")]
public sealed class ModularPoolRegistrationTests {
    private enum PoolName { Catalog }

    [Fact]
    public void PoolAndEndpointCallbacksCarryTheExactKeyAndResolveIndependentSelectors() {
        var services = new ServiceCollection();
        Uri defaults = new("https://default.example");
        Uri payments = new("https://payments.example");
        Uri nextPayments = new("https://payments-next.example");
        Uri catalog = new("https://catalog.example");
        services.AddLoadBalancing(lb => {
            lb.AddPool<Uri>(pool => {
                Assert.Null(pool.ServiceKey);
                pool.AddEndpoint("primary", defaults, endpoint => Assert.Null(endpoint.ServiceKey));
            });
            lb.AddKeyedPool<Uri>("payments", pool => {
                Assert.Equal("payments", pool.ServiceKey);
                pool.AddEndpoint("primary", payments, endpoint => {
                    Assert.Same(pool.ServiceKey, endpoint.ServiceKey);
                    Assert.Equal("primary", endpoint.Id.Value);
                    Assert.Same(payments, endpoint.Endpoint);
                    endpoint.WithWeight(3);
                }).AddEndpoint("secondary", nextPayments).UseRoundRobin();
            });
            lb.AddKeyedPool<Uri>(PoolName.Catalog, pool => {
                Assert.Equal(PoolName.Catalog, pool.ServiceKey);
                pool.AddEndpoint("primary", catalog, endpoint => Assert.Same(pool.ServiceKey, endpoint.ServiceKey));
                pool.AddEndpoint("disabled", nextPayments, endpoint => endpoint.WithEnabled(false));
            });
        });

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var defaultSelector = provider.GetRequiredService<ILoadBalancer<Uri>>();
        var paymentsSelector = provider.GetRequiredKeyedService<ILoadBalancer<Uri>>("payments");
        var catalogSelector = provider.GetRequiredKeyedService<ILoadBalancer<Uri>>(PoolName.Catalog);
        Assert.Null(provider.GetKeyedService<ILoadBalancer<Uri>>("missing"));
        using var first = Acquire(paymentsSelector);
        using var second = Acquire(paymentsSelector);
        using var fallback = Acquire(defaultSelector);
        using var enumPool = Acquire(catalogSelector);
        Assert.Same(payments, first.Endpoint);
        Assert.Same(nextPayments, second.Endpoint);
        Assert.Same(defaults, fallback.Endpoint);
        Assert.Same(catalog, enumPool.Endpoint);
    }

    [Fact]
    public void FirstCompleteRegistrationWinsAcrossLegacyAndModularOverloads() {
        var services = new ServiceCollection();
        var builder = DependencyInjectionTests.CaptureBuilder(services);
        builder.AddPool<string>([new(EndpointId.From("backend"), "legacy")], static _ => new RoundRobinPolicy<string>());
        builder.AddKeyedPool<string>("key", pool => pool.AddEndpoint("backend", "modular"));
        int count = services.Count;

        builder.AddPool<string>(_ => throw new InvalidOperationException("Do not run a repeated callback."));
        builder.AddKeyedPool<string>("key", _ => throw new InvalidOperationException("Do not run a repeated callback."));
        builder.AddKeyedPool<string>("key", [new(EndpointId.From("backend"), "ignored")],
            static _ => throw new InvalidOperationException("Do not resolve a repeated factory."));

        Assert.Equal(count, services.Count);
        using var provider = services.BuildServiceProvider();
        using var unkeyed = Acquire(provider.GetRequiredService<ILoadBalancer<string>>());
        using var keyed = Acquire(provider.GetRequiredKeyedService<ILoadBalancer<string>>("key"));
        Assert.Equal("legacy", unkeyed.Endpoint);
        Assert.Equal("modular", keyed.Endpoint);
    }

    [Fact]
    public void ValidationAndCallbackFailureDoNotPublishPartialDescriptors() {
        var services = new ServiceCollection();
        var builder = DependencyInjectionTests.CaptureBuilder(services);
        var before = services.ToArray();
        Assert.Throws<ArgumentException>(() => builder.AddPool<string>(pool => {
            pool.AddEndpoint("duplicate", "first");
            pool.AddEndpoint("duplicate", "second");
        }));
        Assert.Throws<InvalidOperationException>(() => builder.AddPool<string>(pool =>
            pool.AddEndpoint("backend", "endpoint", _ => throw new InvalidOperationException("Invalid configuration."))));
        Assert.Throws<ArgumentNullException>(() => builder.AddPool<string>(null!));
        Assert.Throws<ArgumentException>(() => builder.AddKeyedPool<string>(KeyedService.AnyKey, pool => pool.UseRoundRobin()));
        Assert.Equal<ServiceDescriptor>(before, services);

        services.AddKeyedSingleton<ILoadBalancer<string>>("competing", static (_, _) => throw new NotSupportedException());
        int count = services.Count;
        Assert.Throws<InvalidOperationException>(() => builder.AddKeyedPool<string>(
            "competing", _ => throw new NotSupportedException("A competing registration must be rejected first.")));
        Assert.Equal(count, services.Count);
    }

    [Fact]
    public void RetainedEndpointAndPoolBuildersCannotAlterTheRegisteredSnapshotOrFactory() {
        var services = new ServiceCollection();
        ILoadBalancingPoolBuilder<string> poolBuilder = null!;
        ILoadBalancingEndpointBuilder<string> endpointBuilder = null!;
        int policyCalls = 0;
        var builder = DependencyInjectionTests.CaptureBuilder(services);
        builder.AddPool<string>(pool => {
            poolBuilder = pool;
            pool.AddEndpoint("primary", "first", endpoint => endpointBuilder = endpoint);
            pool.UsePolicy(_ => {
                policyCalls++;
                return new RoundRobinPolicy<string>();
            });
        });
        Assert.Equal(0, policyCalls);
        endpointBuilder.WithEnabled(false);
        poolBuilder.AddEndpoint("ignored", "second");
        poolBuilder.UsePolicy(_ => throw new NotSupportedException());

        using var provider = services.BuildServiceProvider();
        using var lease = Acquire(provider.GetRequiredService<ILoadBalancer<string>>());
        Assert.Equal("first", lease.Endpoint);
        Assert.Equal(1, policyCalls);
        Assert.Single(provider.GetRequiredService<IEndpointPool<string>>().Endpoints);
    }

    private static ILoadBalancerLease<T> Acquire<T>(ILoadBalancer<T> selector) =>
        selector.TryAcquire(default, out var lease) ? lease! : throw new InvalidOperationException("No endpoint available.");
}
