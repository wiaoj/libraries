using System.Diagnostics.CodeAnalysis;
using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing;

/// <summary>Optional asynchronous selection and capacity admission; separate from the synchronous selector.</summary>
public interface IAsyncLoadBalancer<TEndpoint> {
    /// <summary>Admits one operation and returns its owned endpoint lease, or a typed non-grant.</summary>
    /// <remarks>
    /// Cancellation propagates separately. A caller owns and must release a returned lease even if the token
    /// has been canceled. Request quota and circuit decisions do not belong to this contract.
    /// </remarks>
    ValueTask<LoadBalancingAdmissionResult<TEndpoint>> AcquireAsync(
        LoadBalancingContext context, LoadBalancingAttemptId attemptId, CancellationToken cancellationToken = default);
}

/// <summary>A selected endpoint and the capacity held until its operation settles.</summary>
public interface IAsyncLoadBalancerLease<out TEndpoint> : IAsyncDisposable {
    EndpointId EndpointId { get; }
    TEndpoint Endpoint { get; }
}

public enum LoadBalancingAdmissionStatus {
    Unavailable,
    Busy,
    NoEligibleEndpoint,
    Granted
}

/// <summary>An asynchronous admission decision. Only a grant carries an endpoint lease.</summary>
public sealed class LoadBalancingAdmissionResult<TEndpoint> {
    private LoadBalancingAdmissionResult(LoadBalancingAdmissionStatus status, IAsyncLoadBalancerLease<TEndpoint>? lease = null) {
        Status = status;
        Lease = lease;
    }

    public static LoadBalancingAdmissionResult<TEndpoint> Unavailable { get; } = new(LoadBalancingAdmissionStatus.Unavailable);
    public static LoadBalancingAdmissionResult<TEndpoint> Busy { get; } = new(LoadBalancingAdmissionStatus.Busy);
    public static LoadBalancingAdmissionResult<TEndpoint> NoEligibleEndpoint { get; } = new(LoadBalancingAdmissionStatus.NoEligibleEndpoint);

    public static LoadBalancingAdmissionResult<TEndpoint> Granted(IAsyncLoadBalancerLease<TEndpoint> lease) {
        Preca.ThrowIfNull(lease);
        return new(LoadBalancingAdmissionStatus.Granted, lease);
    }

    public LoadBalancingAdmissionStatus Status { get; }
    public IAsyncLoadBalancerLease<TEndpoint>? Lease { get; }

    public bool TryGetLease([NotNullWhen(true)] out IAsyncLoadBalancerLease<TEndpoint>? lease) {
        lease = Lease;
        return lease is not null;
    }
}
