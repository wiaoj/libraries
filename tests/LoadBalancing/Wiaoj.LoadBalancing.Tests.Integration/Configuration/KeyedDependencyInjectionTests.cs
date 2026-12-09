using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.LoadBalancing.Policies;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.Integration.Configuration;

[Trait("Category", "Configuration")]
public sealed class KeyedDependencyInjectionTests {
    private static readonly EndpointId Endpoint = EndpointId.From("backend");
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public void OrdersPaymentsAndUnkeyedUseIndependentPoolsAndValueEqualRepeatsAreNoOps() {
        IServiceCollection services = new ServiceCollection();
        var builder = DependencyInjectionTests.CaptureBuilder(services);
        var orders = new PoolKey("orders");
        var payments = new PoolKey("payments");
        int ordersFactoryCalls = 0;
        services.AddKeyedSingleton(typeof(ILoadBalancer<>), KeyedService.AnyKey, typeof(FallbackSelector<>));
        services.AddKeyedSingleton(typeof(ILoadBalancer<>), orders, typeof(FallbackSelector<>));
        builder.AddPool<string>([new(Endpoint, "unkeyed")], _ => new RoundRobinPolicy<string>());
        builder.AddKeyedPool<string>(orders, [new(Endpoint, "orders-worker")], _ => {
            ordersFactoryCalls++;
            return new RoundRobinPolicy<string>();
        });
        builder.AddKeyedPool<string>(payments, [new(Endpoint, "payments-worker")], _ => new RoundRobinPolicy<string>());
        var before = services.ToArray();
        var ignored = Enumerable.Range(0, 1).Select<int, EndpointDefinition<string>>(
            _ => throw new InvalidOperationException("A complete repeat should not enumerate definitions."));

        Assert.Same(builder, builder.AddKeyedPool(new PoolKey("orders"), ignored,
            _ => throw new InvalidOperationException("A complete repeat should not replace a factory.")));
        AssertSameDescriptors(before, services);
        Assert.Equal(0, ordersFactoryCalls);

        using ServiceProvider provider = services.BuildServiceProvider();
        IEndpointPool<string> ordersPool = provider.GetRequiredKeyedService<IEndpointPool<string>>(orders);
        var paymentPool = provider.GetRequiredKeyedService<IEndpointPool<string>>(payments);
        var fallbackPool = provider.GetRequiredService<IEndpointPool<string>>();
        Assert.Same(ordersPool, provider.GetRequiredKeyedService<EndpointPool<string>>(new PoolKey("orders")));
        Assert.NotSame(ordersPool, paymentPool);
        Assert.NotSame(ordersPool, fallbackPool);

        var orderSelector = provider.GetRequiredKeyedService<ILoadBalancer<string>>(orders);
        var paymentSelector = provider.GetRequiredKeyedService<ILoadBalancer<string>>(payments);
        var unkeyed = provider.GetRequiredService<ILoadBalancer<string>>();
        Assert.Same(orderSelector, provider.GetRequiredKeyedService<ILoadBalancer<string>>(new PoolKey("orders")));
        Assert.IsType<FallbackSelector<string>>(provider.GetRequiredKeyedService<ILoadBalancer<string>>(new PoolKey("unlisted")));
        Assert.Equal(1, ordersFactoryCalls);

        using(var orderLease = Acquire(orderSelector)) {
            Assert.Equal("orders-worker", orderLease.Endpoint);
            Assert.Equal(1, Assert.Single(ordersPool.Endpoints).InFlight);
            Assert.Equal(0, Assert.Single(paymentPool.Endpoints).InFlight);
        }
        Assert.True(ordersPool.SetEnabled(Endpoint, false));
        Assert.False(orderSelector.TryAcquire(default, out _));
        using var p = Acquire(paymentSelector);
        using var u = Acquire(unkeyed);
        Assert.Equal("payments-worker", p.Endpoint);
        Assert.Equal("unkeyed", u.Endpoint);
    }

    [Theory]
    [InlineData("missing-alias")]
    [InlineData("missing-diagnostics")]
    [InlineData("missing-marker")]
    [InlineData("duplicates")]
    [InlineData("external")]
    public void DamagedOrCompetingExactKeyFailsWithoutChangingAnyDescriptors(string corruption) {
        const string orders = "orders";
        const string payments = "payments";
        int calls = 0;
        IServiceCollection services = new ServiceCollection();
        var builder = DependencyInjectionTests.CaptureBuilder(services);
        builder.AddKeyedPool<string>(payments, [new(Endpoint, "payments")], _ => new RoundRobinPolicy<string>());
        if(corruption == "external") {
            services.AddKeyedSingleton<ILoadBalancer<string>>(orders, (_, _) => {
                calls++;
                return new FallbackSelector<string>();
            });
        } else {
            builder.AddKeyedPool<string>(orders, [new(Endpoint, "orders")], _ => {
                calls++;
                return new RoundRobinPolicy<string>();
            });
            var owned = services.Where(descriptor => descriptor.IsKeyedService && Equals(descriptor.ServiceKey, orders)).ToArray();
            var management = Assert.Single(owned, descriptor => descriptor.ServiceType == typeof(IEndpointPool<string>));
            var diagnostics = Assert.Single(owned, descriptor => descriptor.ServiceType == typeof(ILoadBalancerDiagnostics<string>));
            var marker = Assert.Single(owned, static descriptor => descriptor.KeyedImplementationInstance is not null);

            if(corruption == "missing-alias")
                Assert.True(services.Remove(management));
            else if(corruption == "missing-diagnostics")
                Assert.True(services.Remove(diagnostics));
            else if(corruption == "missing-marker")
                Assert.True(services.Remove(marker));
            else
                services.Add(management);
        }
        var before = services.ToArray();
        var failed = Assert.Throws<InvalidOperationException>(() => builder.AddKeyedPool<string>(
            orders, [new(Endpoint, "ignored")], _ => { calls++; return new RoundRobinPolicy<string>(); }));

        Assert.Contains("Partial or conflicting keyed registration", failed.Message);
        AssertSameDescriptors(before, services);
        Assert.Equal(0, calls);
        using ServiceProvider provider = services.BuildServiceProvider();
        using var payment = Acquire(provider.GetRequiredKeyedService<ILoadBalancer<string>>(payments));
        Assert.Equal("payments", payment.Endpoint);
    }

    [Fact]
    public void KeyedReadinessRemainsExplicitAndDoesNotAffectOtherKeys() {
        ServiceCollection services = new();
        var builder = DependencyInjectionTests.CaptureBuilder(services);
        builder.AddKeyedPool<string>("orders", [new(Endpoint, "orders")], _ => new RoundRobinPolicy<string>(),
            configure: options => options.Pool = new EndpointPoolOptions { RequireActiveReadiness = true });
        builder.AddKeyedPool<string>("payments", [new(Endpoint, "payments")], _ => new RoundRobinPolicy<string>());

        using ServiceProvider provider = services.BuildServiceProvider();
        var order = Assert.IsType<LoadBalancer<string>>(provider.GetRequiredKeyedService<ILoadBalancer<string>>("orders"));
        Assert.False(order.TryAcquire(default, out _, out var unavailable));
        Assert.Equal(1, unavailable.Unready);

        using var payment = Acquire(provider.GetRequiredKeyedService<ILoadBalancer<string>>("payments"));
        Assert.Equal("payments", payment.Endpoint);
    }

    [Fact]
    public void SpecificKeyIsRequiredAndExecutorDoesNotAcceptUnkeyedOpenOrWildcardFallbacks() {
        IServiceCollection services = new ServiceCollection();
        var builder = DependencyInjectionTests.CaptureBuilder(services);
        builder.AddPool<string>([new(Endpoint, "unkeyed")], _ => new RoundRobinPolicy<string>());
        services.AddKeyedSingleton(typeof(ILoadBalancer<>), "orders", typeof(FallbackSelector<>));
        services.AddKeyedSingleton<ILoadBalancer<string>, FallbackSelector<string>>(KeyedService.AnyKey);
        var before = services.ToArray();
        Assert.Equal("serviceKey", Assert.ThrowsAny<ArgumentNullException>(() => builder.AddKeyedPool<string>(
            null!, [new(Endpoint, "ignored")], _ => new RoundRobinPolicy<string>())).ParamName);
        Assert.Equal("serviceKey", Assert.Throws<ArgumentException>(() => builder.AddKeyedPool<string>(
            KeyedService.AnyKey, [new(Endpoint, "ignored")], _ => new RoundRobinPolicy<string>())).ParamName);

        var noExact = Assert.Throws<InvalidOperationException>(() => builder.AddKeyedCoalescingExecutor<int, string, string>(
            "orders", static (endpoint, _, _) => ValueTask.FromResult(endpoint), 1, TimeSpan.FromSeconds(1)));
        Assert.Contains("requires exactly one closed keyed", noExact.Message);
        AssertSameDescriptors(before, services);
    }

    [Fact]
    public async Task KeyedExecutorsUseTheirExactSelectorsAndProviderDisposalDrainsOwnedLease() {
        const string orders = "orders";
        const string payments = "payments";
        TaskCompletionSource orderedWork = NewSignal();
        TaskCompletionSource canceled = NewSignal();
        IServiceCollection services = new ServiceCollection();
        var builder = DependencyInjectionTests.CaptureBuilder(services);
        builder.AddPool<string>([new(Endpoint, "unkeyed")], _ => new RoundRobinPolicy<string>());
        builder.AddKeyedPool<string>(orders, [new(Endpoint, "orders-worker")], _ => new RoundRobinPolicy<string>());
        builder.AddKeyedPool<string>(payments, [new(Endpoint, "payments-worker")], _ => new RoundRobinPolicy<string>());
        builder.AddKeyedCoalescingExecutor<int, string, string>(orders, async (endpoint, key, token) => {
            using var registration = token.Register(() => canceled.TrySetResult());
            await orderedWork.Task;
            return $"{endpoint}:{key}";
        }, 1, TimeSpan.FromMinutes(1));
        builder.AddKeyedCoalescingExecutor<int, string, string>(payments,
            static (endpoint, key, _) => ValueTask.FromResult($"{endpoint}:{key}"), 1, TimeSpan.FromMinutes(1));
        var before = services.ToArray();

        Assert.Same(builder, builder.AddKeyedCoalescingExecutor<int, string, string>(
            orders, static (_, _, _) => throw new InvalidOperationException("A complete repeat should not run."), 9, TimeSpan.FromMinutes(1)));
        AssertSameDescriptors(before, services);

        ServiceProvider provider = services.BuildServiceProvider();
        Task? disposal = null;
        try {
            var order = provider.GetRequiredKeyedService<ICoalescingExecutor<int, string>>(orders);
            var payment = provider.GetRequiredKeyedService<ICoalescingExecutor<int, string>>(payments);
            var orderPool = provider.GetRequiredKeyedService<IEndpointPool<string>>(orders);
            Assert.NotSame(order, payment);
            Assert.Null(provider.GetService<ICoalescingExecutor<int, string>>());
            Assert.Same(order, provider.GetRequiredKeyedService<ICoalescingExecutor<int, string>>(orders));

            Task<CoalescingResult<string>> first = order.ExecuteAsync(42, Cancellation);
            Task<CoalescingResult<string>> joined = order.ExecuteAsync(42, Cancellation);
            var result = await payment.ExecuteAsync(42, Cancellation);
            Assert.Equal("payments-worker:42", result.Value);
            Assert.False(first.IsCompleted);
            Assert.Equal(CoalescingStatus.CapacityReached, (await order.ExecuteAsync(43, Cancellation)).Status);
            Assert.Equal(1, Assert.Single(orderPool.Endpoints).InFlight);
            Assert.Equal(0, Assert.Single(provider.GetRequiredService<IEndpointPool<string>>().Endpoints).InFlight);

            disposal = provider.DisposeAsync().AsTask();
            await canceled.Task.WaitAsync(Cancellation);
            Assert.False(disposal.IsCompleted);
            Assert.Equal(1, Assert.Single(orderPool.Endpoints).InFlight);
            orderedWork.TrySetResult();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(Cancellation));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => joined.WaitAsync(Cancellation));
            await disposal.WaitAsync(Cancellation);
            Assert.Equal(0, Assert.Single(orderPool.Endpoints).InFlight);
        } finally {
            orderedWork.TrySetResult();
            await (disposal ?? provider.DisposeAsync().AsTask()).WaitAsync(Cancellation);
        }
    }

    [Fact]
    public void ExactKeyWithDuplicateSelectorOrPartialExecutorRegistrationFailsBeforeMutation() {
        const string orders = "orders";
        const string payments = "payments";
        IServiceCollection services = new ServiceCollection();
        var builder = DependencyInjectionTests.CaptureBuilder(services);
        builder.AddKeyedPool<string>(orders, [new(Endpoint, "one")], _ => new RoundRobinPolicy<string>());
        builder.AddKeyedPool<string>(payments, [new(Endpoint, "two")], _ => new RoundRobinPolicy<string>());
        static ValueTask<int> Work(string _, int key, CancellationToken __) => ValueTask.FromResult(key);
        builder.AddKeyedCoalescingExecutor<int, string, int>(orders, Work, 1, TimeSpan.FromSeconds(1));
        var executor = Assert.Single(services, descriptor => descriptor.ServiceType == typeof(ICoalescingExecutor<int, int>));
        Assert.True(services.Remove(executor));
        var partial = services.ToArray();

        Assert.Throws<InvalidOperationException>(() => builder.AddKeyedCoalescingExecutor<int, string, int>(
            orders, Work, 1, TimeSpan.FromSeconds(1)));
        AssertSameDescriptors(partial, services);

        services.AddKeyedSingleton<ILoadBalancer<string>, FallbackSelector<string>>(payments);
        var duplicate = services.ToArray();
        var error = Assert.Throws<InvalidOperationException>(() => builder.AddKeyedCoalescingExecutor<int, string, int>(
            payments, Work, 1, TimeSpan.FromSeconds(1)));
        Assert.Contains("requires exactly one closed keyed", error.Message);
        AssertSameDescriptors(duplicate, services);
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static ILoadBalancerLease<string> Acquire(ILoadBalancer<string> selector) {
        Assert.True(selector.TryAcquire(default, out var lease));
        return lease;
    }

    private static void AssertSameDescriptors(ServiceDescriptor[] expected, IServiceCollection actual) {
        Assert.Equal(expected.Length, actual.Count);
        for(int i = 0; i < expected.Length; i++)
            Assert.Same(expected[i], actual[i]);
    }

    private sealed record PoolKey(string Value);

    private sealed class FallbackSelector<T> : ILoadBalancer<T> {
        public FallbackSelector() { }
        public string PolicyName => "fallback";

        public bool TryAcquire(in LoadBalancingContext context, [NotNullWhen(true)] out ILoadBalancerLease<T>? lease) {
            lease = null;
            return false;
        }

        public bool TryAcquireExcluding(in LoadBalancingContext context, IReadOnlySet<EndpointId> excluded, [NotNullWhen(true)] out ILoadBalancerLease<T>? lease) {
            lease = null;
            return false;
        }
    }
}
