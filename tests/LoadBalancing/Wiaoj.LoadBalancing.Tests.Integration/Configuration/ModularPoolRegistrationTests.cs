using Microsoft.Extensions.DependencyInjection;
using Wiaoj.LoadBalancing.Policies;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.Integration.Configuration;

[Trait("Category", "Configuration")]
public sealed class ModularPoolRegistrationTests {
    private enum PoolName { Catalog }

    [Fact]
    public void FluentAndCallbackRootsComposeWithoutRegisteringImplicitPools() {
        var services = new ServiceCollection();
        var fluent = services.AddLoadBalancing();
        Assert.Same(services, fluent.Services);
        Assert.Same(services, services.AddLoadBalancing(_ => { }));
        Assert.Empty(services);

        fluent.AddKeyedPool<string>("fluent").AddEndpoint("primary", "fluent worker");
        Assert.Same(services, services.AddLoadBalancing(callback => {
            Assert.Same(services, callback.Services);
            callback.AddPool<string>(pool => pool.AddEndpoint("primary", "callback worker"));
        }));

        using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        using var keyedLease = Acquire(provider.GetRequiredKeyedService<ILoadBalancer<string>>("fluent"));
        using var unkeyedLease = Acquire(provider.GetRequiredService<ILoadBalancer<string>>());
        Assert.Equal("fluent worker", keyedLease.Endpoint);
        Assert.Equal("callback worker", unkeyedLease.Endpoint);
    }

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
                });
                pool.AddEndpoint("secondary", nextPayments);
                pool.UseRoundRobin();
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
        var catalogSelector = provider.GetRequiredKeyedService<ILoadBalancerDiagnostics<Uri>>(PoolName.Catalog);
        var paymentsPool = provider.GetRequiredKeyedService<IEndpointPool<Uri>>("payments");
        Assert.Equal(3, Assert.Single(paymentsPool.Endpoints, endpoint => endpoint.Id.Value == "primary").Weight);
        var catalogPool = provider.GetRequiredKeyedService<IEndpointPool<Uri>>(PoolName.Catalog);
        Assert.False(Assert.Single(catalogPool.Endpoints, endpoint => endpoint.Id.Value == "disabled").IsEnabled);
        Assert.Null(provider.GetKeyedService<ILoadBalancer<Uri>>("missing"));
        using var first = Acquire(paymentsSelector);
        using var second = Acquire(paymentsSelector);
        using var fallback = Acquire(defaultSelector);
        Assert.True(catalogSelector.TryAcquire(default, out var catalogLease, out var catalogDecision));
        using var enumPool = Assert.IsAssignableFrom<ILoadBalancerLease<Uri>>(catalogLease);
        Assert.Same(payments, first.Endpoint);
        Assert.Same(nextPayments, second.Endpoint);
        Assert.Same(defaults, fallback.Endpoint);
        Assert.Same(catalog, enumPool.Endpoint);
        Assert.Equal(1, catalogDecision.Disabled);
        Assert.Equal(1, catalogDecision.Eligible);
    }

    [Fact]
    public void LastPoolOptionsSelectorOptionsAndPolicyFactoryWinForTheirRegistration() {
        var services = new ServiceCollection();
        int policyCalls = 0;
        services.AddLoadBalancing(lb => {
            lb.AddKeyedPool<string>("readiness", pool => pool
                .AddEndpoint("primary", "not-ready", _ => { })
                .ConfigurePool(new EndpointPoolOptions { RequireActiveReadiness = false })
                .ConfigurePool(new EndpointPoolOptions { RequireActiveReadiness = true }));
            lb.AddPool<string>(pool => pool
                .AddEndpoint("light", "light", _ => { })
                .AddEndpoint("heavy", "heavy", endpoint => endpoint.WithWeight(3))
                .AddEndpoint("filtered", "filtered", endpoint => endpoint.WithWeight(10))
                .ConfigureSelector(new LoadBalancerOptions<string> {
                    Filter = static (IEndpointState<string> _, in LoadBalancingContext _) => false
                })
                .ConfigureSelector(new LoadBalancerOptions<string> {
                    Filter = static (IEndpointState<string> candidate, in LoadBalancingContext _) =>
                        candidate.Id.Value != "filtered"
                })
                .UsePolicy(static _ => throw new InvalidOperationException("Replaced factory should never run."))
                .UsePolicy(_ => {
                    policyCalls++;
                    return new WeightedLeastInFlightPolicy<string>();
                }));
        });

        Assert.Equal(0, policyCalls);
        using var provider = services.BuildServiceProvider();
        var readiness = provider.GetRequiredKeyedService<ILoadBalancerDiagnostics<string>>("readiness");
        Assert.False(readiness.TryAcquire(default, out _, out var unavailable));
        Assert.Equal(1, unavailable.Unready);
        var selector = provider.GetRequiredService<ILoadBalancerDiagnostics<string>>();
        Assert.Equal(1, policyCalls);
        Assert.True(selector.TryAcquire(default, out var selected, out var decision));
        using var lease = Assert.IsAssignableFrom<ILoadBalancerLease<string>>(selected);
        Assert.Equal("heavy", lease.Endpoint);
        Assert.Equal(2, decision.Eligible);
        Assert.Equal(1, decision.Filtered);
    }

    [Fact]
    public void EndpointMaxInFlightOverridesThePoolDefault() {
        var services = new ServiceCollection();
        services.AddLoadBalancing(lb => lb.AddPool<string>(pool => {
            pool.ConfigurePool(new EndpointPoolOptions { DefaultEndpointMaxInFlight = 5 });
            pool.AddEndpoint("primary", "worker", endpoint => endpoint.WithMaxInFlight(2));
        }));
        using var provider = services.BuildServiceProvider();
        var selector = provider.GetRequiredService<ILoadBalancerDiagnostics<string>>();
        var endpoints = provider.GetRequiredService<IEndpointPool<string>>();
        using var first = Acquire(selector);
        using var second = Acquire(selector);
        Assert.False(selector.TryAcquire(default, out _, out var saturated));
        Assert.Equal(LoadBalancingDecisionReason.NoEligibleBackends, saturated.Reason);
        Assert.Equal(1, saturated.Saturated);
        Assert.Equal(2, Assert.Single(endpoints.Endpoints).InFlight);
        var invalid = new ServiceCollection().AddLoadBalancing();
        Assert.Equal("maxInFlight", Assert.ThrowsAny<ArgumentOutOfRangeException>(() =>
            invalid.AddPool<int>(pool =>
                pool.AddEndpoint("invalid", 1, endpoint => endpoint.WithMaxInFlight(0)))).ParamName);
    }

    [Fact]
    public void NamedAndTypedPolicyReferencesResolveFromTheProvider() {
        var services = new ServiceCollection();
        services.AddSingleton<LeastInFlightPolicy<string>>();
        services.AddKeyedSingleton<ILoadBalancingPolicy<string>>("named", (_, _) => new RoundRobinPolicy<string>());
        services.AddLoadBalancing(lb => {
            lb.AddPool<string>(pool => {
                pool.AddEndpoint("typed", "typed");
                pool.UsePolicy<string, LeastInFlightPolicy<string>>();
            });
            lb.AddKeyedPool<string>("keyed", pool => {
                pool.AddEndpoint("named", "named");
                pool.UsePolicy("named");
            });
        });

        using var provider = services.BuildServiceProvider();
        Assert.Equal("LeastInFlight", provider.GetRequiredService<ILoadBalancer<string>>().PolicyName);
        Assert.Equal("RoundRobin", provider.GetRequiredKeyedService<ILoadBalancer<string>>("keyed").PolicyName);
    }

    [Fact]
    public void ConflictingPolicyReferencesUseTheLastConfiguredSlot() {
        var services = new ServiceCollection();
        services.AddSingleton<LeastInFlightPolicy<string>>();
        services.AddKeyedSingleton<ILoadBalancingPolicy<string>>("first", (_, _) => new RoundRobinPolicy<string>());
        services.AddKeyedSingleton<ILoadBalancingPolicy<string>>("second", (_, _) => new PowerOfTwoChoicesPolicy<string>());
        services.AddLoadBalancing(lb => lb.AddPool<string>(pool => {
            pool.AddEndpoint("primary", "worker");
            pool.UsePolicy("first");
            pool.UsePolicy<string, LeastInFlightPolicy<string>>();
            pool.UsePolicy("second");
        }));

        using var provider = services.BuildServiceProvider();
        Assert.Equal("PowerOfTwoChoices", provider.GetRequiredService<ILoadBalancer<string>>().PolicyName);
    }

    [Fact]
    public void MissingNamedPolicyFailsWhenTheSelectorActivates() {
        var services = new ServiceCollection();
        services.AddLoadBalancing(lb => lb.AddPool<string>(pool => {
            pool.AddEndpoint("primary", "worker");
            pool.UsePolicy("missing");
        }));

        using var provider = services.BuildServiceProvider();
        Assert.ThrowsAny<InvalidOperationException>(() => provider.GetRequiredService<ILoadBalancer<string>>());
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
        Assert.Equal("configure", Assert.ThrowsAny<ArgumentNullException>(() => builder.AddPool<string>(null!)).ParamName);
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
        Assert.Throws<InvalidOperationException>(() => endpointBuilder.WithEnabled(false));
        Assert.Throws<InvalidOperationException>(() => poolBuilder.AddEndpoint("ignored", "second"));
        Assert.Throws<InvalidOperationException>(() => poolBuilder.UsePolicy(_ => throw new NotSupportedException()));

        using var provider = services.BuildServiceProvider();
        using var lease = Acquire(provider.GetRequiredService<ILoadBalancer<string>>());
        Assert.Equal("first", lease.Endpoint);
        Assert.Equal(1, policyCalls);
        Assert.Single(provider.GetRequiredService<IEndpointPool<string>>().Endpoints);
    }

    [Fact]
    public void FluentBuildersRemainMutableUntilFirstActivationAndKeepFirstRegistration() {
        var services = new ServiceCollection();
        var builder = DependencyInjectionTests.CaptureBuilder(services);
        var pool = builder.AddKeyedPool<string>(PoolName.Catalog);
        var endpoint = pool.AddEndpoint("primary", "first").WithWeight(3);
        Assert.Equal(PoolName.Catalog, endpoint.ServiceKey);
        Assert.Equal("primary", endpoint.Id.Value);
        var fallback = builder.AddPool<string>();
        fallback.AddEndpoint("primary", "fallback").WithWeight(2);
        // A failed nested callback cannot publish a partial endpoint or keep its ID.
        Assert.Throws<InvalidOperationException>(() => pool.AddEndpoint("secondary", "discarded",
            _ => throw new InvalidOperationException()));
        pool.AddEndpoint("secondary", "second").WithEnabled(false);
        builder.AddKeyedPool<string>(PoolName.Catalog).AddEndpoint("ignored", "ignored");
        builder.AddKeyedPool<string>(PoolName.Catalog, _ => throw new InvalidOperationException());
        using var provider = services.BuildServiceProvider();
        var registeredPool = provider.GetRequiredKeyedService<IEndpointPool<string>>(PoolName.Catalog);
        Assert.Equal(["first", "second"], registeredPool.Endpoints.Select(item => item.Endpoint));
        Assert.Equal(3, registeredPool.Endpoints[0].Weight);
        Assert.False(registeredPool.Endpoints[1].IsEnabled);
        Assert.Throws<InvalidOperationException>(() => endpoint.WithWeight(9));
        Assert.Throws<InvalidOperationException>(() => pool.AddEndpoint("late", "late"));
        using var keyed = Acquire(provider.GetRequiredKeyedService<ILoadBalancer<string>>(PoolName.Catalog));
        using var unkeyed = Acquire(provider.GetRequiredService<ILoadBalancer<string>>());
        Assert.Equal("first", keyed.Endpoint);
        Assert.Equal("fallback", unkeyed.Endpoint);
    }

    private static ILoadBalancerLease<T> Acquire<T>(ILoadBalancer<T> selector) =>
        selector.TryAcquire(default, out var lease) ? lease! : throw new InvalidOperationException("No endpoint available.");
}
