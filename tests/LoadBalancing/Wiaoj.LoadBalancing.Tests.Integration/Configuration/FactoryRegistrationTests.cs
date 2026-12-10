using Microsoft.Extensions.DependencyInjection;
using Wiaoj.LoadBalancing.Policies;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.Integration.Configuration;

[Trait("Category", "Configuration")]
public sealed class FactoryRegistrationTests {
    private const string ServiceKey = "orders";
    private static readonly EndpointId Endpoint = EndpointId.From("factory");
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DefinitionsAreDeferredAndSnapshottedOnceFromEachRootProvider(bool keyed) {
        ServiceCollection services = new();
        services.AddSingleton<DefinitionsSource>();
        var builder = DependencyInjectionTests.CaptureBuilder(services);
        List<IServiceProvider> roots = [];
        Func<IServiceProvider, IEnumerable<EndpointDefinition<string>>> definitions = provider => {
            roots.Add(provider);
            return provider.GetRequiredService<DefinitionsSource>().Enumerate();
        };
        RegisterPool(builder, keyed, definitions);
        var descriptors = services.ToArray();
        // A complete repeat must skip even invalid replacement factories and configuration.
        if(keyed)
            builder.AddKeyedPool<string>(ServiceKey, (Func<IServiceProvider, IEnumerable<EndpointDefinition<string>>>)null!, null!,
                _ => throw new InvalidOperationException("Repeated configuration ran."));
        else
            builder.AddPool<string>((Func<IServiceProvider, IEnumerable<EndpointDefinition<string>>>)null!, null!,
                _ => throw new InvalidOperationException("Repeated configuration ran."));
        Assert.Equal(descriptors, services.ToArray());
        Assert.Empty(roots);

        using ServiceProvider first = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        using ServiceProvider second = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        Assert.Empty(roots);
        var firstSource = first.GetRequiredService<DefinitionsSource>();
        firstSource.Values[0] = new(Endpoint, "at-first-activation");
        using var scope = first.CreateScope();
        var pool = Resolve<IEndpointPool<string>>(scope.ServiceProvider, keyed);
        Assert.Same(first.GetRequiredService<IServiceProvider>(), Assert.Single(roots));
        Assert.NotSame(scope.ServiceProvider, roots[0]);
        Assert.Equal(1, firstSource.Enumerations);
        firstSource.Values.Clear();
        Assert.Same(pool, Resolve<EndpointPool<string>>(first, keyed));
        Assert.Same(pool, Resolve<IEndpointPool<string>>(first, keyed));
        using(var lease = Acquire(Resolve<ILoadBalancer<string>>(scope.ServiceProvider, keyed)))
            Assert.Equal("at-first-activation", lease.Endpoint);
        Assert.Equal(1, firstSource.Enumerations);

        var secondSource = second.GetRequiredService<DefinitionsSource>();
        secondSource.Values[0] = new(Endpoint, "at-second-activation");
        var other = Resolve<IEndpointPool<string>>(second, keyed);
        Assert.NotSame(pool, other);
        Assert.Equal(2, roots.Count);
        Assert.Same(second.GetRequiredService<IServiceProvider>(), roots[1]);
        Assert.Equal(1, secondSource.Enumerations);
        using var secondLease = Acquire(Resolve<ILoadBalancer<string>>(second, keyed));
        Assert.Equal("at-second-activation", secondLease.Endpoint);
        Assert.Equal("at-first-activation", Assert.Single(pool.Endpoints).Endpoint);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OperationFactoryRunsOncePerProviderAndUsesTheWorkKeyContext(bool keyed) {
        ServiceCollection services = new();
        services.AddSingleton<DefinitionsSource>();
        var builder = DependencyInjectionTests.CaptureBuilder(services);
        RegisterPool(builder, keyed, _ => [new(Endpoint, "selected")], settings => settings.Selector = new() {
            Filter = static (IEndpointState<string> _, in LoadBalancingContext context) => context.SessionKey == "work:42"
        });
        List<IServiceProvider> roots = [];
        int contexts = 0;
        // A typed factory also supports generic inference at the registration call.
        Func<IServiceProvider, Func<ILoadBalancerLease<string>, int, CancellationToken, ValueTask<string>>> factory = provider => {
            roots.Add(provider);
            var dependency = provider.GetRequiredService<DefinitionsSource>();
            return (lease, key, _) => ValueTask.FromResult($"{lease.Endpoint}:{key}:{dependency.Values.Count}");
        };
        RegisterExecutor(builder, keyed, factory, key => {
            contexts++;
            return new() { SessionKey = $"work:{key}" };
        });
        var descriptors = services.ToArray();
        RegisterExecutor(builder, keyed, null!, _ => throw new InvalidOperationException("Repeated context ran."));
        Assert.Equal(descriptors, services.ToArray());
        Assert.Empty(roots);

        await using ServiceProvider first = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        await using ServiceProvider second = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        Assert.Empty(roots);
        using var scope = first.CreateScope();
        var executor = Resolve<ICoalescingExecutor<int, string>>(scope.ServiceProvider, keyed);
        Assert.Same(executor, Resolve<ICoalescingExecutor<int, string>>(first, keyed));
        Assert.Same(first.GetRequiredService<IServiceProvider>(), Assert.Single(roots));
        Assert.NotSame(scope.ServiceProvider, roots[0]);
        Assert.Equal(0, contexts);
        Assert.Equal(CoalescingStatus.NoEligibleEndpoint, (await executor.ExecuteAsync(41, Cancellation)).Status);
        Assert.Equal("selected:42:1", (await executor.ExecuteAsync(42, Cancellation)).Value);
        Assert.Equal(2, contexts);
        Assert.Single(roots);
        var other = Resolve<ICoalescingExecutor<int, string>>(second, keyed);
        Assert.NotSame(executor, other);
        Assert.Equal(2, roots.Count);
        Assert.Same(second.GetRequiredService<IServiceProvider>(), roots[1]);
        Assert.Equal("selected:42:1", (await other.ExecuteAsync(42, Cancellation)).Value);
        Assert.Equal(3, contexts);
    }

    [Fact]
    public async Task KeyedFactoriesKeepPoolsAndExecutorsIsolatedFromOtherKeysAndLegacyCallbacks() {
        ServiceCollection services = new();
        int orders = 0, payments = 0;
        services.AddLoadBalancing(builder => {
            builder.AddPool<string>(_ => [new(Endpoint, "unkeyed")], _ => new RoundRobinPolicy<string>());
            builder.AddKeyedPool<string>(ServiceKey, _ => { orders++; return [new(Endpoint, "orders")]; },
                _ => new RoundRobinPolicy<string>());
            builder.AddKeyedPool<string>("payments", _ => { payments++; return [new(Endpoint, "payments")]; },
                _ => new RoundRobinPolicy<string>());
            builder.AddKeyedCoalescingExecutor<int, string, string>(ServiceKey,
                _ => (lease, key, _) => ValueTask.FromResult($"{lease.Endpoint}:{key}"), 1, TimeSpan.FromMinutes(1));
            // Existing endpoint callback remains inferable and receives the endpoint value.
            Func<string, int, CancellationToken, ValueTask<string>> legacy =
                static (endpoint, key, _) => ValueTask.FromResult($"{endpoint}:{key}");
            builder.AddCoalescingExecutor(legacy, 1, TimeSpan.FromMinutes(1));
            builder.AddKeyedCoalescingExecutor("payments", legacy, 1, TimeSpan.FromMinutes(1));
        });
        Assert.Equal(0, orders);
        Assert.Equal(0, payments);
        await using var provider = services.BuildServiceProvider();
        var order = provider.GetRequiredKeyedService<ICoalescingExecutor<int, string>>(ServiceKey);
        Assert.Equal(1, orders);
        Assert.Equal(0, payments);
        Assert.Equal("orders:42", (await order.ExecuteAsync(42, Cancellation)).Value);
        var orderPool = provider.GetRequiredKeyedService<IEndpointPool<string>>(ServiceKey);
        Assert.True(orderPool.SetEnabled(Endpoint, false));
        Assert.Equal(CoalescingStatus.NoEligibleEndpoint, (await order.ExecuteAsync(42, Cancellation)).Status);
        var payment = provider.GetRequiredKeyedService<ICoalescingExecutor<int, string>>("payments");
        Assert.Equal("payments:42", (await payment.ExecuteAsync(42, Cancellation)).Value);
        Assert.Equal("unkeyed:42", (await provider.GetRequiredService<ICoalescingExecutor<int, string>>().ExecuteAsync(42, Cancellation)).Value);
        Assert.Equal(1, payments);
        Assert.NotSame(orderPool, provider.GetRequiredKeyedService<IEndpointPool<string>>("payments"));
    }

    [Theory]
    [InlineData("success")]
    [InlineData("exception")]
    [InlineData("deadline")]
    public async Task BorrowedLeaseIsHeldUntilOperationSettlesAndReleasedForEveryOutcome(string outcome) {
        var clock = new ManualClock();
        var entered = NewSignal();
        var release = NewSignal();
        var canceled = NewSignal();
        var expected = new InvalidOperationException("Backend operation failed.");
        ILoadBalancerLease<string>? borrowed = null;
        ServiceCollection services = new();
        services.AddSingleton<TimeProvider>(clock);
        services.AddLoadBalancing(builder => {
            builder.AddPool<string>(_ => [new(Endpoint, "worker")], _ => new RoundRobinPolicy<string>());
            builder.AddCoalescingExecutor<int, string, string>(_ => async (lease, _, token) => {
                borrowed = lease;
                Assert.Equal(1, lease.State.InFlight);
                using var registration = token.Register(() => canceled.TrySetResult());
                entered.TrySetResult();
                await release.Task;
                token.ThrowIfCancellationRequested();
                if(outcome == "exception")
                    throw expected;
                return lease.Endpoint;
            }, 1, TimeSpan.FromSeconds(1));
        });
        await using var provider = services.BuildServiceProvider();
        var executor = provider.GetRequiredService<ICoalescingExecutor<int, string>>();
        var pool = provider.GetRequiredService<IEndpointPool<string>>();
        var work = executor.ExecuteAsync(42, Cancellation);
        try {
            await entered.Task.WaitAsync(Cancellation);
            Assert.Same(Assert.Single(pool.Endpoints), borrowed!.State);
            Assert.Equal(1, borrowed.State.InFlight);
            if(outcome == "deadline") {
                clock.Fire();
                await canceled.Task.WaitAsync(Cancellation);
                Assert.False(work.IsCompleted);
                Assert.Equal(1, borrowed.State.InFlight);
            }
            release.TrySetResult();
            if(outcome == "deadline") {
                var timeout = await Assert.ThrowsAsync<TimeoutException>(() => work.WaitAsync(Cancellation));
                Assert.IsAssignableFrom<OperationCanceledException>(timeout.InnerException);
            } else if(outcome == "exception") {
                Assert.Same(expected, await Assert.ThrowsAsync<InvalidOperationException>(() => work.WaitAsync(Cancellation)));
            } else {
                Assert.Equal("worker", (await work.WaitAsync(Cancellation)).Value);
            }
            Assert.Equal(0, borrowed.State.InFlight);
            Assert.Equal(0, Assert.Single(pool.Endpoints).InFlight);
            Assert.Equal(1, clock.CreatedTimers);
        } finally {
            release.TrySetResult();
        }
    }

    [Fact]
    public async Task ProviderDisposalWaitsForFactoryOperationAndItsObservedBorrowedLease() {
        var clock = new ManualClock();
        var entered = NewSignal();
        var release = NewSignal();
        var canceled = NewSignal();
        ILoadBalancerLease<string>? borrowed = null;
        ServiceCollection services = new();
        services.AddSingleton<TimeProvider>(clock);
        services.AddLoadBalancing(builder => {
            builder.AddKeyedPool<string>(ServiceKey, _ => [new(Endpoint, "observed")], _ => new RoundRobinPolicy<string>(),
                settings => {
                    settings.Pool = new() { TrackLatency = true, TimeProvider = clock };
                    settings.Selector = new() { TimeProvider = clock };
                });
            builder.AddKeyedCoalescingExecutor<int, string, string>(ServiceKey, _ => async (lease, _, token) => {
                borrowed = lease;
                clock.Advance(TimeSpan.FromMilliseconds(5));
                Assert.True(lease.TryRecordObservation(EndpointObservation.Responded));
                Assert.False(lease.TryRecordObservation(EndpointObservation.BackendFailure));
                using var registration = token.Register(() => canceled.TrySetResult());
                entered.TrySetResult();
                await release.Task;
                return lease.Endpoint;
            }, 1, TimeSpan.FromSeconds(1));
        });
        ServiceProvider provider = services.BuildServiceProvider();
        Task? disposal = null;
        try {
            var executor = provider.GetRequiredKeyedService<ICoalescingExecutor<int, string>>(ServiceKey);
            var pool = provider.GetRequiredKeyedService<IEndpointPool<string>>(ServiceKey);
            var work = executor.ExecuteAsync(42, Cancellation);
            await entered.Task.WaitAsync(Cancellation);
            var state = Assert.Single(pool.Endpoints);
            Assert.Same(state, borrowed!.State);
            Assert.True(Assert.IsAssignableFrom<IEndpointLatencyState>(state).TryGetLatency(out var latency));
            Assert.Equal(TimeSpan.FromMilliseconds(5), latency);
            disposal = provider.DisposeAsync().AsTask();
            await canceled.Task.WaitAsync(Cancellation);
            Assert.False(disposal.IsCompleted);
            Assert.False(work.IsCompleted);
            Assert.Equal(1, state.InFlight);
            release.TrySetResult();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => work.WaitAsync(Cancellation));
            await disposal.WaitAsync(Cancellation);
            Assert.Equal(0, state.InFlight);
            Assert.False(borrowed.TryRecordObservation(EndpointObservation.Responded));
        } finally {
            release.TrySetResult();
            await (disposal ?? provider.DisposeAsync().AsTask()).WaitAsync(Cancellation);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task FactoryFailureIsDeferredToActivation(bool keyed, bool operation) {
        ServiceCollection services = new();
        var builder = DependencyInjectionTests.CaptureBuilder(services);
        int calls = 0;
        var expected = new InvalidOperationException("Factory failed.");
        if(operation) {
            RegisterPool(builder, keyed, _ => [new(Endpoint, "worker")]);
            RegisterExecutor(builder, keyed, _ => { calls++; throw expected; });
        } else {
            RegisterPool(builder, keyed, _ => { calls++; throw expected; });
        }
        Assert.Equal(0, calls);
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });
        Assert.Equal(0, calls);
        Assert.Same(expected, Assert.Throws<InvalidOperationException>(() => Activate()));
        Assert.Equal(1, calls);

        object Activate() => operation
            ? Resolve<ICoalescingExecutor<int, string>>(provider, keyed)
            : Resolve<IEndpointPool<string>>(provider, keyed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NullFactoryResultProducesAnActivationError(bool operation) {
        ServiceCollection services = new();
        var builder = DependencyInjectionTests.CaptureBuilder(services);
        if(operation) {
            RegisterPool(builder, false, _ => [new(Endpoint, "worker")]);
            RegisterExecutor(builder, false, _ => null!);
        } else {
            RegisterPool(builder, false, _ => null!);
        }
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });
        var error = Assert.Throws<InvalidOperationException>(() => {
            if(operation)
                provider.GetRequiredService<ICoalescingExecutor<int, string>>();
            else
                provider.GetRequiredService<IEndpointPool<string>>();
        });
        Assert.Equal(operation ? "The coalescing operation factory returned null." : "The endpoint definitions factory returned null.", error.Message);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void NullOperationGuardRetainsExactExceptionParameterAndPriority(bool keyed, bool factory) {
        ServiceCollection services = new();
        var builder = DependencyInjectionTests.CaptureBuilder(services);
        if(keyed) {
            Assert.Throws<InvalidOperationException>(Register);
            RegisterPool(builder, true, _ => []);
        }
        var before = services.ToArray();
        var error = Assert.Throws<ArgumentNullException>(Register);
        Assert.Equal(factory ? "operationFactory" : "operation", error.ParamName);
        Assert.Equal(before, services.ToArray());

        void Register() {
            if(factory) {
                if(keyed)
                    builder.AddKeyedCoalescingExecutor<int, string, string>(ServiceKey,
                        (Func<IServiceProvider, Func<ILoadBalancerLease<string>, int, CancellationToken, ValueTask<string>>>)null!,
                        0, TimeSpan.Zero, null!);
                else
                    builder.AddCoalescingExecutor<int, string, string>(
                        (Func<IServiceProvider, Func<ILoadBalancerLease<string>, int, CancellationToken, ValueTask<string>>>)null!,
                        0, TimeSpan.Zero, null!);
            } else {
                if(keyed)
                    builder.AddKeyedCoalescingExecutor<int, string, string>(ServiceKey,
                        (Func<string, int, CancellationToken, ValueTask<string>>)null!, 0, TimeSpan.Zero, null!);
                else
                    builder.AddCoalescingExecutor<int, string, string>(
                        (Func<string, int, CancellationToken, ValueTask<string>>)null!, 0, TimeSpan.Zero, null!);
            }
        }
    }

    private static void RegisterPool(ILoadBalancingBuilder builder, bool keyed,
        Func<IServiceProvider, IEnumerable<EndpointDefinition<string>>> definitions,
        Action<LoadBalancingRegistrationOptions<string>>? configure = null) {
        configure ??= static _ => { };
        if(keyed)
            builder.AddKeyedPool(ServiceKey, definitions, _ => new RoundRobinPolicy<string>(), configure);
        else
            builder.AddPool(definitions, _ => new RoundRobinPolicy<string>(), configure);
    }

    private static void RegisterExecutor(ILoadBalancingBuilder builder, bool keyed,
        Func<IServiceProvider, Func<ILoadBalancerLease<string>, int, CancellationToken, ValueTask<string>>> factory,
        Func<int, LoadBalancingContext>? context = null) {
        context ??= static _ => default;
        if(keyed)
            builder.AddKeyedCoalescingExecutor(ServiceKey, factory, 1, TimeSpan.FromMinutes(1), context);
        else
            builder.AddCoalescingExecutor(factory, 1, TimeSpan.FromMinutes(1), context);
    }

    private static T Resolve<T>(IServiceProvider provider, bool keyed) where T : notnull => keyed
        ? provider.GetRequiredKeyedService<T>(ServiceKey)
        : provider.GetRequiredService<T>();

    private static ILoadBalancerLease<string> Acquire(ILoadBalancer<string> selector) {
        Assert.True(selector.TryAcquire(default, out var lease));
        return lease;
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class DefinitionsSource {
        internal List<EndpointDefinition<string>> Values { get; } = [new(Endpoint, "initial")];
        internal int Enumerations { get; private set; }
        internal IEnumerable<EndpointDefinition<string>> Enumerate() {
            Enumerations++;
            foreach(var definition in Values)
                yield return definition;
        }
    }

    private sealed class ManualClock : TimeProvider {
        private OneShot? _timer;
        private long _timestamp;
        internal int CreatedTimers { get; private set; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref _timestamp);
        internal void Advance(TimeSpan elapsed) => Interlocked.Add(ref _timestamp, elapsed.Ticks);
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) {
            Assert.Equal(TimeSpan.FromSeconds(1), dueTime);
            Assert.Equal(Timeout.InfiniteTimeSpan, period);
            CreatedTimers++;
            return _timer = new OneShot(() => callback(state));
        }
        internal void Fire() => _timer!.Fire();

        private sealed class OneShot(Action action) : ITimer {
            private Action? _action = action;
            public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();
            public void Dispose() => Interlocked.Exchange(ref _action, null);
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
            internal void Fire() => Interlocked.Exchange(ref _action, null)?.Invoke();
        }
    }
}
