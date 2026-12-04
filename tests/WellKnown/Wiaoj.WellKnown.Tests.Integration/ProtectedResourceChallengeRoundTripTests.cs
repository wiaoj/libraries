using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Http;
using Wiaoj.WellKnown.Discovery;

namespace Wiaoj.WellKnown.Tests.Integration;

[Trait("Category", "Integration")]
[Trait("Feature", "WellKnown")]
public sealed class ProtectedResourceChallengeRoundTripTests {
    [Fact]
    public async Task Resolves_mixed_challenges_over_real_http_and_refuses_conflicting_advertisements() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        await using WebApplication app = builder.Build();
        string origin = "";
        int metadataRequests = 0;
        app.MapGet("/resource", (HttpContext context) => {
            context.Response.Headers.WWWAuthenticate = new([
                "Basic realm=\"staff, tools\", DPoP algs=\"ES256\"",
                "Negotiate abc==, Bearer realm=\"api\""
            ]);
            ProtectedResourceChallenge.AddOnStarting(context, new Uri($"{origin}/metadata"), "DPoP");
            return Results.Unauthorized();
        });
        app.MapGet("/ambiguous", (HttpContext context) => {
            context.Response.Headers.WWWAuthenticate = $"Bearer resource_metadata=\"{origin}/other\", DPoP algs=\"ES256\"";
            ProtectedResourceChallenge.AddOnStarting(context, new Uri($"{origin}/metadata"), "DPoP");
            return Results.Unauthorized();
        });
        app.MapGet("/metadata", () => {
            Interlocked.Increment(ref metadataRequests);
            return Results.Json(new { resource = $"{origin}/resource" });
        });
        app.MapGet("/other", () => {
            Interlocked.Increment(ref metadataRequests);
            return Results.Json(new { resource = $"{origin}/ambiguous" });
        });

        await app.StartAsync(ct);
        IServerAddressesFeature addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()
            ?? throw new InvalidOperationException("Kestrel did not report its loopback address.");
        origin = addresses.Addresses.Single();

        using HttpClient client = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });
        ServiceCollection services = new();
        services.AddOAuthDiscoveryClient(options => options.AllowHttpOnLoopback = true)
            .ConfigurePrimaryHttpMessageHandler(static () => new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });
        await using ServiceProvider provider = services.BuildServiceProvider();
        OAuthDiscoveryClient discovery = provider.GetRequiredService<OAuthDiscoveryClient>();

        using HttpResponseMessage response = await client.GetAsync($"{origin}/resource", ct);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.True(response.Headers.NonValidated.TryGetValues("WWW-Authenticate", out HeaderStringValues raw));
        Assert.True(AuthenticationChallenges.TryParse(raw, out IReadOnlyList<AuthenticationChallenge>? parsed));
        Assert.NotNull(parsed);
        Assert.Equal(["Basic", "DPoP", "Negotiate", "Bearer"], parsed.Select(c => c.Scheme).ToArray());
        Assert.Equal("staff, tools", Assert.Single(parsed[0].Parameters).Value);
        Assert.Equal(["algs", "resource_metadata"], parsed[1].Parameters.Select(p => p.Name).ToArray());
        Assert.Equal("abc==", parsed[2].Token68);
        Assert.Equal("api", Assert.Single(parsed[3].Parameters).Value);

        ProtectedResourceMetadataDocument? document = await discovery.GetProtectedResourceMetadataAsync(response, ct);
        Assert.NotNull(document);
        Assert.Equal($"{origin}/resource", document.Resource);
        Assert.Equal(1, Volatile.Read(ref metadataRequests));

        using HttpResponseMessage ambiguous = await client.GetAsync($"{origin}/ambiguous", ct);
        OAuthDiscoveryException error = await Assert.ThrowsAsync<OAuthDiscoveryException>(() =>
            discovery.GetProtectedResourceMetadataAsync(ambiguous, ct));
        Assert.Equal(OAuthDiscoveryFailure.AmbiguousChallenge, error.Failure);
        Assert.Equal(1, Volatile.Read(ref metadataRequests));
    }
}
