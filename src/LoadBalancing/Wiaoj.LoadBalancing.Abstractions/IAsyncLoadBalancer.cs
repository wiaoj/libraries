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

/// <summary>The possible reasons an endpoint lease was not granted.</summary>
public enum LoadBalancingAdmissionRejectionReason {
    Unavailable,
    Busy,
    NoEligibleEndpoint
}

/// <summary>A C# union containing an owned endpoint lease or a refusal reason.</summary>
/// <remarks>The default value is not a decision. A selector must return one of the two cases.</remarks>
public readonly union LoadBalancingAdmissionResult<TEndpoint>(
    LoadBalancingAdmissionGranted<TEndpoint>, LoadBalancingAdmissionRejected) {
    /// <summary>The admission authority or the selected registration was unavailable.</summary>
    public static LoadBalancingAdmissionRejected Unavailable { get; } = new(LoadBalancingAdmissionRejectionReason.Unavailable);

    /// <summary>No capacity became available for this operation.</summary>
    public static LoadBalancingAdmissionRejected Busy { get; } = new(LoadBalancingAdmissionRejectionReason.Busy);

    /// <summary>There was no eligible endpoint.</summary>
    public static LoadBalancingAdmissionRejected NoEligibleEndpoint { get; } = new(LoadBalancingAdmissionRejectionReason.NoEligibleEndpoint);
}

/// <summary>Transfers ownership of the non-null lease to the receiver.</summary>
public sealed class LoadBalancingAdmissionGranted<TEndpoint> {
    /// <summary>Creates a grant carrying the lease its receiver must release.</summary>
    public LoadBalancingAdmissionGranted(IAsyncLoadBalancerLease<TEndpoint> lease) {
        Preca.ThrowIfNull(lease);
        Lease = lease;
    }

    /// <summary>The selected endpoint and owned capacity.</summary>
    public IAsyncLoadBalancerLease<TEndpoint> Lease { get; }
}

/// <summary>Refuses admission without transferring ownership of any lease.</summary>
public sealed class LoadBalancingAdmissionRejected {
    /// <summary>Creates a refusal with a known rejection reason.</summary>
    public LoadBalancingAdmissionRejected(LoadBalancingAdmissionRejectionReason reason) {
        Reason = reason is LoadBalancingAdmissionRejectionReason.Unavailable or
            LoadBalancingAdmissionRejectionReason.Busy or LoadBalancingAdmissionRejectionReason.NoEligibleEndpoint
            ? reason : throw new ArgumentOutOfRangeException(nameof(reason));
    }

    /// <summary>The reason admission did not succeed.</summary>
    public LoadBalancingAdmissionRejectionReason Reason { get; }
}
