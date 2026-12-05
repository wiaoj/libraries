using Microsoft.Extensions.DependencyInjection;
using Wiaoj.LoadBalancing.Policies;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.Integration.Configuration;

[Trait("Category", "Configuration")]
public sealed class DiagnosticsDependencyInjectionTests {
    private static readonly EndpointId Backend = EndpointId.From("backend");

    [Fact]
    public void BothAliasesUseTheSameSelectorAndExactKeyIsolation() {
        int factories = 0;
        var services = new ServiceCollection();
        services.AddLoadBalancing(builder => {
            builder.AddPool<string>([new(Backend, "plain") { MaxInFlight = 1 }], CreatePolicy);
            builder.AddKeyedPool<string>("orders", [new(Backend, "orders") { MaxInFlight = 1 }], CreatePolicy);
            builder.AddKeyedPool<string>("payments", [new(Backend, "payments") { MaxInFlight = 1 }], CreatePolicy);
        });
        using var provider = services.BuildServiceProvider();

        var plainDiagnostics = provider.GetRequiredService<ILoadBalancerDiagnostics<string>>();
        var ordersSelector = provider.GetRequiredKeyedService<ILoadBalancer<string>>("orders");
        var paymentsDiagnostics = provider.GetRequiredKeyedService<ILoadBalancerDiagnostics<string>>("payments");
        var plainSelector = provider.GetRequiredService<ILoadBalancer<string>>();
        var ordersDiagnostics = provider.GetRequiredKeyedService<ILoadBalancerDiagnostics<string>>("orders");
        var paymentsSelector = provider.GetRequiredKeyedService<ILoadBalancer<string>>("payments");

        Assert.Same(plainSelector, plainDiagnostics);
        Assert.Same(ordersSelector, ordersDiagnostics);
        Assert.Same(paymentsSelector, paymentsDiagnostics);
        Assert.NotSame(plainDiagnostics, ordersDiagnostics);
        Assert.NotSame(ordersDiagnostics, paymentsDiagnostics);
        Assert.Null(provider.GetKeyedService<ILoadBalancerDiagnostics<string>>("absent"));
        Assert.Equal(3, factories);

        Assert.True(ordersDiagnostics.TryAcquire(default, out var orderLease, out var accepted));
        using(orderLease) {
            Assert.Equal("orders", orderLease.Endpoint);
            Assert.Equal(Backend, accepted.SelectedEndpointId);
            Assert.False(ordersSelector.TryAcquire(default, out _));
            Assert.Equal(1, Assert.Single(provider.GetRequiredKeyedService<IEndpointPool<string>>("orders").Endpoints).InFlight);
            Assert.Equal(0, Assert.Single(provider.GetRequiredKeyedService<IEndpointPool<string>>("payments").Endpoints).InFlight);
            Assert.True(paymentsDiagnostics.TryAcquire(default, out var paymentLease, out _));
            using(paymentLease)
                Assert.Equal("payments", paymentLease.Endpoint);
            Assert.True(plainDiagnostics.TryAcquire(default, out var plainLease, out _));
            using(plainLease)
                Assert.Equal("plain", plainLease.Endpoint);
        }

        Assert.True(provider.GetRequiredKeyedService<IEndpointPool<string>>("orders").SetEnabled(Backend, false));
        Assert.False(ordersDiagnostics.TryAcquire(default, out _, out var denied));
        Assert.Equal(1, denied.Disabled);

        ILoadBalancingPolicy<string> CreatePolicy(IServiceProvider _) {
            factories++;
            return new RoundRobinPolicy<string>();
        }
    }

    [Fact]
    public void ACompetingExactDiagnosticAliasIsRejectedWithoutMutatingRegistration() {
        var services = new ServiceCollection();
        services.AddKeyedSingleton<ILoadBalancerDiagnostics<string>>("orders", (_, _) =>
            new LoadBalancer<string>([], new RoundRobinPolicy<string>()));
        var original = Assert.Single(services);

        Assert.Throws<InvalidOperationException>(() => services.AddLoadBalancing(builder =>
            builder.AddKeyedPool<string>("orders", [new(Backend, "orders")], _ => new RoundRobinPolicy<string>())));
        Assert.Same(original, Assert.Single(services));
    }
}
