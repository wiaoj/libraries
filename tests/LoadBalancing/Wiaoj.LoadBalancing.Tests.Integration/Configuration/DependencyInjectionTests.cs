using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.LoadBalancing.Policies;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.Integration.Configuration;

[Trait("Category", "Configuration")]
public sealed class DependencyInjectionTests {
    private static readonly EndpointId Endpoint = EndpointId.From("test");
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public void BuilderCallbackRunsOnceAndEmptyConfigurationLeavesServicesUnchanged() {
        IServiceCollection services = new ServiceCollection();
        int invocations = 0;
        Assert.Same(services, services.AddLoadBalancing(builder => {
            Assert.Same(services, builder.Services);
            invocations++;
        }));
        Assert.Equal(1, invocations);
        Assert.Empty(services);
    }

    internal static ILoadBalancingBuilder CaptureBuilder(IServiceCollection services) {
        ILoadBalancingBuilder? captured = null;
        services.AddLoadBalancing(builder => captured = builder);
        return captured ?? throw new InvalidOperationException("The load balancing configuration did not run.");
    }

    [Fact]
    public void OwnerAndSelectorShareOnePoolButEachProviderGetsItsOwnPool() {
        List<EndpointDefinition<string>> definitions = [new(Endpoint, "first")];
        ServiceCollection services = new();
        var builder = DependencyInjectionTests.CaptureBuilder(services);
        services.AddSingleton<RoundRobinPolicy<string>>();
        builder.AddPool(definitions, provider => provider.GetRequiredService<RoundRobinPolicy<string>>());
        definitions.Clear();
        using ServiceProvider provider = services.BuildServiceProvider();
        using ServiceProvider other = services.BuildServiceProvider();
        var pool = provider.GetRequiredService<IEndpointPool<string>>();
        var selector = provider.GetRequiredService<ILoadBalancer<string>>();
        Assert.Same(provider.GetRequiredService<EndpointPool<string>>(), pool);
        Assert.Same(selector, provider.GetRequiredService<ILoadBalancer<string>>());
        Assert.NotSame(pool, other.GetRequiredService<IEndpointPool<string>>());

        using(var initial = Acquire(selector)) {
            Assert.Equal("first", initial.Endpoint);
            Assert.Equal(1, Assert.Single(pool.Endpoints).InFlight);
        }
        Assert.True(pool.SetEnabled(Endpoint, false));
        Assert.False(selector.TryAcquire(default, out _));
        pool.UpdateEndpoints([new(Endpoint, "replacement")]);

        using var replacement = Acquire(selector);
        Assert.Equal("replacement", replacement.Endpoint);
        using var stillOriginal = Acquire(other.GetRequiredService<ILoadBalancer<string>>());
        Assert.Equal("first", stillOriginal.Endpoint);
    }

    [Fact]
    public void CompletePoolRegistrationRepeatsWithoutChangingDescriptorsOrActivatingFactories() {
        int originalFactoryCalls = 0;
        int alternateFactoryCalls = 0;
        ServiceCollection services = new();
        var builder = DependencyInjectionTests.CaptureBuilder(services);
        builder.AddPool<string>([new(Endpoint, "first")], _ => {
            originalFactoryCalls++;
            return new RoundRobinPolicy<string>();
        });
        var before = services.ToArray();
        var mustNotEnumerate = Enumerable.Range(0, 1).Select<int, EndpointDefinition<string>>(
            _ => throw new InvalidOperationException("The repeated configuration should not be enumerated."));

        Assert.Same(builder, builder.AddPool(mustNotEnumerate, _ => {
            alternateFactoryCalls++;
            return new LeastInFlightPolicy<string>();
        }, configure: options => options.Pool = new EndpointPoolOptions { RequireActiveReadiness = true }));
        AssertSameDescriptors(before, services);
        Assert.Equal(0, originalFactoryCalls);
        Assert.Equal(0, alternateFactoryCalls);

        using ServiceProvider provider = services.BuildServiceProvider();
        var selector = provider.GetRequiredService<ILoadBalancer<string>>();
        var manager = provider.GetRequiredService<IEndpointPool<string>>();
        Assert.Same(selector, provider.GetRequiredService<ILoadBalancer<string>>());
        Assert.Same(manager, provider.GetRequiredService<EndpointPool<string>>());
        Assert.Equal(1, originalFactoryCalls);
        Assert.Equal(0, alternateFactoryCalls);
        using var lease = Acquire(selector);
        Assert.Equal("first", lease.Endpoint);
        Assert.Equal(1, Assert.Single(manager.Endpoints).InFlight);
    }

    [Fact]
    public void ExternalUnkeyedClosedRegistrationFailsBeforeMutatingOrInvokingFactories() {
        int factoryCalls = 0;
        ServiceCollection services = new();
        var builder = DependencyInjectionTests.CaptureBuilder(services);
        services.AddSingleton<ILoadBalancer<string>>(_ => {
            factoryCalls++;
            return new LoadBalancer<string>([], new RoundRobinPolicy<string>());
        });
        var before = services.ToArray();
        var failure = Assert.Throws<InvalidOperationException>(() => builder.AddPool<string>(
            [new(Endpoint, "first")], _ => {
                factoryCalls++;
                return new LeastInFlightPolicy<string>();
            }));
        Assert.Contains("Partial or conflicting unkeyed registration", failure.Message);
        Assert.Contains(nameof(IEndpointPool<string>), failure.Message);
        AssertSameDescriptors(before, services);
        Assert.Equal(0, factoryCalls);
    }

    [Theory]
    [InlineData("missing-alias")]
    [InlineData("missing-diagnostics")]
    [InlineData("missing-marker")]
    [InlineData("marker-only")]
    [InlineData("duplicated-marker")]
    [InlineData("duplicated-alias")]
    [InlineData("foreign-alias")]
    public void DamagedOrMixedPoolRegistrationFailsAtomically(string alteration) {
        int factoryCalls = 0;
        IServiceCollection services = new ServiceCollection();
        var builder = DependencyInjectionTests.CaptureBuilder(services);
        builder.AddPool<string>([new(Endpoint, "first")], _ => {
            factoryCalls++;
            return new RoundRobinPolicy<string>();
        });
        var management = Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IEndpointPool<string>));
        var selection = Assert.Single(services, descriptor => descriptor.ServiceType == typeof(ILoadBalancer<string>));
        var diagnostics = Assert.Single(services, descriptor => descriptor.ServiceType == typeof(ILoadBalancerDiagnostics<string>));
        var marker = Assert.Single(services, static descriptor => descriptor.ImplementationInstance is not null);

        switch(alteration) {
            case "missing-alias":
                Assert.True(services.Remove(management));
                break;
            case "missing-diagnostics":
                Assert.True(services.Remove(diagnostics));
                break;
            case "missing-marker":
                Assert.True(services.Remove(marker));
                break;
            case "marker-only":
                services.Clear();
                services.Add(marker);
                break;
            case "duplicated-marker":
                services.Add(marker);
                break;
            case "duplicated-alias":
                services.Add(selection);
                break;
            case "foreign-alias":
                Assert.True(services.Remove(management));
                services.AddSingleton<IEndpointPool<string>>(_ => {
                    factoryCalls++;
                    return new EndpointPool<string>([]);
                });
                break;
        }
        var before = services.ToArray();

        var failure = Assert.Throws<InvalidOperationException>(() => builder.AddPool<string>(
            [new(Endpoint, "second")], _ => {
                factoryCalls++;
                return new LeastInFlightPolicy<string>();
            }));
        Assert.Contains("Partial or conflicting unkeyed registration", failure.Message);
        AssertSameDescriptors(before, services);
        Assert.Equal(0, factoryCalls);
    }

    [Fact]
    public void UnrelatedClosedKeyedAndOpenGenericRegistrationsDoNotShadowTheClosedPool() {
        IServiceCollection services = new ServiceCollection();
        var builder = DependencyInjectionTests.CaptureBuilder(services);
        services.AddSingleton(typeof(ILoadBalancer<>), typeof(OpenGenericSelector<>));
        services.AddKeyedSingleton<ILoadBalancer<string>, OpenGenericSelector<string>>("keyed");
        builder.AddPool<string>([new(Endpoint, "string")], _ => new RoundRobinPolicy<string>());
        builder.AddPool<int>([new(Endpoint, 17)], _ => new RoundRobinPolicy<int>());
        var before = services.ToArray();
        Assert.Same(builder, builder.AddPool<string>(
            [new(Endpoint, "ignored")], _ => throw new InvalidOperationException("The repeated factory should not run.")));
        AssertSameDescriptors(before, services);

        using ServiceProvider provider = services.BuildServiceProvider();
        using var selectedString = Acquire(provider.GetRequiredService<ILoadBalancer<string>>());
        Assert.Equal("string", selectedString.Endpoint);
        Assert.IsType<OpenGenericSelector<string>>(provider.GetRequiredKeyedService<ILoadBalancer<string>>("keyed"));
        Assert.IsType<OpenGenericSelector<Uri>>(provider.GetRequiredService<ILoadBalancer<Uri>>());
        Assert.True(provider.GetRequiredService<ILoadBalancer<int>>().TryAcquire(default, out var selectedInt));
        using(selectedInt)
            Assert.Equal(17, selectedInt.Endpoint);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IncompleteExecutorRegistrationCannotBeReused(bool removeMarker) {
        int executorFactoryCalls = 0;
        IServiceCollection services = new ServiceCollection();
        var builder = DependencyInjectionTests.CaptureBuilder(services);
        builder.AddCoalescingExecutor<int, string, string>(
            (_, _, _) => { executorFactoryCalls++; return ValueTask.FromResult("first"); }, 1, TimeSpan.FromSeconds(1));
        var removed = Assert.Single(services, descriptor =>
            (descriptor.ServiceType != typeof(ICoalescingExecutor<int, string>)) == removeMarker);
        Assert.True(services.Remove(removed));
        var before = services.ToArray();
        var failure = Assert.Throws<InvalidOperationException>(() => builder.AddCoalescingExecutor<int, string, string>(
            (_, _, _) => { executorFactoryCalls++; return ValueTask.FromResult("second"); }, 1, TimeSpan.FromSeconds(1)));
        Assert.Contains("Partial or conflicting unkeyed registration", failure.Message);
        AssertSameDescriptors(before, services);
        Assert.Equal(0, executorFactoryCalls);
    }

    [Fact]
    public void ReadinessConfigurationDoesNotStartWorkOrResolveAnExecutor() {
        ServiceCollection services = new();
        var builder = DependencyInjectionTests.CaptureBuilder(services);
        builder.AddPool<string>([new(Endpoint, "first")], _ => new RoundRobinPolicy<string>(),
            configure: options => options.Pool = new EndpointPoolOptions { RequireActiveReadiness = true });

        using ServiceProvider provider = services.BuildServiceProvider();
        Assert.False(provider.GetRequiredService<ILoadBalancer<string>>().TryAcquire(default, out _));
        Assert.Null(provider.GetService<ICoalescingExecutor<int, int>>());
    }

    [Fact]
    public async Task ContainerOwnsExactlyOneExecutorAndAsyncDisposalWaitsForTheLease() {
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource canceled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        ServiceCollection services = new();
        var builder = DependencyInjectionTests.CaptureBuilder(services);
        builder.AddPool<string>([new(Endpoint, "owned")], _ => new RoundRobinPolicy<string>());
        builder.AddCoalescingExecutor<int, string, string>(async (endpoint, key, token) => {
            Interlocked.Increment(ref calls);
            using var registration = token.Register(() => canceled.TrySetResult());
            await release.Task;
            return $"{endpoint}:{key}";
        }, 1, TimeSpan.FromMinutes(1));
        var before = services.ToArray();
        Assert.Same(builder, builder.AddCoalescingExecutor<int, string, string>(
            (_, _, _) => throw new InvalidOperationException("The repeated operation should not run."), 99, TimeSpan.FromSeconds(1)));
        AssertSameDescriptors(before, services);
        Assert.Throws<InvalidOperationException>(() =>
            builder.AddCoalescingExecutor<int, Uri, string>((_, _, _) => ValueTask.FromResult("other"), 1, TimeSpan.FromSeconds(1)));
        AssertSameDescriptors(before, services);

        ServiceProvider provider = services.BuildServiceProvider();
        Task? disposal = null;
        try {
            IEndpointPool<string> pool = provider.GetRequiredService<IEndpointPool<string>>();
            ICoalescingExecutor<int, string> executor = provider.GetRequiredService<ICoalescingExecutor<int, string>>();
            Assert.Same(executor, provider.GetRequiredService<ICoalescingExecutor<int, string>>());
            Assert.Equal(0, calls);

            Task<CoalescingResult<string>> first = executor.ExecuteAsync(4, Cancellation);
            Task<CoalescingResult<string>> second = executor.ExecuteAsync(4, Cancellation);
            Assert.Equal(1, calls);
            Assert.Equal(CoalescingStatus.CapacityReached, (await executor.ExecuteAsync(5, Cancellation)).Status);
            Assert.Equal(1, Assert.Single(pool.Endpoints).InFlight);
            disposal = provider.DisposeAsync().AsTask();
            await canceled.Task.WaitAsync(Cancellation);
            Assert.False(disposal.IsCompleted);
            Assert.Equal(1, Assert.Single(pool.Endpoints).InFlight);
            release.TrySetResult();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(Cancellation));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second.WaitAsync(Cancellation));
            await disposal.WaitAsync(Cancellation);
            Assert.Equal(0, Assert.Single(pool.Endpoints).InFlight);
        } finally {
            release.TrySetResult();
            await (disposal ?? provider.DisposeAsync().AsTask()).WaitAsync(Cancellation);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecutorUsesTheFirstExplicitWorkKeyContextFactory(bool keyed) {
        const string serviceKey = "orders";
        IServiceCollection services = new ServiceCollection();
        int contextCalls = 0;
        EndpointDefinition<string>[] endpoints = [new(Endpoint, "worker")];
        LoadBalancerOptions<string> options = new() {
            Filter = static (IEndpointState<string> _, in LoadBalancingContext context) =>
                context.SessionKey == "work:42"
        };
        Func<string, int, CancellationToken, ValueTask<string>> operation =
            static (endpoint, key, _) => ValueTask.FromResult($"{endpoint}:{key}");

        services.AddLoadBalancing(builder => {
            if(keyed) {
                builder.AddKeyedPool(serviceKey, endpoints, _ => new RoundRobinPolicy<string>(), configure: settings => settings.Selector = options);
                builder.AddKeyedCoalescingExecutor(serviceKey, operation, 1, TimeSpan.FromMinutes(1), FromWorkKey);
                builder.AddKeyedCoalescingExecutor(serviceKey, operation, 1, TimeSpan.FromMinutes(1),
                    _ => throw new InvalidOperationException("The repeated factory should not run."));
            } else {
                builder.AddPool(endpoints, _ => new RoundRobinPolicy<string>(), configure: settings => settings.Selector = options);
                builder.AddCoalescingExecutor(operation, 1, TimeSpan.FromMinutes(1), FromWorkKey);
                builder.AddCoalescingExecutor(operation, 1, TimeSpan.FromMinutes(1),
                    _ => throw new InvalidOperationException("The repeated factory should not run."));
            }
        });
        await using ServiceProvider provider = services.BuildServiceProvider();
        var executor = keyed
            ? provider.GetRequiredKeyedService<ICoalescingExecutor<int, string>>(serviceKey)
            : provider.GetRequiredService<ICoalescingExecutor<int, string>>();

        Assert.Equal(0, contextCalls);
        Assert.Equal(CoalescingStatus.NoEligibleEndpoint, (await executor.ExecuteAsync(41, Cancellation)).Status);
        Assert.Equal("worker:42", (await executor.ExecuteAsync(42, Cancellation)).Value);
        Assert.Equal(2, contextCalls);

        LoadBalancingContext FromWorkKey(int key) {
            contextCalls++;
            return new() { SessionKey = $"work:{key}" };
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PoolConfigurationRunsOnceAndRetainingItsWrapperCannotChangeProviderSettings(bool keyed) {
        const string key = "settings";
        IServiceCollection services = new ServiceCollection();
        var builder = CaptureBuilder(services);
        EndpointDefinition<string>[] definitions = [new(Endpoint, "configured")];
        Func<IServiceProvider, ILoadBalancingPolicy<string>> policy = _ => new RoundRobinPolicy<string>();
        LoadBalancingRegistrationOptions<string>? retained = null;
        int calls = 0;
        Action<LoadBalancingRegistrationOptions<string>> configure = options => {
            calls++;
            Assert.NotNull(options.Pool);
            Assert.NotNull(options.Selector);
            options.Pool = new() { TrackLatency = true };
            options.Selector = new() {
                Filter = static (IEndpointState<string> _, in LoadBalancingContext context) => context.SessionKey == "allow"
            };
            retained = options;
        };
        if(keyed)
            builder.AddKeyedPool(key, definitions, policy, configure);
        else
            builder.AddPool(definitions, policy, configure);

        var before = services.ToArray();
        Action<LoadBalancingRegistrationOptions<string>> ignored = _ => throw new InvalidOperationException("Must not reconfigure.");
        if(keyed)
            Assert.Same(builder, builder.AddKeyedPool(key, definitions, policy, ignored));
        else
            Assert.Same(builder, builder.AddPool(definitions, policy, ignored));
        AssertSameDescriptors(before, services);
        Assert.Equal(1, calls);

        Assert.NotNull(retained);
        retained.Pool = new() { RequireActiveReadiness = true };
        retained.Selector = new();

        using ServiceProvider provider = services.BuildServiceProvider();
        var selector = keyed
            ? provider.GetRequiredKeyedService<ILoadBalancer<string>>(key)
            : provider.GetRequiredService<ILoadBalancer<string>>();
        Assert.False(selector.TryAcquire(default, out _));
        Assert.True(selector.TryAcquire(new() { SessionKey = "allow" }, out var lease));
        using(lease) {
            Assert.Equal("configured", lease.Endpoint);
            Assert.True(Assert.IsAssignableFrom<IEndpointObservation>(lease).TryRecord(EndpointObservation.Responded));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ThrowingConfigurationAddsNothingAndCompetingRegistrationDoesNotConfigure(bool keyed) {
        const string key = "conflict";
        var services = new ServiceCollection();
        var builder = CaptureBuilder(services);
        EndpointDefinition<string>[] definitions = [new(Endpoint, "configured")];
        Func<IServiceProvider, ILoadBalancingPolicy<string>> policy = _ => throw new InvalidOperationException("Must not activate.");
        services.AddSingleton(new object());
        var before = services.ToArray();
        var failure = new InvalidOperationException("Configuration failed.");
        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => Register(_ => throw failure)));
        AssertSameDescriptors(before, services);

        if(keyed)
            services.AddKeyedSingleton<ILoadBalancer<string>>(key, (_, _) => throw failure);
        else
            services.AddSingleton<ILoadBalancer<string>>(_ => throw failure);
        before = services.ToArray();

        int calls = 0;
        Assert.Throws<InvalidOperationException>(() => Register(_ => calls++));
        Assert.Equal(0, calls);
        AssertSameDescriptors(before, services);

        void Register(Action<LoadBalancingRegistrationOptions<string>> configure) {
            if(keyed)
                builder.AddKeyedPool(key, definitions, policy, configure);
            else
                builder.AddPool(definitions, policy, configure);
        }
    }

    [Fact]
    public void ConfiguredOverloadRejectsInvalidKeysBeforeCallback() {
        IServiceCollection services = new ServiceCollection();
        var builder = CaptureBuilder(services);
        int calls = 0;
        string? missingKey = null;

        Assert.Equal("serviceKey", Assert.ThrowsAny<ArgumentNullException>(() => Register(missingKey!)).ParamName);
        Assert.Equal("serviceKey", Assert.Throws<ArgumentException>(() => Register(KeyedService.AnyKey)).ParamName);
        Assert.Equal(0, calls);
        Assert.Empty(services);

        void Register(object key) => builder.AddKeyedPool<string>(key, [new(Endpoint, "configured")],
            _ => new RoundRobinPolicy<string>(), _ => calls++);
    }

    [Fact]
    public void NestedCompleteRegistrationIsNotDuplicatedByOuterConfiguration() {
        IServiceCollection services = new ServiceCollection();
        var builder = CaptureBuilder(services);
        builder.AddPool<string>([new(Endpoint, "outer")], _ => new RoundRobinPolicy<string>(), _ =>
            builder.AddPool<string>([new(Endpoint, "inner")], _ => new RoundRobinPolicy<string>()));

        using var provider = services.BuildServiceProvider();
        var selector = Assert.Single(provider.GetServices<ILoadBalancer<string>>());
        using var lease = Acquire(selector);
        Assert.Equal("inner", lease.Endpoint);
    }

    private static void AssertSameDescriptors(ServiceDescriptor[] expected, IServiceCollection actual) {
        Assert.Equal(expected.Length, actual.Count);
        for(int i = 0; i < expected.Length; i++)
            Assert.Same(expected[i], actual[i]);
    }

    private sealed class OpenGenericSelector<T> : ILoadBalancer<T> {
        public OpenGenericSelector() { }
        public string PolicyName => "open-fallback";

        public bool TryAcquire(in LoadBalancingContext context, [NotNullWhen(true)] out ILoadBalancerLease<T>? lease) {
            lease = null;
            return false;
        }

        public bool TryAcquireExcluding(in LoadBalancingContext context, IReadOnlySet<EndpointId> excluded, [NotNullWhen(true)] out ILoadBalancerLease<T>? lease) {
            lease = null;
            return false;
        }
    }

    private static ILoadBalancerLease<string> Acquire(ILoadBalancer<string> selector) {
        Assert.True(selector.TryAcquire(default, out var lease));
        return lease;
    }
}
