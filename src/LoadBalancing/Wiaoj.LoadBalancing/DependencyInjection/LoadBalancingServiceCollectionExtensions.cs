using Wiaoj.LoadBalancing;
using Wiaoj.LoadBalancing.DependencyInjection;
using Wiaoj.Preconditions;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Microsoft.Extensions.DependencyInjection;
#pragma warning restore IDE0130

/// <summary>Opt-in registrations for the in-process load balancing library.</summary>
public static class LoadBalancingServiceCollectionExtensions {
    /// <summary>Returns a builder for explicit load balancing registrations.</summary>
    /// <remarks>No selector or pool is registered until the builder is configured.</remarks>
    public static ILoadBalancingBuilder AddLoadBalancing(this IServiceCollection services) {
        Preca.ThrowIfNull(services);
        return new LoadBalancingBuilder(services);
    }

    /// <summary>Configures explicit load balancing registrations and returns the original service collection.</summary>
    public static IServiceCollection AddLoadBalancing(this IServiceCollection services, Action<ILoadBalancingBuilder> configure) {
        Preca.ThrowIfNull(services);
        Preca.ThrowIfNull(configure);
        configure(services.AddLoadBalancing());
        return services;
    }
}
