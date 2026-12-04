using System.Collections.Concurrent;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Net;
using Wiaoj.WellKnown.Discovery;

namespace Wiaoj.WellKnown.Tests.Integration;

[Trait("Category", "Integration")]
[Trait("Feature", "WellKnown")]
public sealed class OpenIdProviderDiscoveryTests {
    [Fact]
    public async Task Typed_discovery_reads_scoped_OIDC_configuration_and_keeps_OAuth_explicit() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        await using WebApplication server = builder.Build();
        string authority = "";
        int mismatchRequests = 0;
        ConcurrentQueue<string> requests = new();

        // A normal same-origin redirect to the published configuration document.
        server.MapGet("/alpha/.well-known/openid-configuration", (HttpContext context) => {
            requests.Enqueue(context.Request.Path.ToString());
            return Results.Redirect("/alpha/provider.json");
        });
        server.MapGet("/alpha/provider.json", (HttpContext context) => Respond(context, "alpha"));
        server.MapGet("/{tenant}/.well-known/openid-configuration", (HttpContext context, string tenant) => {
            if(tenant == "only-oauth") {
                requests.Enqueue(context.Request.Path.ToString());
                return Results.NotFound();
            }
            bool initiallyMismatched = tenant == "mismatch" && Interlocked.Increment(ref mismatchRequests) == 1;
            return Respond(context, initiallyMismatched ? "beta" : tenant);
        });
        server.MapGet("/.well-known/oauth-authorization-server/{tenant}", (HttpContext context, string tenant) => {
            requests.Enqueue(context.Request.Path.ToString());
            return Results.Json(new { issuer = $"{authority}/{tenant}", token_endpoint = $"{authority}/{tenant}/token" });
        });

        await server.StartAsync(ct);
        int port = new Uri(server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()).Port;
        authority = $"http://127.0.0.1:{port}";

        ServiceCollection services = new();
        services.AddOAuthDiscoveryClient(options => {
                options.AllowHttpOnLoopback = true;
                options.TrustedAuthorizationServers.AddRange(
                    [$"{authority}/alpha", $"{authority}/beta", $"{authority}/mismatch", $"{authority}/only-oauth"]);
            })
            .ConfigurePrimaryHttpMessageHandler(static () => new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false })
            .AddOutboundNetworkPolicy(OutboundNetworkPolicy.WebOnly with {
                AllowedPorts = new HashSet<int> { port },
                AllowedNetworks = [IPNetwork.Parse("127.0.0.1/32")]
            });
        await using ServiceProvider provider = services.BuildServiceProvider();
        OAuthDiscoveryClient discovery = provider.GetRequiredService<OAuthDiscoveryClient>();

        OpenIdProviderConfigurationDocument alpha = await discovery.GetOpenIdProviderConfigurationAsync($"{authority}/alpha", ct);
        OpenIdProviderConfigurationDocument beta = await discovery.GetOpenIdProviderConfigurationAsync($"{authority}/beta", ct);
        Assert.Equal($"{authority}/alpha/.well-known/openid-configuration", alpha.Source.AbsoluteUri);
        Assert.Equal($"{authority}/beta", beta.Issuer);
        Assert.Equal($"{authority}/alpha/keys", alpha.JwksUri);
        Assert.Same(alpha, await provider.GetRequiredService<OAuthDiscoveryClient>().GetOpenIdProviderConfigurationAsync($"{authority}/alpha", ct));

        OAuthDiscoveryException mismatch = await Assert.ThrowsAsync<OAuthDiscoveryException>(() =>
            discovery.GetOpenIdProviderConfigurationAsync($"{authority}/mismatch", ct));
        Assert.Equal(OAuthDiscoveryFailure.IdentifierMismatch, mismatch.Failure);
        OpenIdProviderConfigurationDocument corrected = await discovery.GetOpenIdProviderConfigurationAsync($"{authority}/mismatch", ct);
        Assert.Equal($"{authority}/mismatch", corrected.Issuer);
        Assert.Same(corrected, await discovery.GetOpenIdProviderConfigurationAsync($"{authority}/mismatch", ct));

        OAuthDiscoveryException notFound = await Assert.ThrowsAsync<OAuthDiscoveryException>(() =>
            discovery.GetOpenIdProviderConfigurationAsync($"{authority}/only-oauth", ct));
        Assert.Equal(OAuthDiscoveryFailure.HttpError, notFound.Failure);
        Assert.DoesNotContain(requests, path => path.Contains("oauth-authorization-server", StringComparison.Ordinal));

        AuthorizationServerMetadataDocument oauth = await discovery.GetAuthorizationServerMetadataAsync($"{authority}/only-oauth", ct);
        Assert.Equal($"{authority}/only-oauth", oauth.Issuer);
        Assert.Equal([
            "/alpha/.well-known/openid-configuration", "/alpha/provider.json", "/beta/.well-known/openid-configuration",
            "/mismatch/.well-known/openid-configuration", "/mismatch/.well-known/openid-configuration",
            "/only-oauth/.well-known/openid-configuration",
            "/.well-known/oauth-authorization-server/only-oauth"
        ], requests.ToArray());

        IResult Respond(HttpContext context, string tenant) {
            requests.Enqueue(context.Request.Path.ToString());
            context.Response.Headers.CacheControl = "public, max-age=300";
            string issuer = $"{authority}/{tenant}";
            return Results.Json(new {
                issuer,
                authorization_endpoint = $"{issuer}/authorize",
                token_endpoint = $"{issuer}/token",
                jwks_uri = $"{issuer}/keys",
                response_types_supported = new[] { "code" },
                subject_types_supported = new[] { "public" },
                id_token_signing_alg_values_supported = new[] { "RS256" }
            });
        }
    }
}
