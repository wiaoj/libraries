using System.Net;
using System.Net.Sockets;

namespace Wiaoj.Net.Tests.Unit;

/// <summary>The canonical IP text rules shared with ServiceDiscovery (#786).</summary>
[Trait("Category", "Unit")]
[Trait("Feature", "Net")]
[Trait("Component", "IPAddressText")]
public sealed class IPAddressTextTests {

    [Theory]
    [InlineData("0.0.0.0", "0.0.0.0")]
    [InlineData("192.0.2.32", "192.0.2.32")]
    [InlineData("255.255.255.255", "255.255.255.255")]
    public void AcceptsCanonicalIPv4(string text, string canonical) {
        Assert.True(IPAddressText.TryParseCanonical(text, out IPAddress? address));
        Assert.NotNull(address);
        Assert.Equal(canonical, address.ToString());
    }

    [Theory]
    [InlineData("::1", "::1")]
    [InlineData("2001:0db8:0:0:0:0:0:1", "2001:db8::1")]
    [InlineData("2001:DB8::1", "2001:db8::1")]
    public void AcceptsIPv6AndCanonicalizesIt(string text, string canonical) {
        Assert.True(IPAddressText.TryParseCanonical(text, out IPAddress? address));
        Assert.NotNull(address);
        Assert.Equal(canonical, address.ToString());
    }

    [Fact]
    public void AcceptsAnIPv4MappedIPv6Address() {
        Assert.True(IPAddressText.TryParseCanonical("::ffff:192.0.2.1", out IPAddress? address));
        Assert.NotNull(address);
        Assert.NotNull(address);
        Assert.Equal(AddressFamily.InterNetworkV6, address.AddressFamily);
        Assert.Equal(IPAddress.Parse("::ffff:192.0.2.1"), address);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("127.1")]
    [InlineData("127.00.0.1")]
    [InlineData("010.1.1.1")]
    [InlineData("3232235777")]
    [InlineData("0x7f000001")]
    [InlineData("1.1.1.256")]
    [InlineData("192.0.2.32/24")]
    [InlineData("[::1]")]
    [InlineData("[2001:db8::1]")]
    [InlineData("fe80::1%3")]
    [InlineData("::1%lo0")]
    public void RejectsNonCanonicalScopedOrBracketedText(string? text) {
        Assert.False(IPAddressText.TryParseCanonical(text, out IPAddress? address));
        Assert.Null(address);
    }

    [Theory]
    [InlineData("worker")]
    [InlineData("worker.")]
    [InlineData("NODE.Example")]
    public void LeavesDnsNamesToTheCaller(string text) {
        Assert.False(IPAddressText.TryParseCanonical(text, out IPAddress? address));
        Assert.Null(address);
    }
}
