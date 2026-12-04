using Wiaoj.Preconditions;
using Wiaoj.WellKnown;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Microsoft.Extensions.DependencyInjection;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>Opt-in protected-resource metadata registration for the shared WellKnown builder.</summary>
public static class WellKnownProtectedResourceBuilderExtensions {
    /// <summary>Registers a default protected resource whose options are configured separately.</summary>
    public static IWellKnownBuilder AddOAuthProtectedResource(this IWellKnownBuilder builder) {
        Preca.ThrowIfNull(builder);
        builder.Services.AddOAuthProtectedResource();
        return builder;
    }

    /// <summary>Registers and configures the application's default protected resource.</summary>
    public static IWellKnownBuilder AddOAuthProtectedResource(
        this IWellKnownBuilder builder, Action<OAuthProtectedResourceOptions> configure) {
        Preca.ThrowIfNull(builder);
        builder.Services.AddOAuthProtectedResource(configure);
        return builder;
    }

    /// <summary>Registers one of several protected resources, under the supplied name.</summary>
    public static IWellKnownBuilder AddOAuthProtectedResource(
        this IWellKnownBuilder builder, string name, Action<OAuthProtectedResourceOptions> configure) {
        Preca.ThrowIfNull(builder);
        builder.Services.AddOAuthProtectedResource(name, configure);
        return builder;
    }
}
