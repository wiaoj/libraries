using System.Collections.Concurrent;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Wiaoj.LoadBalancing.HealthChecks;
using Wiaoj.LoadBalancing.Policies;
using Wiaoj.LoadBalancing.Tests.Integration.Fixtures;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.Integration.Readiness;

public sealed class HostedReadinessTests {
    private static readonly EndpointId Backend = EndpointId.From("worker");
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);
    private static CancellationToken TestCancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task HostOwnsTheLoopAndDiOwnsTheGenericProbe() {
        var clock = new RoundClock();
        var builder = NewHost();
        builder.Services.AddSingleton<OwnedProbe>();
        int factories = 0;
        builder.Services.AddLoadBalancing(lb => {
            AddPool(lb, clock);
            lb.AddEndpointReadinessMonitor<string>(sp => {
                factories++;
                return sp.GetRequiredService<OwnedProbe>().CheckAsync;
            }, Interval, Timeout);
        });
        using var host = builder.Build();
        var probe = host.Services.GetRequiredService<OwnedProbe>();
        var selector = host.Services.GetRequiredService<ILoadBalancer<string>>();
        Assert.Equal(0, factories);
        Assert.False(probe.Started.Task.IsCompleted);
        Assert.False(selector.TryAcquire(default, out _));
        try {
            await host.StartAsync(TestCancellation);
            await probe.Started.Task.WaitAsync(TestCancellation);
            Assert.False(selector.TryAcquire(default, out _));
            probe.Reply.SetResult(true);
            await clock.RoundCompleted.Task.WaitAsync(TestCancellation);
            Assert.True(selector.TryAcquire(default, out var lease));
            using(lease)
                Assert.Equal(Backend, lease.EndpointId);
        } finally {
            await host.StopAsync(TestCancellation);
        }
        Assert.Equal(1, factories);
        Assert.False(selector.TryAcquire(default, out _));
        Assert.False(probe.Disposed);
        host.Dispose();
        Assert.True(probe.Disposed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HostedMonitorPreservesItsTypedLoggerCategoryAndSurvivesNonfatalFactoryFailure(bool throwOnCreate) {
        var clock = new RoundClock();
        var builder = NewHost();
        var factory = new ReadinessLoggerFactory(throwOnCreate ? new InvalidOperationException("Provider unavailable") : null);
        builder.Services.AddSingleton<ILoggerFactory>(factory);
        builder.Services.AddSingleton<OwnedProbe>();
        builder.Services.AddLoadBalancing(lb => {
            AddPool(lb, clock);
            lb.AddEndpointReadinessMonitor<string>(sp => sp.GetRequiredService<OwnedProbe>().CheckAsync, Interval, Timeout);
        });
        using var host = builder.Build();
        var probe = host.Services.GetRequiredService<OwnedProbe>();
        var selector = host.Services.GetRequiredService<ILoadBalancer<string>>();
        Assert.False(selector.TryAcquire(default, out _));
        try {
            await host.StartAsync(TestCancellation);
            await probe.Started.Task.WaitAsync(TestCancellation);
            Assert.False(selector.TryAcquire(default, out _));
            probe.Reply.SetResult(true);
            await clock.RoundCompleted.Task.WaitAsync(TestCancellation);
            Assert.True(selector.TryAcquire(default, out var lease));
            using(lease)
                Assert.Equal(Backend, lease.EndpointId);
            Assert.Equal(ReadinessLoggerFactory.Category, Assert.Single(factory.Categories,
                category => category.StartsWith("Wiaoj.LoadBalancing.HealthChecks.", StringComparison.Ordinal)));
        } finally {
            await host.StopAsync(TestCancellation);
        }
        Assert.False(selector.TryAcquire(default, out _));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task FatalReadinessLoggerFactoryFailureEscapesHostActivation(int failure) {
        Exception error = failure switch {
            0 => new OutOfMemoryException("Provider failure"),
            1 => new StackOverflowException("Provider failure"),
            _ => new AccessViolationException("Provider failure")
        };
        var builder = NewHost();
        var factory = new ReadinessLoggerFactory(error);
        builder.Services.AddSingleton<ILoggerFactory>(factory);
        int probes = 0;
        builder.Services.AddLoadBalancing(lb => {
            AddPool(lb, new RoundClock());
            lb.AddEndpointReadinessMonitor<string>(_ => (_, _) => {
                Interlocked.Increment(ref probes);
                return ValueTask.FromResult(true);
            }, Interval, Timeout);
        });
        using var host = builder.Build();
        Assert.Same(error, await Record.ExceptionAsync(() => host.StartAsync(TestCancellation)));
        Assert.Equal(0, probes);
        Assert.Equal(ReadinessLoggerFactory.Category, Assert.Single(factory.Categories,
            category => category.StartsWith("Wiaoj.LoadBalancing.HealthChecks.", StringComparison.Ordinal)));
        Assert.False(host.Services.GetRequiredService<ILoadBalancer<string>>().TryAcquire(default, out _));
    }

    [Fact]
    public async Task HostShutdownBudgetDoesNotDetachTheMonitorsProbe() {
        var builder = NewHost();
        var entered = Signal();
        var canceled = Signal();
        var release = Signal();
        builder.Services.AddLoadBalancing(lb => {
            AddPool(lb, new RoundClock());
            lb.AddEndpointReadinessMonitor<string>(_ => async (_, token) => {
                using var registration = token.Register(() => canceled.TrySetResult());
                entered.SetResult();
                await release.Task;
                return true;
            }, Interval, Timeout);
        });
        using var host = builder.Build();
        await host.StartAsync(TestCancellation);
        var runner = Assert.IsAssignableFrom<BackgroundService>(Assert.Single(host.Services.GetServices<IHostedService>()));
        try {
            await entered.Task.WaitAsync(TestCancellation);
            using CancellationTokenSource budget = CancellationTokenSource.CreateLinkedTokenSource(TestCancellation);
            Task stop = host.StopAsync(budget.Token);
            await canceled.Task.WaitAsync(TestCancellation);
            budget.Cancel();
            try { await stop; } catch(OperationCanceledException) { }
            Assert.False(runner.ExecuteTask!.IsCompleted);
        } finally {
            release.TrySetResult();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.ExecuteTask!.WaitAsync(TestCancellation));
        }
        Assert.False(host.Services.GetRequiredService<ILoadBalancer<string>>().TryAcquire(default, out _));
    }

    [Fact]
    public async Task KeyedAndUnkeyedPoolsEachRunOnceAndDuplicateRegistrationKeepsTheFirstProbe() {
        var builder = NewHost();
        RoundClock[] clocks = [new(), new(), new()];
        int calls = 0;
        builder.Services.AddLoadBalancing(lb => {
            AddPool(lb, clocks[0]);
            lb.AddEndpointReadinessMonitor<string>(_ => (_, _) => { Interlocked.Increment(ref calls); return ValueTask.FromResult(true); }, Interval, Timeout);
            lb.AddEndpointReadinessMonitor<string>(_ => (_, _) => throw new InvalidOperationException("Duplicate must not run"), Interval, Timeout);
            for(int i = 1; i < clocks.Length; i++) {
                string key = "pool-" + i;
                lb.AddKeyedPool<string>(key, [new(Backend, key)], _ => new RoundRobinPolicy<string>(),
                    options => options.Pool = new() { RequireActiveReadiness = true, TimeProvider = clocks[i] });
                lb.AddKeyedEndpointReadinessMonitor<string>(key, _ => (_, _) => { Interlocked.Increment(ref calls); return ValueTask.FromResult(true); }, Interval, Timeout);
            }
        });
        using var host = builder.Build();
        try {
            await host.StartAsync(TestCancellation);
            await Task.WhenAll(clocks.Select(c => c.RoundCompleted.Task)).WaitAsync(TestCancellation);
            Assert.Equal(3, calls);
            Assert.Equal(3, host.Services.GetServices<IHostedService>().Count());
            foreach(var selector in new[] { host.Services.GetRequiredService<ILoadBalancer<string>>(),
                host.Services.GetRequiredKeyedService<ILoadBalancer<string>>("pool-1"), host.Services.GetRequiredKeyedService<ILoadBalancer<string>>("pool-2") }) {
                Assert.True(selector.TryAcquire(default, out var lease));
                lease.Dispose();
            }
        } finally {
            await host.StopAsync(TestCancellation);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HttpConvenienceUsesTheConfiguredPoolAndOriginRootPath(bool keyed) {
        var requested = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var backend = await LoopbackBackend.StartAsync(context => {
            requested.TrySetResult(context.Request.Path);
            context.Response.StatusCode = StatusCodes.Status204NoContent;
            return Task.CompletedTask;
        });
        var clock = new RoundClock();
        var builder = NewHost();
        builder.Services.AddLoadBalancing(lb => {
            EndpointDefinition<Uri>[] definitions = [new(Backend, new Uri(backend.Address, "/application/"))];
            Action<LoadBalancingRegistrationOptions<Uri>> configure = options =>
                options.Pool = new() { RequireActiveReadiness = true, TimeProvider = clock };
            if(keyed) {
                lb.AddKeyedPool<Uri>("http", definitions, _ => new RoundRobinPolicy<Uri>(), configure);
                lb.AddKeyedHttpEndpointReadinessMonitor("http", "/health/ready", Interval, Timeout);
            } else {
                lb.AddPool<Uri>(definitions, _ => new RoundRobinPolicy<Uri>(), configure);
                lb.AddHttpEndpointReadinessMonitor("/health/ready", Interval, Timeout);
            }
        });
        using var host = builder.Build();
        var selector = keyed ? host.Services.GetRequiredKeyedService<ILoadBalancer<Uri>>("http") : host.Services.GetRequiredService<ILoadBalancer<Uri>>();
        Assert.False(requested.Task.IsCompleted);
        try {
            await host.StartAsync(TestCancellation);
            Assert.Equal("/health/ready", await requested.Task.WaitAsync(TestCancellation));
            await clock.RoundCompleted.Task.WaitAsync(TestCancellation);
            Assert.True(selector.TryAcquire(default, out var lease));
            lease.Dispose();
        } finally {
            await host.StopAsync(TestCancellation);
        }
        Assert.False(selector.TryAcquire(default, out _));
    }

    [Fact]
    public async Task DisabledReadinessFailsHostStartup() {
        var builder = NewHost();
        builder.Services.AddLoadBalancing(lb => {
            lb.AddPool<string>([new(Backend, "worker")], _ => new RoundRobinPolicy<string>());
            lb.AddEndpointReadinessMonitor<string>(_ => (_, _) => ValueTask.FromResult(true), Interval, Timeout);
        });
        using var host = builder.Build();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(TestCancellation));
        Assert.Contains("RequireActiveReadiness", error.Message);
    }

    [Fact]
    public void RegistrationRejectsMissingPoolsInvalidSettingsAndPartialRegistrationsWithoutMutation() {
        ServiceCollection services = new();
        services.AddLoadBalancing(lb => {
            Assert.Throws<InvalidOperationException>(() => lb.AddEndpointReadinessMonitor<string>(_ => (_, _) => ValueTask.FromResult(true), Interval, Timeout));
            Assert.Empty(services);
            AddPool(lb, new RoundClock());
            int before = services.Count;
            Assert.Throws<ArgumentOutOfRangeException>(() => lb.AddEndpointReadinessMonitor<string>(_ => (_, _) => ValueTask.FromResult(true), TimeSpan.Zero, Timeout));
            Assert.Throws<ArgumentException>(() => lb.AddHttpEndpointReadinessMonitor("ready", Interval, Timeout));
            Assert.Throws<ArgumentNullException>(() => lb.AddKeyedEndpointReadinessMonitor<string>(null!, _ => (_, _) => ValueTask.FromResult(true), Interval, Timeout));
            Assert.Throws<ArgumentException>(() => lb.AddKeyedEndpointReadinessMonitor<string>(KeyedService.AnyKey, _ => (_, _) => ValueTask.FromResult(true), Interval, Timeout));
            Assert.Throws<InvalidOperationException>(() => lb.AddKeyedEndpointReadinessMonitor<string>("missing", _ => (_, _) => ValueTask.FromResult(true), Interval, Timeout));
            Assert.Equal(before, services.Count);
            lb.AddEndpointReadinessMonitor<string>(_ => (_, _) => ValueTask.FromResult(true), Interval, Timeout);
            services.Remove(Assert.Single(services, d => d.ServiceType == typeof(IHostedService)));
            before = services.Count;
            Assert.Throws<InvalidOperationException>(() => lb.AddEndpointReadinessMonitor<string>(_ => (_, _) => ValueTask.FromResult(true), Interval, Timeout));
            Assert.Equal(before, services.Count);
        });
    }

    private static HostApplicationBuilder NewHost() {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        return builder;
    }

    private static void AddPool(ILoadBalancingBuilder lb, TimeProvider clock) =>
        lb.AddPool<string>([new(Backend, "worker")], _ => new RoundRobinPolicy<string>(),
            options => options.Pool = new() { RequireActiveReadiness = true, TimeProvider = clock });

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class RoundClock : TimeProvider {
        public TaskCompletionSource RoundCompleted { get; } = Signal();
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) {
            if(dueTime == Interval)
                RoundCompleted.TrySetResult();
            return base.CreateTimer(callback, state, dueTime, period);
        }
    }

    private sealed class ReadinessLoggerFactory(Exception? error) : ILoggerFactory {
        internal const string Category = "Wiaoj.LoadBalancing.HealthChecks.EndpointReadinessMonitor";
        public ConcurrentQueue<string> Categories { get; } = new();
        public ILogger CreateLogger(string categoryName) {
            Categories.Enqueue(categoryName);
            if(categoryName == Category && error is not null)
                throw error;
            return NullLogger.Instance;
        }
        public void AddProvider(ILoggerProvider provider) { }
        public void Dispose() { }
    }

    private sealed class OwnedProbe : IDisposable {
        public TaskCompletionSource Started { get; } = Signal();
        public TaskCompletionSource<bool> Reply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Disposed { get; private set; }
        public async ValueTask<bool> CheckAsync(string endpoint, CancellationToken cancellationToken) {
            Started.TrySetResult();
            return await Reply.Task.WaitAsync(cancellationToken);
        }
        public void Dispose() => Disposed = true;
    }
}
