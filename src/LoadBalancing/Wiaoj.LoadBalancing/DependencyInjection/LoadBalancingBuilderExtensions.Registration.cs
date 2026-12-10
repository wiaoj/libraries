using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing;

public static partial class LoadBalancingBuilderExtensions {
    private static bool HasCompleteRegistration<TContract>(
        IServiceCollection services, object? serviceKey, Type endpointType, params Type[] aliases) {
        Type contractType = typeof(TContract);
        Type markerType = typeof(Registration<TContract>);
        // Only the exact closed service participates; open generics, wildcard
        // fallbacks, and other keys are separate from this registration.
        var matching = new List<ServiceDescriptor>();
        ServiceDescriptor? marker = null;
        foreach(var descriptor in services) {
            if(!MatchesKey(descriptor, serviceKey))
                continue;

            if(descriptor.ServiceType == markerType) {
                if(marker is not null)
                    throw ConflictingRegistration(contractType, serviceKey);
                marker = descriptor;
            } else if(descriptor.ServiceType == contractType || aliases.Contains(descriptor.ServiceType)) {
                matching.Add(descriptor);
            }
        }

        if(marker is null && matching.Count == 0)
            return false;

        object? instance = serviceKey is null ? marker?.ImplementationInstance : marker?.KeyedImplementationInstance;
        if(instance is not Registration<TContract> owned ||
            owned.EndpointType != endpointType ||
            matching.Count != owned.Descriptors.Length ||
            !owned.Descriptors.All(expected => matching.Any(actual => ReferenceEquals(actual, expected)))) {
            throw ConflictingRegistration(contractType, serviceKey);
        }

        return true;
    }

    private static void AddRegistration<TContract>(
        IServiceCollection services, object? serviceKey, Type endpointType, params ServiceDescriptor[] descriptors) {
        foreach(var descriptor in descriptors)
            services.Add(descriptor);

        var marker = new Registration<TContract>(endpointType, descriptors);
        services.Add(serviceKey is null ? ServiceDescriptor.Singleton(marker) : ServiceDescriptor.KeyedSingleton(serviceKey, marker));
    }

    private static ServiceDescriptor Singleton<TService>(object? serviceKey, Func<IServiceProvider, TService> factory)
        where TService : class =>
        serviceKey is null ? ServiceDescriptor.Singleton(factory) :
            ServiceDescriptor.KeyedSingleton<TService>(serviceKey, (provider, _) => factory(provider));

    private static TService GetRequired<TService>(IServiceProvider provider, object? serviceKey)
        where TService : notnull =>
        serviceKey is null ? provider.GetRequiredService<TService>() : provider.GetRequiredKeyedService<TService>(serviceKey);

    private static bool MatchesKey(ServiceDescriptor descriptor, object? serviceKey) =>
        serviceKey is null ? !descriptor.IsKeyedService :
            descriptor.IsKeyedService && !ReferenceEquals(descriptor.ServiceKey, KeyedService.AnyKey) &&
            Equals(descriptor.ServiceKey, serviceKey);

    private static void ValidateServiceKey(object serviceKey) {
        Preca.ThrowIfNull(serviceKey);
        Preca.ThrowIf(ReferenceEquals(serviceKey, KeyedService.AnyKey),
            static () => new ArgumentException("Use a specific DI service key, not KeyedService.AnyKey.", nameof(serviceKey)));
    }

    private static InvalidOperationException ConflictingRegistration(Type contractType, object? serviceKey) =>
        new($"Partial or conflicting {(serviceKey is null ? "unkeyed" : "keyed")} registration for '{contractType}'. Register this contract once through the package or remove the competing registrations.");

    private sealed record Registration<TContract>(Type EndpointType, ServiceDescriptor[] Descriptors);
}
