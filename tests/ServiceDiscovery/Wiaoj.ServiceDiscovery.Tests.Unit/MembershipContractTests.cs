using Xunit;

namespace Wiaoj.ServiceDiscovery.Tests.Unit;

public sealed class MembershipContractTests {
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;
    private static readonly DateTimeOffset Deadline = Now.AddSeconds(30);

    [Fact]
    public void ObservationIsDetachedFromSourceAndReplacesRatherThanAppending() {
        var first = new ServiceEndpoint("FOO.local", 443);
        var second = new ServiceEndpoint("192.0.2.1", 8443);
        List<ServiceEndpoint> source = [first];
        var before = EndpointSnapshot.Complete("opaque/9z", Now, Deadline, source);
        source[0] = second;
        var after = EndpointSnapshot.Complete("opaque/1a", Now, Deadline, source);
        Assert.Equal(first, Assert.Single(before.Endpoints));
        Assert.Equal(second, Assert.Single(after.Endpoints));
        Assert.Equal("opaque/1a", after.Revision);
    }

    [Fact]
    public void AuthoritativeEmptyIsNotWithdrawal() {
        var empty = EndpointSnapshot.Complete("opaque", Now, Deadline, []);
        var unavailable = EndpointSnapshot.Withdrawn(Now);
        Assert.Empty(empty.Endpoints);
        Assert.Empty(unavailable.Endpoints);
        Assert.False(empty.IsWithdrawn);
        Assert.True(empty.IsFreshAt(Now));
        Assert.True(unavailable.IsWithdrawn);
        Assert.Null(unavailable.Revision);
        Assert.False(unavailable.IsFreshAt(Now));
    }

    [Fact]
    public void FreshnessUsesAnInclusiveStartAndExclusiveExpiry() {
        var snapshot = EndpointSnapshot.Complete("revision", Now, Deadline, []);
        Assert.False(snapshot.IsFreshAt(Now.AddTicks(-1)));
        Assert.True(snapshot.IsFreshAt(Now));
        Assert.True(snapshot.IsFreshAt(Deadline.AddTicks(-1)));
        Assert.False(snapshot.IsFreshAt(Deadline));
        Assert.False(snapshot.IsFreshAt(Deadline.AddTicks(1)));
    }

    [Theory]
    [InlineData("NODE.Example", "node.example")]
    [InlineData("node.", "node.")]
    [InlineData("2001:0db8:0:0:0:0:0:1", "2001:db8::1")]
    [InlineData("192.0.2.32", "192.0.2.32")]
    public void EndpointIsCanonicalHostAndPort(string host, string canonical) {
        var endpoint = new ServiceEndpoint(host, 8443);
        Assert.Equal(canonical, endpoint.Host);
        Assert.Equal(new ServiceEndpoint(canonical, 8443), endpoint);
        Assert.NotEqual(new ServiceEndpoint(canonical, 443), endpoint);
        Assert.NotEqual(new ServiceEndpoint("node", 443), new ServiceEndpoint("node.", 443));
    }

    [Theory]
    [InlineData("")]
    [InlineData("http://worker")]
    [InlineData("worker:80")]
    [InlineData("worker@host")]
    [InlineData("worker..")]
    [InlineData("-worker")]
    [InlineData("a-.b")]
    [InlineData("[::1]")]
    [InlineData("fe80::1%3")]
    [InlineData("0x7f000001")]
    [InlineData("127.1")]
    [InlineData("127.00.0.1")]
    [InlineData("1.1.1.256")]
    public void RejectsInvalidOrAmbiguousHosts(string host) =>
        Assert.ThrowsAny<ArgumentException>(() => new ServiceEndpoint(host, 443));

    [Theory]
    [InlineData(0)]
    [InlineData(65536)]
    public void RejectsInvalidPort(int port) =>
        Assert.ThrowsAny<ArgumentOutOfRangeException>(() => new ServiceEndpoint("worker", port));

    [Fact]
    public void RejectsDuplicateAndIncompleteObservations() {
        var a = new ServiceEndpoint("Worker", 443);
        var b = new ServiceEndpoint("worker", 443);
        Assert.ThrowsAny<ArgumentException>(() => EndpointSnapshot.Complete("r", Now, Deadline, [a, b]));
        Assert.ThrowsAny<ArgumentNullException>(() => EndpointSnapshot.Complete("r", Now, Deadline, [a, null!]));
        Assert.ThrowsAny<ArgumentNullException>(() => EndpointSnapshot.Complete("r", Now, Deadline, null!));
        Assert.ThrowsAny<ArgumentException>(() => EndpointSnapshot.Complete(" ", Now, Deadline, []));
        Assert.ThrowsAny<ArgumentOutOfRangeException>(() => EndpointSnapshot.Complete("r", Now, Now, []));
        Assert.ThrowsAny<ArgumentOutOfRangeException>(() => EndpointSnapshot.Complete("r", Now, Now.AddTicks(-1), []));
    }
}
