using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wiaoj.LoadBalancing.Internal;
using Wiaoj.Preconditions;

using Wiaoj.LoadBalancing.RateLimiting;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Wiaoj.LoadBalancing;
#pragma warning restore IDE0130

/// <summary>Opt-in dependency injection registrations for an endpoint-quota selector.</summary>
public static class EndpointRateLimitingBuilderExtensions {
    /// <summary>Registers a separate quota selector over the existing unkeyed load balancer.</summary>
    public static ILoadBalancingBuilder AddEndpointRateLimiting<T>(this ILoadBalancingBuilder builder,
        int capacity, TimeSpan refillWindow) =>
        Register<T>(builder, null, capacity, refillWindow);

    /// <summary>Registers a separate quota selector over the existing load balancer at this exact DI key.</summary>
    public static ILoadBalancingBuilder AddKeyedEndpointRateLimiting<T>(this ILoadBalancingBuilder builder,
        object serviceKey, int capacity, TimeSpan refillWindow) {
        Preca.ThrowIfNull(serviceKey);
        Preca.ThrowIf(ReferenceEquals(serviceKey, KeyedService.AnyKey),
            static () => new ArgumentException("Use a specific DI service key, not KeyedService.AnyKey.", nameof(serviceKey)));

        return Register<T>(builder, serviceKey, capacity, refillWindow);
    }

    private static ILoadBalancingBuilder Register<T>(ILoadBalancingBuilder builder, object? key,
        int capacity, TimeSpan refillWindow) {
        Preca.ThrowIfNull(builder);
        IServiceCollection services = builder.Services;
        var selectors = services.Where(d => d.ServiceType == typeof(ILoadBalancer<T>) && MatchesKey(d, key)).ToArray();
        if(selectors.Length != 1)
            throw new InvalidOperationException("An endpoint quota requires exactly one closed load balancer at the same DI key.");

        Type serviceType = typeof(IEndpointRateLimitedLoadBalancer<T>);
        Type markerType = typeof(QuotaRegistration<T>);
        var matching = services.Where(d => (d.ServiceType == serviceType || d.ServiceType == markerType) && MatchesKey(d, key)).ToArray();
        if(matching.Length != 0) {
            ServiceDescriptor? marker = matching.FirstOrDefault(d => d.ServiceType == markerType);
            object? value = key is null ? marker?.ImplementationInstance : marker?.KeyedImplementationInstance;
            if(matching.Length == 2 && value is QuotaRegistration<T> owned &&
                ReferenceEquals(owned.Selector, selectors[0]) && matching.Any(d => ReferenceEquals(d, owned.Quota)))
                return builder;

            throw new InvalidOperationException("The endpoint quota has a partial or competing registration at this DI key.");
        }

        EndpointRateLimitedLoadBalancer<T>.ValidateOptions(capacity, refillWindow);
        ServiceDescriptor quota = key is null
            ? ServiceDescriptor.Singleton<IEndpointRateLimitedLoadBalancer<T>>(Create)
            : ServiceDescriptor.KeyedSingleton<IEndpointRateLimitedLoadBalancer<T>>(key, (provider, _) => Create(provider));
        QuotaRegistration<T> registration = new(selectors[0], quota);
        services.Add(quota);
        services.Add(key is null ? ServiceDescriptor.Singleton(registration) : ServiceDescriptor.KeyedSingleton(key, registration));
        return builder;

        IEndpointRateLimitedLoadBalancer<T> Create(IServiceProvider provider) {
            var service = key is null ? provider.GetRequiredService<ILoadBalancer<T>>() :
                provider.GetRequiredKeyedService<ILoadBalancer<T>>(key);
            if(service is not LoadBalancer<T> selector)
                throw new InvalidOperationException("Endpoint quotas require the built-in LoadBalancer<T> selector.");
            return new EndpointRateLimitedLoadBalancer<T>(selector, capacity, refillWindow,
                provider.GetService<TimeProvider>() ?? TimeProvider.System,
                LoadBalancingInstrumentation.Logger(provider.GetService<ILoggerFactory>()));
        }
    }

    private static bool MatchesKey(ServiceDescriptor descriptor, object? key) =>
        key is null ? !descriptor.IsKeyedService :
            descriptor.IsKeyedService && !ReferenceEquals(descriptor.ServiceKey, KeyedService.AnyKey) &&
            Equals(descriptor.ServiceKey, key);

    private sealed record QuotaRegistration<T>(ServiceDescriptor Selector, ServiceDescriptor Quota);
}
