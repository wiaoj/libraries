using Wiaoj.Preconditions;
using Wiaoj.WellKnown;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Microsoft.Extensions.DependencyInjection;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>Creates the shared WellKnown composition builder.</summary>
public static class WellKnownBuilderServiceExtensions {
    /// <summary>Creates a builder without enabling discovery, server metadata, or a transport.</summary>
    /// <param name="services">The service collection to configure.</param>
    /// <returns>A builder over the supplied service collection.</returns>
    public static IWellKnownBuilder AddWellKnown(this IServiceCollection services) {
        Preca.ThrowIfNull(services);
        return new WellKnownBuilder(services);
    }

    /// <summary>Applies only the registrations explicitly selected in the composition callback.</summary>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="configure">The callback selecting the required WellKnown features.</param>
    /// <returns>The same service collection for chaining.</returns>
    public static IServiceCollection AddWellKnown(this IServiceCollection services, Action<IWellKnownBuilder> configure) {
        Preca.ThrowIfNull(services);
        Preca.ThrowIfNull(configure);
        configure(new WellKnownBuilder(services));
        return services;
    }

    private sealed class WellKnownBuilder(IServiceCollection services) : IWellKnownBuilder {
        public IServiceCollection Services { get; } = services;
    }
}
