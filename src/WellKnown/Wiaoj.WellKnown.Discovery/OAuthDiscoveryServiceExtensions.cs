using Wiaoj.Preconditions;
using Wiaoj.WellKnown.Discovery;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Microsoft.Extensions.DependencyInjection;
#pragma warning restore IDE0130

/// <summary>
/// Registers <see cref="OAuthDiscoveryClient"/> as a typed HttpClient.
/// </summary>
public static class OAuthDiscoveryServiceExtensions {
    /// <summary>
    /// Registers <see cref="OAuthDiscoveryClient"/>, with a document cache shared by every instance the container creates.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">Configures the options; for example, the trusted authorization servers.</param>
    /// <returns>The HttpClient builder, to add handlers or configure the client further.</returns>
    /// <remarks>
    /// The primary handler does not follow redirects, so the client can refuse one to another origin before it is
    /// followed. Replacing the primary handler is explicit and should preserve disabled automatic redirects and
    /// zero response draining. The client still refuses outcomes reached through another origin, but that cannot
    /// undo a request already sent by an automatically redirecting handler.
    /// </remarks>
    /// <example>
    /// <code>
    /// services.AddOAuthDiscoveryClient(options =&gt; options.TrustedAuthorizationServers.Add("https://vaultex.example.com"));
    ///
    /// // later, with an injected OAuthDiscoveryClient:
    /// OAuthDiscoveryResult? discovery = await discovery.DiscoverAsync(unauthorizedResponse);
    /// string? tokenEndpoint = discovery?.AuthorizationServer.TokenEndpoint;
    /// </code>
    /// </example>
    public static IHttpClientBuilder AddOAuthDiscoveryClient(this IServiceCollection services, Action<OAuthDiscoveryOptions>? configure = null) {
        Preca.ThrowIfNull(services);

        IWellKnownDiscoveryBuilder discovery = OAuthDiscoveryRegistration.RegisterDiscovery(services);
        if(configure is not null) {
            discovery.Options.Configure(configure);
        }
        return discovery.HttpClient;
    }
}
