using System.Net;

namespace Wiaoj.Net.Tests.Unit;

public sealed class LoopbackTests {
    [Theory]
    [InlineData("localhost", true)]
    [InlineData("LOCALHOST", true)]
    [InlineData("127.5.6.7", true)]
    [InlineData("::1", true)]
    [InlineData("[::1]", true)]
    [InlineData("::ffff:127.0.0.1", true)]
    [InlineData("64:ff9b::7f00:1", false)]
    [InlineData("2002:7f00:1::", false)]
    [InlineData("192.0.2.1", false)]
    [InlineData("127.1", false)]
    [InlineData("localhost.example", false)]
    [InlineData("localhost:80", false)]
    [InlineData("https://localhost", false)]
    [InlineData(null, false)]
    public void Host_checks_literals_only(string? host, bool expected) =>
        Assert.Equal(expected, Loopback.IsHostLiteral(host));

    [Fact]
    public void Address_checks_direct_loopback_and_mapped_v4_not_tunneled_addresses() {
        Assert.True(Loopback.IsDirectAddress(IPAddress.IPv6Loopback));
        Assert.True(Loopback.IsDirectAddress(IPAddress.Loopback.MapToIPv6()));
        Assert.False(Loopback.IsDirectAddress(IPAddress.Parse("64:ff9b::7f00:1")));
        Assert.False(Loopback.IsDirectAddress(null));
    }
}
