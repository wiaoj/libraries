using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;

namespace Wiaoj.Net.Tests.Unit;

public sealed class ProxiedDestinationCheckRegistrationTests {
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RejectsAutomaticRedirectsOnTheFinalPrimaryTransportWithoutStartingWork(bool useHttpClientHandler) {
        var resolver = new FakeDnsResolver(new Dictionary<string, IPAddress[]>());
        using HttpMessageHandler primary = useHttpClientHandler ? new HttpClientHandler() : new SocketsHttpHandler();
        ServiceCollection services = new();
        services.AddSingleton<DnsResolver>(resolver);
        services.AddHttpClient("checked")
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false })
            .AddProxiedDestinationCheck(OutboundNetworkPolicy.WebOnly)
            .ConfigurePrimaryHttpMessageHandler(() => primary);

        using var host = services.BuildServiceProvider();
        var factory = host.GetRequiredService<IHttpClientFactory>();
        var error = Assert.Throws<InvalidOperationException>(() => factory.CreateClient("checked"));
        Assert.Contains("AllowAutoRedirect", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, resolver.Lookups);
        Assert.True(primary is HttpClientHandler http ? http.AllowAutoRedirect : ((SocketsHttpHandler)primary).AllowAutoRedirect);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AppliesRedirectRequirementWhenResolvingTypedClient(bool allowAutoRedirect) {
        int connections = 0;
        var resolver = new FakeDnsResolver(new Dictionary<string, IPAddress[]>());
        using var primary = new SocketsHttpHandler {
            AllowAutoRedirect = allowAutoRedirect,
            UseProxy = false,
            ConnectCallback = (_, _) => {
                Interlocked.Increment(ref connections);
                throw new InvalidOperationException("Client resolution must not open a connection.");
            }
        };
        ServiceCollection services = new();
        services.AddSingleton<DnsResolver>(resolver);
        services.AddHttpClient<TypedProxyClient>()
            .AddProxiedDestinationCheck(OutboundNetworkPolicy.WebOnly)
            .ConfigurePrimaryHttpMessageHandler(() => primary);

        using var host = services.BuildServiceProvider();
        if(allowAutoRedirect) {
            var error = Assert.Throws<InvalidOperationException>(() => host.GetRequiredService<TypedProxyClient>());
            Assert.Contains("AllowAutoRedirect", error.Message, StringComparison.Ordinal);
        } else {
            using var client = host.GetRequiredService<TypedProxyClient>().Client;
            Assert.NotNull(client);
        }

        Assert.Equal(allowAutoRedirect, primary.AllowAutoRedirect);
        Assert.Equal(0, resolver.Lookups);
        Assert.Equal(0, Volatile.Read(ref connections));
    }

    private sealed class TypedProxyClient(HttpClient httpClient) {
        public HttpClient Client { get; } = httpClient;
    }

    [Fact]
    public void RejectsUnknownPrimaryOnlyForNamedOptInWithoutSending() {
        using var unknown = new ProxiedDestinationCheckHandlerTests.RecordingProxy();
        ServiceCollection services = new();
        services.AddHttpClient("other").ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler());
        services.AddHttpClient("checked")
            .ConfigurePrimaryHttpMessageHandler(() => unknown)
            .AddProxiedDestinationCheck(OutboundNetworkPolicy.PublicOnly);

        using var host = services.BuildServiceProvider();
        var factory = host.GetRequiredService<IHttpClientFactory>();
        using var other = factory.CreateClient("other");
        Assert.Throws<InvalidOperationException>(() => factory.CreateClient("checked"));
        Assert.Empty(unknown.Sent);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ValidatesPrimaryChangesMadeAfterNextByFiltersRegisteredInEitherOrder(bool registerFilterFirst) {
        using var primary = new SocketsHttpHandler();
        ServiceCollection services = new();
        if(registerFilterFirst) services.AddSingleton<IHttpMessageHandlerBuilderFilter>(new OverridePrimary(primary));
        services.AddHttpClient("checked")
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false })
            .AddProxiedDestinationCheck(OutboundNetworkPolicy.WebOnly);
        if(!registerFilterFirst) services.AddSingleton<IHttpMessageHandlerBuilderFilter>(new OverridePrimary(primary));

        using var host = services.BuildServiceProvider();
        Assert.Throws<InvalidOperationException>(() => host.GetRequiredService<IHttpClientFactory>().CreateClient("checked"));
        Assert.True(primary.AllowAutoRedirect);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PermitsKnownPrimaryWithRedirectsDisabledAndRepeatedRegistration(bool useHttpClientHandler) {
        ServiceCollection services = new();
        services.AddHttpClient("checked")
            .AddProxiedDestinationCheck(OutboundNetworkPolicy.WebOnly)
            .AddProxiedDestinationCheck(OutboundNetworkPolicy.WebOnly)
            .ConfigurePrimaryHttpMessageHandler(() => useHttpClientHandler
                ? new HttpClientHandler { AllowAutoRedirect = false }
                : new SocketsHttpHandler { AllowAutoRedirect = false });

        using var host = services.BuildServiceProvider();
        using var client = host.GetRequiredService<IHttpClientFactory>().CreateClient("checked");
        Assert.NotNull(client);
    }

    [Fact]
    public async Task ReturnsARegularRedirectResponseWithoutOpeningASecondConnection() {
        int connections = 0;
        ServiceCollection services = new();
        services.AddSingleton<DnsResolver>(new FakeDnsResolver(new Dictionary<string, IPAddress[]>()));
        services.AddHttpClient("checked")
            .AddProxiedDestinationCheck(OutboundNetworkPolicy.PublicOnly)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler {
                AllowAutoRedirect = false,
                UseProxy = false,
                ConnectCallback = (_, _) => {
                    Interlocked.Increment(ref connections);
                    return ValueTask.FromResult<Stream>(new RedirectResponseStream());
                }
            });

        using var host = services.BuildServiceProvider();
        using var client = host.GetRequiredService<IHttpClientFactory>().CreateClient("checked");
        using HttpResponseMessage response = await client.GetAsync("http://redirect.test/start", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
        Assert.Equal(new Uri("/next", UriKind.Relative), response.Headers.Location);
        Assert.Equal(1, Volatile.Read(ref connections));
    }

    // The real framework transport exchanges bytes with this in-memory connection; no sockets or DNS are used.
    private sealed class RedirectResponseStream() : MemoryStream(
        "HTTP/1.1 302 Found\r\nLocation: /next\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray()) {
        public override bool CanSeek => false;
        public override void Write(ReadOnlySpan<byte> buffer) { }
        public override void Write(byte[] buffer, int offset, int count) { }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    private sealed class OverridePrimary(HttpMessageHandler primary) : IHttpMessageHandlerBuilderFilter {
        public Action<HttpMessageHandlerBuilder> Configure(Action<HttpMessageHandlerBuilder> next) => builder => {
            next(builder);
            if(builder.Name == "checked") {
                builder.PrimaryHandler.Dispose();
                builder.PrimaryHandler = primary;
            }
        };
    }
}
