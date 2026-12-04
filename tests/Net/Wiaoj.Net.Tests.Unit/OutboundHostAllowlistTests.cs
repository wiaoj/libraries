using System.Net;
using System.Net.Sockets;

namespace Wiaoj.Net.Tests.Unit;

[Trait("Category", "Unit")]
[Trait("Feature", "Net")]
[Trait("Component", "OutboundHostAllowlist")]
public sealed class OutboundHostAllowlistTests {
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("api.partner.test", "api.partner.test", true)]
    [InlineData("API.PARTNER.TEST.", "api.partner.test", true)]
    [InlineData("api.partner.test", "API.PARTNER.TEST.", true)]
    [InlineData("bücher.partner.test", "xn--bcher-kva.partner.test", true)]
    [InlineData("xn--bcher-kva.partner.test", "bücher.partner.test", true)]
    [InlineData("*.partner.test", "api.partner.test", true)]
    [InlineData("*.partner.test", "partner.test", false)]
    [InlineData("*.partner.test", "a.api.partner.test", false)]
    [InlineData("*.partner.test", "api.other.test", false)]
    [InlineData("*.partner.test", "api.notpartner.test", false)]
    [InlineData("*.partner.test", "192.0.2.1", false)]
    public async Task Should_Normalize_And_Match_Only_Explicit_Dns_Names(string pattern, string host, bool allowed) {
        FakeDnsResolver resolver = new(new Dictionary<string, IPAddress[]> { [host] = [IPAddress.Loopback] });
        OutboundNetworkPolicy policy = OutboundNetworkPolicy.Unrestricted with {
            AllowedHosts = new HashSet<string> { pattern }
        };

        OutboundHostCheck result = await policy.CheckHostAsync(host, resolver, Ct);

        Assert.Equal(allowed, result.IsAllowed);
        Assert.Equal(allowed ? 1 : 0, resolver.Lookups);
        Assert.Equal(allowed ? null : OutboundRefusalReason.Host, result.RefusalReason);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("*.")]
    [InlineData("*")]
    [InlineData("**.partner.test")]
    [InlineData("api.*.test")]
    [InlineData("https://partner.test")]
    [InlineData("partner.test:443")]
    [InlineData("partner..test")]
    [InlineData("partner.test..")]
    [InlineData("-partner.test")]
    [InlineData("partner_.test")]
    [InlineData("192.0.2.1")]
    [InlineData("[2001:db8::1]")]
    public void Should_Reject_Invalid_Configuration(string? pattern) {
        Assert.Throws<ArgumentException>(() => {
            _ = OutboundNetworkPolicy.PublicOnly with { AllowedHosts = new HashSet<string> { pattern! } };
        });
    }

    [Fact]
    public async Task Should_Snapshot_Names_And_Distinguish_Null_From_Empty() {
        FakeDnsResolver resolver = new(new Dictionary<string, IPAddress[]> { ["api.partner.test"] = [IPAddress.Loopback] });
        HashSet<string> patterns = ["api.partner.test"];
        OutboundNetworkPolicy configured = OutboundNetworkPolicy.Unrestricted with { AllowedHosts = patterns };
        patterns.Clear();
        patterns.Add("other.test");

        Assert.True((await configured.CheckHostAsync("api.partner.test", resolver, Ct)).IsAllowed);
        Assert.Equal(OutboundRefusalReason.Host, (await configured.CheckHostAsync("other.test", resolver, Ct)).RefusalReason);
        Assert.True((await (configured with { AllowedHosts = null }).CheckHostAsync("api.partner.test", resolver, Ct)).IsAllowed);
        Assert.Equal(OutboundRefusalReason.Host,
            (await (configured with { AllowedHosts = new HashSet<string>() }).CheckHostAsync("api.partner.test", resolver, Ct)).RefusalReason);
        Assert.Equal(2, resolver.Lookups);
        Assert.True(configured.IsAllowed(IPAddress.Loopback));
    }

    [Fact]
    public async Task Should_Check_Port_And_Ip_Independently_Of_Name() {
        FakeDnsResolver resolver = new(new Dictionary<string, IPAddress[]> { ["api.partner.test"] = [IPAddress.Loopback] });
        OutboundNetworkPolicy policy = OutboundNetworkPolicy.WebOnly with {
            AllowedHosts = new HashSet<string> { "api.partner.test" }
        };

        Assert.Equal(OutboundRefusalReason.Port,
            (await policy.CheckHostAsync(new Uri("https://api.partner.test:8443/"), resolver, Ct)).RefusalReason);
        Assert.Equal(0, resolver.Lookups);
        Assert.Equal(OutboundRefusalReason.Address,
            (await policy.CheckHostAsync(new Uri("https://api.partner.test/"), resolver, Ct)).RefusalReason);
        Assert.Equal(1, resolver.Lookups);
    }

    [Fact]
    public async Task Should_Apply_The_Name_Gate_To_Direct_Http_Connections() {
        using LoopbackHttpServer server = new();
        FakeDnsResolver resolver = new(new Dictionary<string, IPAddress[]> { ["api.partner.test"] = [IPAddress.Loopback] });
        OutboundNetworkPolicy policy = OutboundNetworkPolicy.Unrestricted with {
            AllowedHosts = new HashSet<string> { "*.partner.test" }
        };
        using SocketsHttpHandler handler = new();
        using HttpClient client = new(handler.UseOutboundNetworkPolicy(policy, resolver));

        HttpRequestException refused = await Assert.ThrowsAsync<HttpRequestException>(
            () => client.GetAsync($"http://other.test:{server.Port}/", Ct));
        Assert.Equal(OutboundRefusalReason.Host, Assert.IsType<OutboundNetworkPolicyException>(refused.InnerException).Reason);
        Assert.Equal(0, resolver.Lookups);
        Assert.Equal(0, server.Connections);
        using HttpResponseMessage response = await client.GetAsync($"http://api.partner.test:{server.Port}/", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, resolver.Lookups);
        Assert.Equal(1, server.Connections);
    }

    [Fact]
    public async Task Should_Apply_The_Name_Gate_To_Raw_Tcp() {
        using TcpListener server = new(IPAddress.Loopback, 0);
        server.Start();
        int port = ((IPEndPoint)server.LocalEndpoint).Port;
        FakeDnsResolver resolver = new(new Dictionary<string, IPAddress[]> { ["api.partner.test"] = [IPAddress.Loopback] });
        OutboundNetworkPolicy policy = OutboundNetworkPolicy.Unrestricted with {
            AllowedHosts = new HashSet<string> { "api.partner.test" }
        };

        OutboundNetworkPolicyException refused = await Assert.ThrowsAsync<OutboundNetworkPolicyException>(async () => {
            using Socket socket = await policy.ConnectAsync("other.test", port, resolver, Ct);
        });
        Assert.Equal(OutboundRefusalReason.Host, refused.Reason);
        Assert.Equal(0, resolver.Lookups);
        Assert.False(server.Pending());

        using Socket allowed = await policy.ConnectAsync("api.partner.test", port, resolver, Ct);
        using Socket accepted = await server.AcceptSocketAsync(Ct);
        Assert.True(allowed.Connected);
        Assert.Equal(1, resolver.Lookups);
    }

    [Fact]
    public async Task Should_Apply_The_Name_Gate_Before_Forwarding_To_The_Proxy() {
        FakeDnsResolver resolver = new(new Dictionary<string, IPAddress[]> { ["api.partner.test"] = [IPAddress.Loopback] });
        OutboundNetworkPolicy policy = OutboundNetworkPolicy.Unrestricted with {
            AllowedHosts = new HashSet<string> { "*.partner.test" }
        };
        ProxiedDestinationCheckHandlerTests.RecordingProxy proxy = new();
        using HttpClient client = new(new ProxiedDestinationCheckHandler(policy, resolver) { InnerHandler = proxy });

        OutboundNetworkPolicyException refused = await Assert.ThrowsAsync<OutboundNetworkPolicyException>(
            () => client.GetAsync("http://other.test/", Ct));
        Assert.Equal(OutboundRefusalReason.Host, refused.Reason);
        Assert.Equal("host", OutboundNetworkMeter.ReasonName(refused.Reason));
        Assert.Empty(proxy.Sent);
        Assert.Equal(0, resolver.Lookups);
        using HttpResponseMessage response = await client.GetAsync("http://api.partner.test/", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Single(proxy.Sent);
        Assert.Equal(1, resolver.Lookups);
    }

    [Fact]
    public async Task Should_Require_A_Destination_But_Accept_Client_BaseAddress_Resolution() {
        FakeDnsResolver resolver = new(new Dictionary<string, IPAddress[]> { ["api.partner.test"] = [IPAddress.Loopback] });
        OutboundNetworkPolicy policy = OutboundNetworkPolicy.Unrestricted with {
            AllowedHosts = new HashSet<string> { "api.partner.test" }
        };
        ProxiedDestinationCheckHandlerTests.RecordingProxy proxy = new();
        using ProxiedDestinationCheckHandler handler = new(policy, resolver) { InnerHandler = proxy };
        using HttpMessageInvoker invoker = new(handler, disposeHandler: false);
        using HttpRequestMessage relative = new(HttpMethod.Get, "health");

        await Assert.ThrowsAsync<InvalidOperationException>(() => invoker.SendAsync(relative, Ct));
        Assert.Equal(0, resolver.Lookups);
        Assert.Empty(proxy.Sent);

        using HttpClient client = new(handler, disposeHandler: false) { BaseAddress = new Uri("http://api.partner.test/") };
        using HttpResponseMessage response = await client.GetAsync("health", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new Uri("http://api.partner.test/health"), Assert.Single(proxy.Sent));
    }

    [Fact]
    public async Task Should_Require_Explicit_Redirect_Handling_When_Using_The_Built_In_Proxy_Transport() {
        FakeDnsResolver resolver = new(new Dictionary<string, IPAddress[]>());
        OutboundNetworkPolicy policy = OutboundNetworkPolicy.Unrestricted with {
            AllowedHosts = new HashSet<string> { "api.partner.test" }
        };
        using HttpClient client = new(new ProxiedDestinationCheckHandler(policy, resolver) {
            InnerHandler = new SocketsHttpHandler()
        });

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => client.GetAsync("http://api.partner.test/", Ct));
        Assert.Contains("Disable automatic redirects", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, resolver.Lookups);
    }
}
