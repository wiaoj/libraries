using System.Net;
using System.Net.Sockets;

namespace Wiaoj.Net.Tests.Unit;

[Trait("Category", "Unit")]
[Trait("Feature", "Net")]
[Trait("Component", "IPNetworkArithmetic")]
public sealed class IPNetworkArithmeticTests {
    [Theory]
    [InlineData("192.0.2.0/24", "192.0.2.64/26", "192.0.2.64/26")]
    [InlineData("2001:db8::/32", "2001:db8:abcd::/48", "2001:db8:abcd::/48")]
    [InlineData("::/0", "ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff/128", "ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff/128")]
    [InlineData("0.0.0.0/0", "255.255.255.255/32", "255.255.255.255/32")]
    [InlineData("192.0.2.128/25", "192.0.2.128/25", "192.0.2.128/25")]
    public void Nested_or_equal_networks_intersect_and_aggregate_exactly(string network, string other, string expected) {
        IPNetwork wide = IPNetwork.Parse(network);
        IPNetwork narrow = IPNetwork.Parse(other);

        Assert.True(wide.ContainsNetwork(narrow));
        Assert.True(narrow.Overlaps(wide));
        Assert.True(wide.TryIntersect(narrow, out IPNetwork intersection));
        Assert.Equal(IPNetwork.Parse(expected), intersection);
        Assert.True(narrow.TryIntersect(wide, out intersection));
        Assert.Equal(narrow, intersection);
        Assert.True(narrow.TryAggregate(wide, out IPNetwork aggregate));
        Assert.Equal(wide, aggregate);
    }

    [Theory]
    [InlineData("192.0.2.0/25", "192.0.2.128/25", "192.0.2.0/24")]
    [InlineData("2001:db8:0:0::/64", "2001:db8:0:1::/64", "2001:db8::/63")]
    [InlineData("0.0.0.0/1", "128.0.0.0/1", "0.0.0.0/0")]
    [InlineData("::/1", "8000::/1", "::/0")]
    [InlineData("255.255.255.254/32", "255.255.255.255/32", "255.255.255.254/31")]
    [InlineData("ffff:ffff:ffff:ffff:ffff:ffff:ffff:fffe/128", "ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff/128", "ffff:ffff:ffff:ffff:ffff:ffff:ffff:fffe/127")]
    public void Siblings_aggregate_without_a_gap_and_split_back(string first, string second, string expected) {
        IPNetwork lower = IPNetwork.Parse(first);
        IPNetwork upper = IPNetwork.Parse(second);
        IPNetwork parent = IPNetwork.Parse(expected);

        Assert.False(lower.Overlaps(upper));
        Assert.True(upper.TryAggregate(lower, out IPNetwork aggregate));
        Assert.Equal(parent, aggregate);
        Assert.True(parent.TrySplit(out IPNetwork child1, out IPNetwork child2));
        Assert.Equal(lower, child1);
        Assert.Equal(upper, child2);
    }

    [Theory]
    [InlineData("192.0.2.0/26", "192.0.2.128/26")]
    [InlineData("192.0.2.64/26", "192.0.2.128/25")]
    [InlineData("192.0.2.64/26", "192.0.2.128/26")]
    [InlineData("192.0.2.0/24", "::ffff:192.0.2.0/120")]
    [InlineData("0.0.0.0/0", "::/0")]
    [InlineData("2001:db8:1::/48", "2001:db8:3::/48")]
    public void Distinct_non_sibling_networks_cannot_be_joined(string first, string second) {
        IPNetwork left = IPNetwork.Parse(first);
        IPNetwork right = IPNetwork.Parse(second);
        Assert.False(left.ContainsNetwork(right));
        Assert.False(left.Overlaps(right));
        Assert.False(left.TryIntersect(right, out _));
        Assert.False(left.TryAggregate(right, out _));
    }

    [Theory]
    [InlineData("192.0.2.1/32")]
    [InlineData("2001:db8::1/128")]
    public void A_single_address_cannot_be_split(string value) {
        Assert.False(IPNetwork.Parse(value).TrySplit(out _, out _));
    }

    [Fact]
    public void Pairwise_diagnostics_are_unique_and_do_not_change_block_precedence() {
        IPNetwork allowed = IPNetwork.Parse("192.0.2.0/24");
        IPNetwork blocked = IPNetwork.Parse("192.0.2.64/26");
        IPNetwork ipv6 = IPNetwork.Parse("2001:db8::/32");
        OutboundNetworkPolicy policy = OutboundNetworkPolicy.PublicOnly with {
            AllowedNetworks = [allowed, ipv6, allowed],
            BlockedNetworks = [blocked, blocked, ipv6]
        };

        Assert.Collection(policy.FindNetworkConflicts(),
            conflict => Assert.Equal(new OutboundNetworkConflict(allowed, blocked, blocked), conflict),
            conflict => Assert.Equal(new OutboundNetworkConflict(ipv6, ipv6, ipv6), conflict));
        Assert.True(policy.IsAllowed(IPAddress.Parse("192.0.2.12")));
        Assert.False(policy.IsAllowed(IPAddress.Parse("192.0.2.66")));
        Assert.False(policy.IsAllowed(IPAddress.Parse("2001:db8::1")));
        Assert.Empty(OutboundNetworkPolicy.PublicOnly.FindNetworkConflicts());
    }

    [Fact]
    public void Explicit_ranges_include_both_ends_and_allow_a_point_intersection() {
        IPAddressRange first = IPAddressRange.Parse(" 192.0.2.4 - 192.0.2.10 ");
        IPAddressRange second = IPAddressRange.Parse("192.0.2.10-192.0.2.11");

        Assert.Equal("192.0.2.4-192.0.2.10", first.ToString());
        Assert.True(first.Contains(IPAddress.Parse("192.0.2.4")));
        Assert.True(first.Contains(IPAddress.Parse("192.0.2.10")));
        Assert.False(first.Contains(IPAddress.Parse("192.0.2.11")));
        Assert.False(first.Contains(IPAddress.Parse("::ffff:192.0.2.4")));
        Assert.True(first.TryIntersect(second, out IPAddressRange? intersection));
        Assert.Equal(IPAddressRange.Parse("192.0.2.10-192.0.2.10"), intersection);
        Assert.False(first.TryIntersect(IPAddressRange.Parse("192.0.2.11-192.0.2.12"), out _));
        Assert.False(first.TryIntersect(IPAddressRange.Parse("::-ffff::"), out _));
    }

    [Fact]
    public void Full_size_IPv6_range_handles_the_last_address_without_overflow() {
        IPAddressRange all = IPAddressRange.Parse("::-ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff");

        Assert.Equal(AddressFamily.InterNetworkV6, all.AddressFamily);
        Assert.Equal(IPAddress.IPv6Any, all.Start);
        Assert.True(all.Contains(all.End));
        Assert.False(all.Contains(IPAddress.Parse("fe80::1%2")));
        Assert.Equal(all, IPAddressRange.Parse(all.ToString()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("192.0.2.0/24")]
    [InlineData("192.0.2.2-192.0.2.1")]
    [InlineData("192.0.2.1-::ffff:192.0.2.2")]
    [InlineData("192.0.2.1-")]
    [InlineData("192.0.2.1-192.0.2.2-192.0.2.3")]
    [InlineData("192.0.2-192.0.2.2")]
    [InlineData("192.0.2.01-192.0.2.2")]
    [InlineData("fe80::1%0-fe80::2")]
    [InlineData("[2001:db8::1]-2001:db8::2")]
    public void Invalid_or_ambiguous_input_is_rejected(string text) {
        Assert.False(IPAddressRange.TryParse(text, out IPAddressRange? range));
        Assert.Null(range);
        Assert.Throws<FormatException>(() => IPAddressRange.Parse(text));
    }
}
