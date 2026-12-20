using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Wiaoj.WellKnown.Discovery.Tests.Unit;

public sealed class WellKnownDiscoveryRegistrationTests {
    [Fact]
    public void Root_builder_does_not_register_any_features() {
        ServiceCollection services = new();
        IWellKnownBuilder root = services.AddWellKnown();

        Assert.Same(services, root.Services);
        Assert.Same(services, services.AddWellKnown(builder => Assert.Same(services, builder.Services)));
        Assert.Empty(services);
    }

    [Fact]
    public void The_fluent_discovery_overload_returns_the_child_builder() {
        ServiceCollection services = new();
        IWellKnownBuilder root = services.AddWellKnown();

        IWellKnownDiscoveryBuilder child = root.AddDiscovery();

        Assert.NotSame(root, child);
        Assert.Equal(nameof(OAuthDiscoveryClient), child.HttpClient.Name);
        Assert.NotNull(child.Options);
    }

    [Fact]
    public void Discovery_exposes_named_http_client_and_options_but_keeps_safe_defaults() {
        ServiceCollection services = new();
        IWellKnownBuilder root = services.AddWellKnown();
        string? name = null;
        Assert.Same(root, root.AddDiscovery(discovery => {
            name = discovery.HttpClient.Name;
            discovery.Options.Configure(options => options.MaxRedirects = 1);
            discovery.HttpClient.ConfigureHttpClient(client => client.Timeout = TimeSpan.FromSeconds(13));
        }));
        using ServiceProvider provider = services.BuildServiceProvider();
        string registeredName = Assert.IsType<string>(name);
        using HttpClient client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(registeredName);
        Assert.Equal(TimeSpan.FromSeconds(13), client.Timeout);
        Assert.Equal(1, provider.GetRequiredService<IOptions<OAuthDiscoveryOptions>>().Value.MaxRedirects);
        Assert.NotNull(provider.GetRequiredService<OAuthDiscoveryClient>());

        HttpMessageHandler primary = FindPrimaryHandler(provider.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(registeredName));
        SocketsHttpHandler sockets = Assert.IsType<SocketsHttpHandler>(primary);
        Assert.False(sockets.AllowAutoRedirect);
        Assert.Equal(0, sockets.MaxResponseDrainSize);
    }

    [Fact]
    public void Existing_and_builder_registrations_share_defaults_cache_and_handler_configuration() {
        ServiceCollection services = new();
        using SocketsHttpHandler replacement = new() { AllowAutoRedirect = false, MaxResponseDrainSize = 0 };
        services.AddWellKnown(builder => builder.AddDiscovery(discovery =>
            discovery.HttpClient.ConfigurePrimaryHttpMessageHandler(() => replacement)));
        IHttpClientBuilder standalone = services.AddOAuthDiscoveryClient(options => options.MaxRedirects = 2);
        Assert.Single(services, descriptor => descriptor.ServiceType == typeof(OAuthDiscoveryClient));
        Assert.Single(services, descriptor => descriptor.ServiceType == typeof(DiscoveryDocumentCache));

        using ServiceProvider provider = services.BuildServiceProvider();
        Assert.Equal(2, provider.GetRequiredService<IOptions<OAuthDiscoveryOptions>>().Value.MaxRedirects);
        Assert.Same(replacement, FindPrimaryHandler(
            provider.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(standalone.Name)));
    }

    private static HttpMessageHandler FindPrimaryHandler(HttpMessageHandler handler) {
        while(handler is DelegatingHandler { InnerHandler: { } inner }) {
            handler = inner;
        }
        return handler;
    }
}
