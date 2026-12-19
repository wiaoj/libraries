using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Wiaoj.Preconditions;

using Wiaoj.LoadBalancing.HealthChecks;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Wiaoj.LoadBalancing;
#pragma warning restore IDE0130

/// <summary>Explicit host-managed readiness for an existing load balancing pool.</summary>
public static class EndpointReadinessBuilderExtensions {
    /// <summary>Starts a monitor for the unkeyed pool when the host starts.</summary>
    /// <remarks>
    /// Register the pool first and enable RequireActiveReadiness. The factory runs once per provider
    /// and must not capture scoped services. DI owns services used by the cancellation-aware probe.
    /// Repeating a complete monitor registration keeps the first configuration.
    /// </remarks>
    public static ILoadBalancingBuilder AddEndpointReadinessMonitor<T>(this ILoadBalancingBuilder builder,
        Func<IServiceProvider, Func<T, CancellationToken, ValueTask<bool>>> createProbe,
        TimeSpan interval, TimeSpan timeout) =>
        AddGeneric(builder, null, createProbe, interval, timeout);

    /// <summary>Starts a monitor for the pool registered at this exact DI key.</summary>
    /// <remarks>The pool must already require active readiness. The factory must use singleton-safe services.</remarks>
    public static ILoadBalancingBuilder AddKeyedEndpointReadinessMonitor<T>(this ILoadBalancingBuilder builder,
        object serviceKey, Func<IServiceProvider, Func<T, CancellationToken, ValueTask<bool>>> createProbe,
        TimeSpan interval, TimeSpan timeout) {
        ValidateKey(serviceKey);
        return AddGeneric(builder, serviceKey, createProbe, interval, timeout);
    }

    /// <summary>Starts a fixed-path HTTP readiness monitor for the unkeyed URI pool.</summary>
    /// <remarks>The runner owns its HTTP probe until the monitor exits. Register the readiness-enabled pool first.</remarks>
    public static ILoadBalancingBuilder AddHttpEndpointReadinessMonitor(this ILoadBalancingBuilder builder,
        string path, TimeSpan interval, TimeSpan timeout) =>
        AddHttp(builder, null, path, interval, timeout);

    /// <summary>Starts a fixed-path HTTP readiness monitor for the URI pool at this exact DI key.</summary>
    /// <remarks>The runner owns its HTTP probe until the monitor exits. Register the readiness-enabled pool first.</remarks>
    public static ILoadBalancingBuilder AddKeyedHttpEndpointReadinessMonitor(this ILoadBalancingBuilder builder,
        object serviceKey, string path, TimeSpan interval, TimeSpan timeout) {
        ValidateKey(serviceKey);
        return AddHttp(builder, serviceKey, path, interval, timeout);
    }

    private static ILoadBalancingBuilder AddGeneric<T>(ILoadBalancingBuilder builder, object? key,
        Func<IServiceProvider, Func<T, CancellationToken, ValueTask<bool>>> createProbe,
        TimeSpan interval, TimeSpan timeout) {
        Preca.ThrowIfNull(createProbe, static () => new ArgumentNullException(nameof(createProbe)));
        return Register<T>(builder, key, interval, timeout, (provider, pool, logger) => {
            var probe = createProbe(provider);
            if(probe is null)
                throw new InvalidOperationException("The readiness probe factory returned null.");
            return new(pool, () => (probe, null), interval, timeout, logger);
        });
    }

    private static ILoadBalancingBuilder AddHttp(ILoadBalancingBuilder builder, object? key,
        string path, TimeSpan interval, TimeSpan timeout) {
        HttpEndpointReadinessProbe.ValidatePath(path);
        return Register<Uri>(builder, key, interval, timeout, (_, pool, logger) =>
            new(pool, () => {
                var probe = new HttpEndpointReadinessProbe(path);
                return (probe.CheckAsync, probe);
            }, interval, timeout, logger));
    }

    private static ILoadBalancingBuilder Register<T>(ILoadBalancingBuilder builder, object? key,
        TimeSpan interval, TimeSpan timeout,
        Func<IServiceProvider, EndpointPool<T>, ILogger, ReadinessHostedService<T>> createRunner) {
        Preca.ThrowIfNull(builder, static () => new ArgumentNullException(nameof(builder)));
        EndpointReadinessMonitor<T>.ValidatePeriod(interval, nameof(interval));
        EndpointReadinessMonitor<T>.ValidatePeriod(timeout, nameof(timeout));
        IServiceCollection services = builder.Services;
        var pools = services.Where(d => d.ServiceType == typeof(EndpointPool<T>) && MatchesKey(d, key)).ToArray();
        if(pools.Length != 1)
            throw new InvalidOperationException("A readiness monitor requires exactly one closed endpoint pool at the same DI key. Register the pool first.");

        var matching = services.Where(d => d.ServiceType == typeof(MonitorRegistration<T>) && MatchesKey(d, key)).ToArray();
        if(matching.Length != 0) {
            object? value = key is null ? matching[0].ImplementationInstance : matching[0].KeyedImplementationInstance;
            if(matching.Length == 1 && value is MonitorRegistration<T> registration &&
                ReferenceEquals(registration.Pool, pools[0]) && services.Any(d => ReferenceEquals(d, registration.Runner)))
                return builder;
            throw new InvalidOperationException("The readiness monitor has a partial or competing registration at this DI key.");
        }

        // Each pool needs its own entry in IEnumerable<IHostedService>, including multiple keys of T.
        // AddHostedService<T> would deduplicate those runners by implementation type.
        var runner = ServiceDescriptor.Singleton<IHostedService>(provider => {
            var pool = key is null ? provider.GetRequiredService<EndpointPool<T>>() :
                provider.GetRequiredKeyedService<EndpointPool<T>>(key);
            if(!pool.RequiresActiveReadiness)
                throw new InvalidOperationException("Enable EndpointPoolOptions.RequireActiveReadiness before registering a readiness monitor.");
            ILogger logger = CreateLogger<T>(provider.GetService<ILoggerFactory>());
            return createRunner(provider, pool, logger);
        });
        var marker = new MonitorRegistration<T>(pools[0], runner);
        services.Add(runner);
        services.Add(key is null ? ServiceDescriptor.Singleton(marker) : ServiceDescriptor.KeyedSingleton(key, marker));
        return builder;
    }

    private static ILogger CreateLogger<T>(ILoggerFactory? factory) {
        try {
            return factory?.CreateLogger<EndpointReadinessMonitor<T>>() ?? NullLogger<EndpointReadinessMonitor<T>>.Instance;
        } catch(Exception error) when(error is not (OutOfMemoryException or StackOverflowException or AccessViolationException)) {
            return NullLogger<EndpointReadinessMonitor<T>>.Instance;
        }
    }

    private static bool MatchesKey(ServiceDescriptor descriptor, object? key) =>
        key is null ? !descriptor.IsKeyedService :
            descriptor.IsKeyedService && !ReferenceEquals(descriptor.ServiceKey, KeyedService.AnyKey) && Equals(descriptor.ServiceKey, key);

    private static void ValidateKey(object serviceKey) {
        Preca.ThrowIfNull(serviceKey, static () => new ArgumentNullException(nameof(serviceKey)));
        Preca.ThrowIf(ReferenceEquals(serviceKey, KeyedService.AnyKey),
            static () => new ArgumentException("Use a specific DI service key, not KeyedService.AnyKey.", nameof(serviceKey)));
    }

    private sealed record MonitorRegistration<T>(ServiceDescriptor Pool, ServiceDescriptor Runner);
}

internal sealed class ReadinessHostedService<T>(EndpointPool<T> pool,
    Func<(Func<T, CancellationToken, ValueTask<bool>> Probe, IDisposable? Owned)> createProbe,
    TimeSpan interval, TimeSpan timeout, ILogger logger) : BackgroundService {
    protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
        var (probe, owned) = createProbe();
        using(owned) {
            var monitor = new EndpointReadinessMonitor<T>(pool, probe, interval, timeout, logger);
            await monitor.RunAsync(stoppingToken).ConfigureAwait(false);
        }
    }
}
