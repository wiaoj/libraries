using Wiaoj.LoadBalancing;
using Wiaoj.LoadBalancing.Internal;
using Wiaoj.Preconditions;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Opt-in registrations for the in-process load balancing library.</summary>
public static class LoadBalancingServiceCollectionExtensions {
    /// <summary>Configures explicit load balancing registrations and returns the original service collection.</summary>
    public static IServiceCollection AddLoadBalancing(this IServiceCollection services, Action<ILoadBalancingBuilder> configure) {
        Preca.ThrowIfNull(services);
        Preca.ThrowIfNull(configure);
        configure(new LoadBalancingBuilder(services));
        return services;
    }
}
