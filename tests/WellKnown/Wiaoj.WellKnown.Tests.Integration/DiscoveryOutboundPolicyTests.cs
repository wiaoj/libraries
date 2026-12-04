using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Net;
using Wiaoj.WellKnown.Discovery;
using DnsResolver = Wiaoj.Net.DnsResolver;

namespace Wiaoj.WellKnown.Tests.Integration;

[Trait("Category", "Integration")]
[Trait("Feature", "WellKnown")]
public sealed class DiscoveryOutboundPolicyTests {
    private const string FixtureHost = "discovery.example.test";
    private const string OtherHost = "other.example.test";

    [Fact]
    public async Task Should_Apply_The_Application_Outbound_Policy_To_The_Typed_Client() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using RSA key = RSA.Create(2048);
        CertificateRequest request = new($"CN={FixtureHost}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        SubjectAlternativeNameBuilder names = new();
        names.AddDnsName(FixtureHost);
        request.CertificateExtensions.Add(names.Build());
        using X509Certificate2 certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));

        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(certificate)));
        await using WebApplication server = builder.Build();
        string issuer = "";
        string resource = "";
        int requests = 0;
        server.MapGet("/.well-known/oauth-protected-resource/v1", () => {
            Interlocked.Increment(ref requests);
            return new { resource, authorization_servers = new[] { issuer } };
        });
        server.MapGet("/.well-known/oauth-authorization-server", () => {
            Interlocked.Increment(ref requests);
            return new { issuer, token_endpoint = $"{issuer}/token" };
        });
        await server.StartAsync(ct);
        int port = new Uri(server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()).Port;
        issuer = $"https://{FixtureHost}:{port}";
        resource = $"{issuer}/v1";

        OutboundNetworkPolicy publicAddresses = OutboundNetworkPolicy.WebOnly with {
            AllowedHosts = new HashSet<string> { FixtureHost },
            AllowedPorts = new HashSet<int> { port }
        };
        await using ServiceProvider publicProvider = BuildClient(issuer, certificate, publicAddresses);
        OAuthDiscoveryClient publicClient = publicProvider.GetRequiredService<OAuthDiscoveryClient>();

        OAuthDiscoveryException otherHost = await Assert.ThrowsAsync<OAuthDiscoveryException>(
            () => publicClient.DiscoverAsync($"https://{OtherHost}:{port}/v1", ct));
        Assert.Equal(OutboundRefusalReason.Host, GetRefusal(otherHost).Reason);

        OAuthDiscoveryException fixtureAddress = await Assert.ThrowsAsync<OAuthDiscoveryException>(
            () => publicClient.DiscoverAsync(resource, ct));
        Assert.Equal(OutboundRefusalReason.Address, GetRefusal(fixtureAddress).Reason);
        Assert.Equal(0, Volatile.Read(ref requests));

        // Exception for this fixture only, not an application policy for the public Internet.
        await using ServiceProvider fixtureProvider = BuildClient(issuer, certificate, publicAddresses with {
            AllowedNetworks = [IPNetwork.Parse("127.0.0.1/32")]
        });
        OAuthDiscoveryResult result = await fixtureProvider.GetRequiredService<OAuthDiscoveryClient>().DiscoverAsync(resource, ct);

        Assert.Equal(resource, result.ProtectedResource.Resource);
        Assert.Equal(issuer, result.AuthorizationServer.Issuer);
        Assert.Equal($"{issuer}/token", result.AuthorizationServer.TokenEndpoint);
        Assert.Equal(2, Volatile.Read(ref requests));
    }

    private static OutboundNetworkPolicyException GetRefusal(OAuthDiscoveryException error) {
        Assert.Equal(OAuthDiscoveryFailure.HttpError, error.Failure);
        return Assert.IsType<OutboundNetworkPolicyException>(Assert.IsType<HttpRequestException>(error.InnerException).InnerException);
    }

    private static ServiceProvider BuildClient(string issuer, X509Certificate2 certificate, OutboundNetworkPolicy policy) {
        ServiceCollection services = new();
        services.AddSingleton<DnsResolver>(new FixtureDns());
        services.AddOAuthDiscoveryClient(options => options.TrustedAuthorizationServers.Add(issuer))
            .ConfigurePrimaryHttpMessageHandler(static () => new SocketsHttpHandler {
                AllowAutoRedirect = false,
                UseProxy = false
            })
            .ConfigurePrimaryHttpMessageHandler((handler, _) => {
                // Trust only the fixture's certificate on this test client.
                ((SocketsHttpHandler)handler).SslOptions.RemoteCertificateValidationCallback =
                    (_, presented, _, _) => certificate.Equals(presented);
            })
            .AddOutboundNetworkPolicy(policy);
        return services.BuildServiceProvider();
    }

    private sealed class FixtureDns : DnsResolver {
        public override ValueTask<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken) {
            Assert.Equal(FixtureHost, host);
            return ValueTask.FromResult<IPAddress[]>([IPAddress.Loopback]);
        }
    }
}
