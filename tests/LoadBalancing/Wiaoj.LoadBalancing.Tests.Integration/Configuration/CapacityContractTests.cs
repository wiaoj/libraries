using System.Diagnostics.CodeAnalysis;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.Integration.Configuration;

[Trait("Category", "Configuration")]
public sealed class CapacityContractTests {
    [Fact]
    public void RequestCarriesExplicitPoolEndpointAndAttemptIdentity() {
        LoadBalancingPoolId poolId = new("payments");
        LoadBalancingAttemptId attemptId = new("request-22");
        EndpointId endpointId = EndpointId.From("primary");
        var request = new LoadBalancingCapacityRequest(poolId, endpointId, attemptId);

        Assert.Equal(new LoadBalancingPoolId("payments"), request.PoolId);
        Assert.NotEqual(new LoadBalancingPoolId("Payments"), request.PoolId);
        Assert.Equal(new LoadBalancingAttemptId("request-22"), request.AttemptId);
        Assert.Equal(endpointId, request.EndpointId);
        Assert.ThrowsAny<ArgumentException>(() => new LoadBalancingPoolId(" "));
        Assert.ThrowsAny<ArgumentException>(() => new LoadBalancingAttemptId(""));
        Assert.Equal("endpointId", Assert.ThrowsAny<ArgumentException>(
            () => new LoadBalancingCapacityRequest(poolId, default, attemptId)).ParamName);
        Assert.Equal("poolId", Assert.ThrowsAny<ArgumentNullException>(
            () => new LoadBalancingCapacityRequest(null!, endpointId, attemptId)).ParamName);
        Assert.Equal("attemptId", Assert.ThrowsAny<ArgumentNullException>(
            () => new LoadBalancingCapacityRequest(poolId, endpointId, null!)).ParamName);
    }

    [Fact]
    public void PoolAndEndpointBusyNeverTransferCapacityAndAreDistinctFromUnavailable() {
        var pool = LoadBalancingCapacityResult.PoolBusy;
        var endpoint = LoadBalancingCapacityResult.EndpointBusy;
        var unavailable = LoadBalancingCapacityResult.Unavailable;

        Assert.Equal(LoadBalancingCapacityStatus.Busy, pool.Status);
        Assert.Equal(LoadBalancingCapacityBusyScope.Pool, pool.BusyScope);
        Assert.Equal(LoadBalancingCapacityStatus.Busy, endpoint.Status);
        Assert.Equal(LoadBalancingCapacityBusyScope.Endpoint, endpoint.BusyScope);
        Assert.Equal(LoadBalancingCapacityStatus.Unavailable, unavailable.Status);
        Assert.Null(unavailable.BusyScope);
        foreach(var result in new[] { pool, endpoint, unavailable }) {
            Assert.False(result.TryGetReservation(out var reservation));
            Assert.Null(reservation);
        }
        Assert.ThrowsAny<ArgumentNullException>(() => LoadBalancingCapacityResult.Granted(null!));
    }

    [Fact]
    public async Task OnlyGrantedResultsTransferTheExactOwnedLease() {
        var owner = new Lease();
        var capacity = LoadBalancingCapacityResult.Granted(owner);
        Assert.Equal(LoadBalancingCapacityStatus.Granted, capacity.Status);
        Assert.Null(capacity.BusyScope);
        Assert.True(capacity.TryGetReservation(out var reservation));
        Assert.Same(owner, reservation);

        LoadBalancingAdmissionResult<string> admission = new LoadBalancingAdmissionResult<string>.Granted(owner);
        var lease = Assert.IsType<LoadBalancingAdmissionResult<string>.Granted>(admission).Lease;
        Assert.Same(owner, lease);
        Assert.Equal("worker", lease.Endpoint);
        Assert.Equal(0, owner.Releases);
        await lease.DisposeAsync();
        Assert.Equal(1, owner.Releases);

        Assert.ThrowsAny<ArgumentNullException>(() => new LoadBalancingAdmissionResult<string>.Granted(null!));
    }

    [Fact]
    public void RefusalsExposeOnlyTheirTypedReasons() {
        Assert.Equal(LoadBalancingAdmissionRejectionReason.Unavailable, LoadBalancingAdmissionResult<string>.Unavailable.Reason);
        Assert.Equal(LoadBalancingAdmissionRejectionReason.Busy, LoadBalancingAdmissionResult<string>.Busy.Reason);
        Assert.Equal(LoadBalancingAdmissionRejectionReason.NoEligibleEndpoint, LoadBalancingAdmissionResult<string>.NoEligibleEndpoint.Reason);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new LoadBalancingAdmissionResult<string>.Rejected((LoadBalancingAdmissionRejectionReason)99));
    }

    [Fact]
    public void ExistingSynchronousSelectorsNeedNoNewInterfaceMembers() {
        ILoadBalancer<string> selector = new LegacySelector();
        Assert.False(selector.TryAcquire(default, out var lease));
        Assert.Null(lease);
        Assert.False(selector is IAsyncLoadBalancer<string>);
    }

    private sealed class Lease : IAsyncLoadBalancerLease<string> {
        public int Releases { get; private set; }
        public EndpointId EndpointId { get; } = EndpointId.From("primary");
        public string Endpoint => "worker";
        public ValueTask DisposeAsync() {
            Releases++;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class LegacySelector : ILoadBalancer<string> {
        public string PolicyName => "legacy";
        public bool TryAcquire(in LoadBalancingContext context, [NotNullWhen(true)] out ILoadBalancerLease<string>? lease) {
            lease = null;
            return false;
        }
    }
}
