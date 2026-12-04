using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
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
            }).AddOAuthAuthorizationServer(options => {
                options.Issuer = issuer;
                options.TokenEndpoint = tokenEndpoint;
                options.AuthorizationEndpoint = issuer + "/connect/authorize";
                options.GrantTypesSupported.Add("authorization_code");
                options.ResponseTypesSupported.Add("code");
            }));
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Builder_publishes_default_and_named_metadata_and_security_txt_only_when_mapped(bool bindDefaultOptions) {
        const string issuer = "https://api.example.test";
        const string catalog = issuer + "/catalog";
        const string tenantIssuer = issuer + "/tenant";
        var ct = TestContext.Current.CancellationToken;
        await using TestApp host = await TestApp.StartAsync(services => {
            var wellKnown = services.AddWellKnown()
                .AddOAuthProtectedResource(options => options.Resource = issuer)
                .AddOAuthProtectedResource("catalog", options => {
                    options.Resource = catalog;
                    options.Scopes.Add("catalog:read");
                })
                .AddProtectedResourceScopes(" default:read ", " ", "default:read")
                .AddProtectedResourceScopes("catalog", ["catalog:write", "catalog:read"])
                .AddOAuthAuthorizationServer("tenant", options => ConfigureIssuer(options, tenantIssuer));

            if(bindDefaultOptions) {
                wellKnown.AddOAuthAuthorizationServer().AddSecurityTxt();
                services.Configure<OAuthAuthorizationServerOptions>(options => ConfigureIssuer(options, issuer));
                services.Configure<SecurityTxtOptions>(ConfigureSecurity);
            } else {
                wellKnown.AddOAuthAuthorizationServer(options => ConfigureIssuer(options, issuer)).AddSecurityTxt(ConfigureSecurity);
            }
        }, app => {
            app.MapOAuthProtectedResource();
            app.MapOAuthAuthorizationServer();
            app.MapSecurityTxt();
        });

        var root = await host.Client.GetFromJsonAsync<JsonElement>("/.well-known/oauth-protected-resource", ct);
        var named = await host.Client.GetFromJsonAsync<JsonElement>("/.well-known/oauth-protected-resource/catalog", ct);
        Assert.Equal(issuer, root.GetProperty("resource").GetString());
        Assert.Equal(catalog, named.GetProperty("resource").GetString());
        string[] defaultScopes = Assert.IsType<string[]>(root.GetProperty("scopes_supported").Deserialize<string[]>());
        string[] namedScopes = Assert.IsType<string[]>(named.GetProperty("scopes_supported").Deserialize<string[]>());
        Assert.Equal(["default:read"], defaultScopes);
        Assert.Equal(["catalog:read", "catalog:write"], namedScopes.Order(StringComparer.Ordinal));

        var defaultIssuer = await host.Client.GetFromJsonAsync<JsonElement>("/.well-known/oauth-authorization-server", ct);
        var namedIssuer = await host.Client.GetFromJsonAsync<JsonElement>("/.well-known/oauth-authorization-server/tenant", ct);
        Assert.Equal(issuer, defaultIssuer.GetProperty("issuer").GetString());
        Assert.Equal(tenantIssuer, namedIssuer.GetProperty("issuer").GetString());
        Assert.Contains("Contact: mailto:security@example.test", await host.Client.GetStringAsync("/.well-known/security.txt", ct));

        await using TestApp unmapped = await TestApp.StartAsync(services => services.AddWellKnown(builder => builder
            .AddOAuthProtectedResource(options => options.Resource = issuer)
            .AddOAuthAuthorizationServer(options => ConfigureIssuer(options, issuer))
            .AddSecurityTxt(ConfigureSecurity)), _ => { });
        foreach(string path in new[] { "/.well-known/oauth-protected-resource", "/.well-known/oauth-authorization-server", "/.well-known/security.txt" }) {
            using HttpResponseMessage response = await unmapped.Client.GetAsync(path, ct);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
    }

    private static void ConfigureIssuer(OAuthAuthorizationServerOptions options, string issuer) {
        options.Issuer = issuer;
        options.AuthorizationEndpoint = issuer + "/connect/authorize";
        options.TokenEndpoint = issuer + "/connect/token";
        options.GrantTypesSupported.Add("authorization_code");
        options.ResponseTypesSupported.Add("code");
    }

    private static void ConfigureSecurity(SecurityTxtOptions options) {
        options.Contact.Add("mailto:security@example.test");
        options.Expires = DateTimeOffset.UtcNow.AddDays(30);
    }

    private sealed class ObserveRequests(Action observe) : DelegatingHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
            observe();
            return base.SendAsync(request, cancellationToken);
        }
    }
}
