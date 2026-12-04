using Wiaoj.Preconditions;
using Wiaoj.WellKnown;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Microsoft.Extensions.DependencyInjection;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>Opts in to server metadata registration on the shared WellKnown builder.</summary>
public static class WellKnownServerBuilderExtensions {
    /// <summary>Registers an authorization server whose default options are supplied separately.</summary>
    public static IWellKnownBuilder AddOAuthAuthorizationServer(this IWellKnownBuilder builder) {
        Preca.ThrowIfNull(builder);
        builder.Services.AddOAuthAuthorizationServer();
        return builder;
    }

    /// <summary>Registers and configures the default authorization server.</summary>
    public static IWellKnownBuilder AddOAuthAuthorizationServer(
        this IWellKnownBuilder builder, Action<OAuthAuthorizationServerOptions> configure) {
        Preca.ThrowIfNull(builder);
        builder.Services.AddOAuthAuthorizationServer(configure);
        return builder;
    }

    /// <summary>Registers and configures an authorization server under the supplied name.</summary>
    public static IWellKnownBuilder AddOAuthAuthorizationServer(
        this IWellKnownBuilder builder, string name, Action<OAuthAuthorizationServerOptions> configure) {
        Preca.ThrowIfNull(builder);
        builder.Services.AddOAuthAuthorizationServer(name, configure);
        return builder;
    }

    /// <summary>Registers security.txt, with options supplied separately.</summary>
    public static IWellKnownBuilder AddSecurityTxt(this IWellKnownBuilder builder) {
        Preca.ThrowIfNull(builder);
        builder.Services.AddSecurityTxt();
        return builder;
    }

    /// <summary>Registers and configures security.txt.</summary>
    public static IWellKnownBuilder AddSecurityTxt(this IWellKnownBuilder builder, Action<SecurityTxtOptions> configure) {
        Preca.ThrowIfNull(builder);
        builder.Services.AddSecurityTxt(configure);
        return builder;
    }

    /// <summary>Adds advertised metadata scopes to the default resource. Does not enforce authorization.</summary>
    public static IWellKnownBuilder AddProtectedResourceScopes(this IWellKnownBuilder builder, params IEnumerable<string> scopes) {
        Preca.ThrowIfNull(builder);
        builder.Services.AddProtectedResourceScopes(scopes);
        return builder;
    }

    /// <summary>Adds advertised metadata scopes to a named resource. Pass the named resource's scopes as a collection.</summary>
    public static IWellKnownBuilder AddProtectedResourceScopes(
        this IWellKnownBuilder builder, string name, IEnumerable<string> scopes) {
        Preca.ThrowIfNull(builder);
        builder.Services.AddProtectedResourceScopes(name, scopes);
        return builder;
    }
}
