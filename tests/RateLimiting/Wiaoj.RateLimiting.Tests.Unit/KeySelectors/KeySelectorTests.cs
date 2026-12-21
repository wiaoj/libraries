using Microsoft.AspNetCore.Http;
using System.Net;
using System.Security.Claims;
using Wiaoj.RateLimiting.AspNetCore;

namespace Wiaoj.RateLimiting.Tests.Unit.KeySelectors;

[Trait("Category", "Unit")]
[Trait("Component", "KeySelectors")]
[Trait("Feature", "KeySelection")]
public sealed class KeySelectorTests {
    [Fact]
    public void ClientIpKeySelector_WithRemoteIp_FormatsCorrectKey() {
        ClientIpKeySelector selector = new("ip:");
        DefaultHttpContext context = new() {
            Connection = { RemoteIpAddress = IPAddress.Parse("192.168.1.50") }
        };

        string key = selector.GetKey(context);

        Assert.Equal("ip:192.168.1.50", key);
    }

    [Fact]
    public void ClientIpKeySelector_WithIpv6Loopback_FormatsCorrectKey() {
        ClientIpKeySelector selector = new("ip:");
        DefaultHttpContext context = new() {
            Connection = { RemoteIpAddress = IPAddress.IPv6Loopback }
        };

        string key = selector.GetKey(context);

        Assert.Equal("ip:::1", key);
    }

    [Theory]
    [InlineData("2001:db8:1:2::1", "v2:2001:db8:1:2::/64")]
    [InlineData("2001:db8:1:2:ffff:ffff:ffff:ffff", "v2:2001:db8:1:2::/64")]
    [InlineData("2001:db8:1:3::1", "v2:2001:db8:1:3::/64")]
    [InlineData("::ffff:192.0.2.7", "v2:192.0.2.7")]
    [InlineData("192.0.2.7", "v2:192.0.2.7")]
    public void ClientIpKeySelector_CanGroupIpv6WithoutChangingIpv4(string address, string expected) {
        ClientIpKeySelector selector = new("v2:", groupIpv6By64: true);
        DefaultHttpContext context = new() { Connection = { RemoteIpAddress = IPAddress.Parse(address) } };
        Assert.Equal(expected, selector.GetKey(context));
    }

    [Fact]
    public void ClientIpKeySelector_WhenRemoteIpNull_ReturnsUnknownIpFallback() {
        ClientIpKeySelector selector = new("ip:");
        DefaultHttpContext context = new();

        string key = selector.GetKey(context);

        Assert.Equal("ip:unknown_ip", key);
    }

    [Fact]
    public void ApiKeyHeaderKeySelector_WithHeaderPresent_ReturnsApiKey() {
        ApiKeyHeaderKeySelector selector = new("X-Api-Key", "key:");
        DefaultHttpContext context = new();
        context.Request.Headers["X-Api-Key"] = "secret_token_123";

        string key = selector.GetKey(context);

        Assert.Equal("key:secret_token_123", key);
    }

    [Fact]
    public void ApiKeyHeaderKeySelector_WhenHeaderMissing_FallsBackToIpSelector() {
        ApiKeyHeaderKeySelector selector = new("X-Api-Key", "key:");
        DefaultHttpContext context = new() {
            Connection = { RemoteIpAddress = IPAddress.Parse("10.0.0.1") }
        };

        string key = selector.GetKey(context);

        Assert.Equal("anonymous_ip:10.0.0.1", key);
    }

    [Fact]
    public void UserClaimKeySelector_WithAuthenticatedUser_ReturnsClaimKey() {
        UserClaimKeySelector selector = new(ClaimTypes.NameIdentifier, "usr:");
        DefaultHttpContext context = new();
        ClaimsIdentity identity = new([new Claim(ClaimTypes.NameIdentifier, "user_999")], "TestAuth");
        context.User = new ClaimsPrincipal(identity);

        string key = selector.GetKey(context);

        Assert.Equal("usr:user_999", key);
    }

    [Fact]
    public void UserClaimKeySelector_WhenUnauthenticated_FallsBackToIpSelector() {
        UserClaimKeySelector selector = new(ClaimTypes.NameIdentifier, "usr:");
        DefaultHttpContext context = new() {
            Connection = { RemoteIpAddress = IPAddress.Parse("127.0.0.1") }
        };

        string key = selector.GetKey(context);

        Assert.Equal("anonymous_ip:127.0.0.1", key);
    }
}