using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.WellKnown.Discovery;

namespace Wiaoj.WellKnown.Tests.Integration;

[Trait("Category", "Integration")]
public sealed class WellKnownBuilderFlowTests {
    [Fact]
    public async Task Independently_composed_client_discovers_metadata_from_a_builder_registered_named_resource() {
        const string issuer = "https://api.example.test";
        const string resource = issuer + "/catalog";
        const string name = "catalog";
        const string tokenEndpoint = issuer + "/connect/token";
        CancellationToken ct = TestContext.Current.CancellationToken;

        await using TestApp host = await TestApp.StartAsync(services => {
            services.AddWellKnown(builder => builder.AddOAuthProtectedResource(name, options => {
                options.Resource = resource;
                options.AuthorizationServers.Add(issuer);
                options.Scopes.Add("catalog:read");
            }));
            services.AddOAuthAuthorizationServer(options => {
                options.Issuer = issuer;
                options.TokenEndpoint = tokenEndpoint;
                options.AuthorizationEndpoint = issuer + "/connect/authorize";
                options.GrantTypesSupported.Add("authorization_code");
                options.ResponseTypesSupported.Add("code");
            });
        }, app => {
            app.MapOAuthProtectedResource();
            app.MapOAuthAuthorizationServer();
        });
        Assert.Null(host.App.Services.GetService<OAuthDiscoveryClient>());

        ServiceCollection services = new();
        int sent = 0;
        services.AddWellKnown(builder => builder.AddDiscovery(discovery => {
            discovery.Options.Configure(options => options.TrustedAuthorizationServers.Add(issuer));
            // TestServer explicitly replaces the primary transport without following redirects.
            discovery.HttpClient.ConfigurePrimaryHttpMessageHandler(() => host.App.GetTestServer().CreateHandler())
                .AddHttpMessageHandler(() => new ObserveRequests(() => Interlocked.Increment(ref sent)));
        }));

        using ServiceProvider client = services.BuildServiceProvider();
        OAuthDiscoveryClient typed = client.GetRequiredService<OAuthDiscoveryClient>();
        OAuthDiscoveryResult result = await typed.DiscoverAsync(resource, ct);
        Assert.Equal(resource, result.ProtectedResource.Resource);
        Assert.Equal(["catalog:read"], result.ProtectedResource.ScopesSupported);
        Assert.Equal(issuer, result.AuthorizationServer.Issuer);
        Assert.Equal(tokenEndpoint, result.AuthorizationServer.TokenEndpoint);
        Assert.Equal(2, sent);
    }

    private sealed class ObserveRequests(Action observe) : DelegatingHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
            observe();
            return base.SendAsync(request, cancellationToken);
        }
    }
}
