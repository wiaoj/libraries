using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Wiaoj.WellKnown.Discovery;

/// <summary>Shared discovery registration used by the DI and WellKnown builder entry points.</summary>
internal static class OAuthDiscoveryRegistration {
    internal static IWellKnownDiscoveryBuilder RegisterDiscovery(IServiceCollection services) {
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
