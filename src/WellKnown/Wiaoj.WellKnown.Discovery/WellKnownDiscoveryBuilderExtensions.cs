using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Preconditions;
using Wiaoj.WellKnown.Discovery;

namespace Wiaoj.WellKnown;

/// <summary>Adds OAuth discovery to the shared WellKnown builder.</summary>
public static class WellKnownDiscoveryBuilderExtensions {
    /// <summary>Registers discovery using its default options and HTTP handler.</summary>
    public static IWellKnownBuilder AddDiscovery(this IWellKnownBuilder builder) {
        Preca.ThrowIfNull(builder);
        OAuthDiscoveryRegistration.RegisterDiscovery(builder.Services);
        return builder;
    }

    /// <summary>Registers discovery and configures its options or HTTP client.</summary>
    public static IWellKnownBuilder AddDiscovery(this IWellKnownBuilder builder, Action<IWellKnownDiscoveryBuilder> configure) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNull(configure);
        configure(OAuthDiscoveryRegistration.RegisterDiscovery(builder.Services));
        return builder;
    }
}
