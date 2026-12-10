using System.Collections.Immutable;
using Wiaoj.LoadBalancing.Policies;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.Unit.Acquisition;

public sealed class PublicLeaseApiTests {
    private static readonly EndpointId A = EndpointId.From("a");
    private static readonly EndpointId B = EndpointId.From("b");
    private static readonly EndpointId C = EndpointId.From("c");

    [Fact]
    public void ExclusionsArePerCallAndCombineWithCapacityAndCurrentMembership() {
        EndpointPool<string> pool = new([new(A, "first") { MaxInFlight = 1 }, new(B, "second") { MaxInFlight = 1 }]);
        ILoadBalancer<string> selector = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());
        ImmutableHashSet<EndpointId> excluded = ImmutableHashSet.Create(A);
        LoadBalancingContext context = new() { Excluded = excluded };
        Assert.True(selector.TryAcquire(context, out var selected));
        using(selected) {
            Assert.Equal(B, selected.EndpointId);
            Assert.False(selector.TryAcquire(context, out var saturated));
            Assert.Null(saturated);
            Assert.True(selector.TryAcquire(default, out var ordinary));
            using(ordinary)
                Assert.Equal(A, ordinary.EndpointId);
        }

        pool.UpdateEndpoints([new(A, "first"), new(C, "replacement")]);
        excluded = excluded.Add(B);
        context = new() { Excluded = excluded };
        Assert.True(selector.TryAcquire(context, out var replacement));
        using(replacement)
            Assert.Equal(C, replacement.EndpointId);
        Assert.All(pool.Endpoints, endpoint => Assert.Equal(0, endpoint.InFlight));
        Assert.Equal(2, excluded.Count);
    }

    [Fact]
    public void ExclusionsPreserveFiltersAndAdministrativeEligibility() {
        EndpointPool<string> pool = new([new(A, "first"), new(B, "second"), new(C, "disabled", isEnabled: false)]);
        ILoadBalancer<string> selector = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>(),
            new() { Filter = static (IEndpointState<string> candidate, in LoadBalancingContext _) => candidate.Id != B });
        Assert.False(selector.TryAcquire(new() { Excluded = ImmutableHashSet.Create(A) }, out var none));
        Assert.Null(none);
        Assert.True(selector.TryAcquire(new() { Excluded = ImmutableHashSet<EndpointId>.Empty }, out var allowed));
        using(allowed)
            Assert.Equal(A, allowed.EndpointId);
    }

    [Fact]
    public void AdvancingAnAttemptSetLeavesThePreviousContextSnapshotUnchanged() {
        ILoadBalancer<string> selector = new LoadBalancer<string>([new(A, "first"), new(B, "second")], new RoundRobinPolicy<string>());
        var attempted = ImmutableHashSet.Create(A);
        LoadBalancingContext previous = new() { Excluded = attempted };
        attempted = attempted.Add(B);
        LoadBalancingContext next = new() { Excluded = attempted };

        Assert.True(selector.TryAcquire(previous, out var lease));
        using(lease)
            Assert.Equal(B, lease.EndpointId);
        Assert.False(selector.TryAcquire(next, out var none));
        Assert.Null(none);
        Assert.Equal(A, Assert.Single(previous.Excluded!));
        Assert.Equal(2, attempted.Count);
    }

    [Fact]
    public void NullEmptyAndUnknownExclusionsLeaveOrdinarySelectionUnchanged() {
        ILoadBalancer<string> selector = new LoadBalancer<string>([new(A, "first")], new RoundRobinPolicy<string>());
        Assert.Null(default(LoadBalancingContext).Excluded);
        ImmutableHashSet<EndpointId>?[] sets = [null, ImmutableHashSet<EndpointId>.Empty, ImmutableHashSet.Create(B)];
        foreach(var set in sets) {
            Assert.True(selector.TryAcquire(new() { Excluded = set }, out var lease));
            using(lease)
                Assert.Equal(A, lease.EndpointId);
        }
    }

    [Fact]
    public void ObservationHelperPreservesSingleObservationAndReleaseRules() {
        EndpointPool<string> pool = new([new(A, "first")], new EndpointPoolOptions { TrackLatency = true });
        ILoadBalancer<string> selector = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());
        Assert.True(selector.TryAcquire(default, out var lease));
        using(lease) {
            Assert.True(lease.TryRecordObservation(EndpointObservation.Responded));
            Assert.False(lease.TryRecordObservation(EndpointObservation.BackendFailure));
        }
        Assert.False(lease.TryRecordObservation(EndpointObservation.Responded));
        Assert.True(selector.TryAcquire(default, out var next));
        using(next) {
            next.Complete();
            Assert.False(next.TryRecordObservation(EndpointObservation.Responded));
        }
    }

    [Fact]
    public void ObservationHelperSupportsOptionalCustomLeases() {
        using var unsupported = new PlainLease();
        Assert.False(unsupported.TryRecordObservation(EndpointObservation.Responded));
        using var observer = new ObservingLease();
        Assert.True(observer.TryRecordObservation(EndpointObservation.BackendFailure));
        Assert.Equal(1, observer.Calls);
        Assert.Equal(EndpointObservation.BackendFailure, observer.Last);
        observer.Accept = false;
        Assert.False(observer.TryRecordObservation(EndpointObservation.Responded));
        Assert.Equal(2, observer.Calls);
        Assert.Throws<ArgumentNullException>(() => ((ILoadBalancerLease<string>)null!).TryRecordObservation(EndpointObservation.Responded));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(99)]
    public void ObservationHelperRejectsInvalidValuesBeforeCallingCustomObservers(int value) {
        EndpointObservation invalid = (EndpointObservation)value;
        using var unsupported = new PlainLease();
        Assert.Equal("observation", Assert.Throws<ArgumentOutOfRangeException>(() =>
            unsupported.TryRecordObservation(invalid)).ParamName);
        using var observer = new ObservingLease();
        Assert.Equal("observation", Assert.Throws<ArgumentOutOfRangeException>(() =>
            observer.TryRecordObservation(invalid)).ParamName);
        Assert.Equal(0, observer.Calls);

        Assert.True(observer.TryRecordObservation(EndpointObservation.Responded));
        Assert.True(observer.TryRecordObservation(EndpointObservation.BackendFailure));
        Assert.Equal(2, observer.Calls);
        Assert.Equal(EndpointObservation.BackendFailure, observer.Last);
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(99, false)]
    [InlineData(-1, true)]
    [InlineData(99, true)]
    public void ObservationHelperRejectsInvalidValuesBeforeBuiltInLeaseState(int value, bool tracksObservations) {
        EndpointPool<string> pool = new([new(A, "first")], new EndpointPoolOptions { TrackLatency = tracksObservations });
        ILoadBalancer<string> selector = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());
        Assert.True(selector.TryAcquire(default, out var lease));
        using(lease) {
            Assert.Equal("observation", Assert.Throws<ArgumentOutOfRangeException>(() =>
                lease.TryRecordObservation((EndpointObservation)value)).ParamName);
            Assert.Equal("outcome", Assert.Throws<ArgumentOutOfRangeException>(() =>
                ((IEndpointObservation)lease).TryRecord((EndpointObservation)value)).ParamName);
            Assert.Equal(1, Assert.Single(pool.Endpoints).InFlight);
            Assert.Equal(tracksObservations, lease.TryRecordObservation(EndpointObservation.Responded));
        }
        Assert.Equal("observation", Assert.Throws<ArgumentOutOfRangeException>(() =>
            lease.TryRecordObservation((EndpointObservation)value)).ParamName);
        Assert.Equal(0, Assert.Single(pool.Endpoints).InFlight);
    }

    [Theory]
    [InlineData(EndpointObservation.Responded)]
    [InlineData(EndpointObservation.BackendFailure)]
    public void ObservationHelperAcceptsBothDefinedValuesForBuiltInLeases(EndpointObservation observation) {
        EndpointPool<string> pool = new([new(A, "first")], new EndpointPoolOptions { TrackLatency = true });
        ILoadBalancer<string> selector = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());
        Assert.True(selector.TryAcquire(default, out var lease));
        using(lease)
            Assert.True(lease.TryRecordObservation(observation));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(99)]
    [InlineData((int)EndpointObservation.Responded)]
    [InlineData((int)EndpointObservation.BackendFailure)]
    public void ObservationHelperValidatesNullLeaseBeforeObservation(int value) {
        Assert.Equal("lease", Assert.Throws<ArgumentNullException>(() =>
            ((ILoadBalancerLease<string>)null!).TryRecordObservation((EndpointObservation)value)).ParamName);
    }

    private class PlainLease : ILoadBalancerLease<string> {
        public EndpointId EndpointId => A;
        public string Endpoint => "custom";
        public IEndpointState<string> State => throw new NotSupportedException();
        public TimeSpan Complete() => TimeSpan.Zero;
        public void Dispose() { }
    }

    private sealed class ObservingLease : PlainLease, IEndpointObservation {
        public int Calls { get; private set; }
        public EndpointObservation Last { get; private set; }
        public bool Accept { get; set; } = true;
        public bool TryRecord(EndpointObservation outcome) { Calls++; Last = outcome; return Accept; }
    }
}
