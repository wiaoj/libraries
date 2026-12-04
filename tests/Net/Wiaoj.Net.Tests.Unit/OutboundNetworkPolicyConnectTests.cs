using System.Net;
using System.Net.Sockets;

namespace Wiaoj.Net.Tests.Unit;

/// <summary>
/// <see cref="OutboundNetworkPolicy.ConnectAsync(string, int, DnsResolver, CancellationToken)"/>: the connection a protocol
/// other than HTTP opens is checked as the HTTP handler's is, against a real loopback listener.
/// </summary>
[Trait("Category", "Unit")]
[Trait("Feature", "Net")]
[Trait("Component", "OutboundNetworkPolicy")]
public sealed class OutboundNetworkPolicyConnectTests : IDisposable {
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly OutboundNetworkPolicy LoopbackAllowed = OutboundNetworkPolicy.PublicOnly with {
        AllowedNetworks = [IPNetwork.Parse("127.0.0.0/8"), IPNetwork.Parse("::1/128")]
    };

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

    public OutboundNetworkPolicyConnectTests() {
        this._listener.Start();
    }

    private int Port => ((IPEndPoint)this._listener.LocalEndpoint).Port;

    public void Dispose() {
        this._listener.Stop();
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("localhost")]
    [InlineData("[::1]")]
    public async Task Should_Refuse_Loopback_Without_Connecting(string host) {
        await Assert.ThrowsAsync<OutboundNetworkPolicyException>(async () => await OutboundNetworkPolicy.PublicOnly.ConnectAsync(host, this.Port, Ct));

        Assert.False(this._listener.Pending());
    }

    [Fact]
    public async Task Should_Refuse_A_Name_That_Resolves_Inside() {
        FakeDnsResolver resolver = new(new Dictionary<string, IPAddress[]> {
            ["metadata.example.com"] = [IPAddress.Parse("169.254.169.254")],
        });

        OutboundNetworkPolicyException error = await Assert.ThrowsAsync<OutboundNetworkPolicyException>(
            async () => await OutboundNetworkPolicy.PublicOnly.ConnectAsync("metadata.example.com", 25, resolver, Ct));

        Assert.DoesNotContain("169.254", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Should_Report_NoData_When_Resolver_Returns_No_Addresses() {
        FakeDnsResolver resolver = new(new Dictionary<string, IPAddress[]> { ["empty.test"] = [] });

        SocketException error = await Assert.ThrowsAsync<SocketException>(
            async () => await LoopbackAllowed.ConnectAsync("empty.test", this.Port, resolver, Ct));

        Assert.Equal(SocketError.NoData, error.SocketErrorCode);
        Assert.Equal(1, resolver.Lookups);
        Assert.False(this._listener.Pending());
    }

    [Fact]
    public async Task Should_Refuse_A_Blocked_Port_Before_Resolving() {
        FakeDnsResolver resolver = new(new Dictionary<string, IPAddress[]>());
        OutboundNetworkPolicy policy = LoopbackAllowed with { AllowedPorts = new HashSet<int> { 587 } };

        await Assert.ThrowsAsync<OutboundNetworkPolicyException>(async () => await policy.ConnectAsync("mail.example.com", 25, resolver, Ct));

        Assert.Equal(0, resolver.Lookups);
    }

    [Fact]
    public async Task Should_Connect_To_An_Allowed_Network() {
        using Socket socket = await LoopbackAllowed.ConnectAsync("127.0.0.1", this.Port, Ct);
        using Socket accepted = await this._listener.AcceptSocketAsync(Ct);

        Assert.True(socket.Connected);
        Assert.Equal(this.Port, ((IPEndPoint)socket.RemoteEndPoint!).Port);
    }

    [Fact]
    public async Task Should_Connect_Only_Through_The_Allowed_Address_Of_A_Mixed_Answer() {
        FakeDnsResolver resolver = new(new Dictionary<string, IPAddress[]> {
            ["relay.example.com"] = [IPAddress.Parse("10.0.0.5"), IPAddress.Loopback],
        });
        OutboundNetworkPolicy policy = OutboundNetworkPolicy.PublicOnly with { AllowedNetworks = [IPNetwork.Parse("127.0.0.0/8")] };

        using Socket socket = await policy.ConnectAsync("relay.example.com", this.Port, resolver, Ct);

        Assert.Equal(IPAddress.Loopback, ((IPEndPoint)socket.RemoteEndPoint!).Address);
    }
}
