using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Wiaoj.Preconditions;
using Wiaoj.WellKnown;
using Wiaoj.WellKnown.Discovery;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Microsoft.Extensions.DependencyInjection;
#pragma warning restore IDE0130 // Namespace does not match folder structure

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

        IWellKnownDiscoveryBuilder discovery = RegisterDiscovery(services);
        if(configure is not null) {
            discovery.Options.Configure(configure);
        }
        return discovery.HttpClient;
    }

    /// <summary>Registers discovery using its default options and HTTP handler.</summary>
    public static IWellKnownBuilder AddDiscovery(this IWellKnownBuilder builder) {
        Preca.ThrowIfNull(builder);
        RegisterDiscovery(builder.Services);
        return builder;
    }

    /// <summary>Registers discovery and configures its options or HTTP client.</summary>
    public static IWellKnownBuilder AddDiscovery(this IWellKnownBuilder builder, Action<IWellKnownDiscoveryBuilder> configure) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNull(configure);
        configure(RegisterDiscovery(builder.Services));
        return builder;
    }

    private static IWellKnownDiscoveryBuilder RegisterDiscovery(IServiceCollection services) {
        OptionsBuilder<OAuthDiscoveryOptions> options = services.AddOptions<OAuthDiscoveryOptions>();
        IHttpClientBuilder http = services.AddHttpClient(nameof(OAuthDiscoveryClient));
        if(!services.Any(static service => service.ServiceType == typeof(DiscoveryRegistration))) {
            services.AddSingleton(new DiscoveryRegistration());
            services.TryAddSingleton(provider => new DiscoveryDocumentCache(
                provider.GetRequiredService<IOptions<OAuthDiscoveryOptions>>().Value,
                provider.GetService<TimeProvider>() ?? TimeProvider.System));

            http.ConfigurePrimaryHttpMessageHandler(static () => new SocketsHttpHandler {
                AllowAutoRedirect = false,
                // An abandoned body must not keep doing background socket work after a refresh releases its slot.
                MaxResponseDrainSize = 0
            }).AddTypedClient(static (client, provider) =>
                new OAuthDiscoveryClient(client, provider.GetRequiredService<DiscoveryDocumentCache>()));
        }
        return new DiscoveryBuilder(options, http);
    }

    private sealed class DiscoveryRegistration;

    private sealed class DiscoveryBuilder(OptionsBuilder<OAuthDiscoveryOptions> options, IHttpClientBuilder httpClient)
        : IWellKnownDiscoveryBuilder {
        public OptionsBuilder<OAuthDiscoveryOptions> Options { get; } = options;
        public IHttpClientBuilder HttpClient { get; } = httpClient;
    }
}
