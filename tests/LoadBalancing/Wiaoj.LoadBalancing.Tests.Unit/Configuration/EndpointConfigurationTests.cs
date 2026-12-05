using Wiaoj.LoadBalancing.Policies;
using Xunit;
using static Wiaoj.LoadBalancing.Tests.Unit.BalancerTestSupport;

namespace Wiaoj.LoadBalancing.Tests.Unit.Configuration;

[Trait("Category", "Configuration")]
public sealed class EndpointConfigurationTests {
    [Fact]
    public void Refresh_SharesAccountingOnlyForSameIdAndEndpoint() {
        EndpointPool<string> pool = new(
            [new(Id("a"), "first"), new(Id("b"), "second"), new(Id("c"), "third")]);
        var balancer = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());
        var least = new LoadBalancer<string>(pool, new LeastInFlightPolicy<string>());
        using ILoadBalancerLease<string> kept = Acquire(balancer);
        using ILoadBalancerLease<string> replaced = Acquire(balancer);
        using ILoadBalancerLease<string> renamed = Acquire(balancer);

        pool.UpdateEndpoints([
            new(Id("a"), "first", weight: 4),
            new(Id("b"), "replacement"),
            new(Id("new-c"), "third")]);

        Assert.Equal(4, pool.Endpoints[0].Weight);
        Assert.Equal(new[] { 1, 0, 0 }, pool.Endpoints.Select(endpoint => endpoint.InFlight));
        Assert.Equal(1, replaced.State.InFlight);
        Assert.Equal(1, renamed.State.InFlight);

        using ILoadBalancerLease<string> newBackend = Acquire(least);
        Assert.Equal(Id("b"), newBackend.EndpointId);
        kept.Dispose();
        replaced.Dispose();
        renamed.Dispose();
        Assert.Equal(new[] { 0, 1, 0 }, pool.Endpoints.Select(endpoint => endpoint.InFlight));
        newBackend.Dispose();
        Assert.All(pool.Endpoints, endpoint => Assert.Equal(0, endpoint.InFlight));
    }

    [Fact]
    public void DuplicateId_IsRejectedWithoutReplacingCurrentConfiguration() {
        EndpointDefinition<string>[] duplicates = [new(Id("a"), "one"), new(Id("a"), "two")];
        Assert.Throws<ArgumentException>(() => new LoadBalancer<string>(duplicates, new RoundRobinPolicy<string>()));

        EndpointPool<string> pool = new([new(Id("original"), "value")]);
        var balancer = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());
        Assert.Throws<ArgumentException>(() => pool.UpdateEndpoints(duplicates));
        using ILoadBalancerLease<string> lease = Acquire(balancer);
        Assert.Equal(Id("original"), lease.EndpointId);
    }

    [Fact]
    public void Refresh_EqualReplacementValueIsVisibleWithoutLosingActiveCount() {
        EndpointId id = Id("a");
        var before = new Backend("identity", "old configuration");
        var after = new Backend("identity", "new configuration");
        EndpointPool<Backend> pool = new([new(id, before)]);
        var balancer = new LoadBalancer<Backend>(pool, new RoundRobinPolicy<Backend>());

        Assert.True(balancer.TryAcquire(default, out var previous));
        using var previousLease = previous;
        pool.UpdateEndpoints([new(id, after)]);

        Assert.Same(after, Assert.Single(pool.Endpoints).Endpoint);
        Assert.Equal(1, Assert.Single(pool.Endpoints).InFlight);
        Assert.True(balancer.TryAcquire(default, out var current));
        using var currentLease = current;
        Assert.Same(after, currentLease.Endpoint);
        Assert.Same(before, previousLease.Endpoint);
        previousLease.Dispose();
        Assert.Equal(1, currentLease.State.InFlight);
        currentLease.Dispose();
        Assert.Equal(0, Assert.Single(pool.Endpoints).InFlight);
    }

    private sealed class Backend(string key, string configuration) : IEquatable<Backend> {
        public string Key { get; } = key;
        public string Configuration { get; } = configuration;
        public bool Equals(Backend? other) => other is not null && Key == other.Key;
        public override bool Equals(object? obj) => obj is Backend other && Equals(other);
        public override int GetHashCode() => Key.GetHashCode(StringComparison.Ordinal);
    }

    [Fact]
    public void InvalidEndpointDefinitions_AreRejected() {
        Assert.Equal("Id", Assert.ThrowsAny<ArgumentException>(() => new EndpointDefinition<string>(default, "value")).ParamName);
        Assert.Equal("Endpoint", Assert.ThrowsAny<ArgumentNullException>(() => new EndpointDefinition<string>(Id("id"), null!)).ParamName);
        Assert.Equal("Weight", Assert.ThrowsAny<ArgumentOutOfRangeException>(() => new EndpointDefinition<string>(Id("id"), "value", 0)).ParamName);
    }
}
