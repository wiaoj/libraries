using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing;

/// <summary>Optional asynchronous selection and capacity admission; separate from the synchronous selector.</summary>
public interface IAsyncLoadBalancer<TEndpoint> {
    /// <summary>Admits one operation and returns its owned endpoint lease, or a typed non-grant.</summary>
    /// <remarks>
    /// Cancellation propagates separately. A caller owns and must release a returned lease even if the token
    /// has been canceled. Request quota and circuit decisions do not belong to this contract.
    /// </remarks>
    ValueTask<EndpointLeaseResult<TEndpoint>> AcquireAsync(
        LoadBalancingContext context, LoadBalancingAttemptId attemptId, CancellationToken cancellationToken = default);
}

/// <summary>A selected endpoint and the capacity held until its operation settles.</summary>
public interface IAsyncLoadBalancerLease<out TEndpoint> : IAsyncDisposable {
    EndpointId EndpointId { get; }
    TEndpoint Endpoint { get; }
}

/// <summary>The possible reasons an endpoint lease was not granted.</summary>
public enum EndpointLeaseRejectionReason {
    Unavailable,
    Busy,
    NoEligibleEndpoint
}

/// <summary>A C# union containing an owned endpoint lease or a refusal reason.</summary>
/// <remarks>The default value is not a decision. A selector must return one of the two cases.</remarks>
public readonly union EndpointLeaseResult<TEndpoint>(
    EndpointLeaseGranted<TEndpoint>, EndpointLeaseRejected) {
    /// <summary>The admission authority or the selected registration was unavailable.</summary>
    public static EndpointLeaseRejected Unavailable { get; } = new(EndpointLeaseRejectionReason.Unavailable);

    /// <summary>No capacity became available for this operation.</summary>
    public static EndpointLeaseRejected Busy { get; } = new(EndpointLeaseRejectionReason.Busy);

    /// <summary>There was no eligible endpoint.</summary>
    public static EndpointLeaseRejected NoEligibleEndpoint { get; } = new(EndpointLeaseRejectionReason.NoEligibleEndpoint);
}

/// <summary>Transfers ownership of the non-null lease to the receiver.</summary>
public sealed class EndpointLeaseGranted<TEndpoint> {
    /// <summary>Creates a grant carrying the lease its receiver must release.</summary>
    public EndpointLeaseGranted(IAsyncLoadBalancerLease<TEndpoint> lease) {
        Preca.ThrowIfNull(lease);
        Lease = lease;
    }

    /// <summary>The selected endpoint and owned capacity.</summary>
    public IAsyncLoadBalancerLease<TEndpoint> Lease { get; }
}

/// <summary>Refuses admission without transferring ownership of any lease.</summary>
public sealed class EndpointLeaseRejected {
    /// <summary>Creates a refusal with a known rejection reason.</summary>
    public EndpointLeaseRejected(EndpointLeaseRejectionReason reason) {
        Reason = reason is EndpointLeaseRejectionReason.Unavailable or
            EndpointLeaseRejectionReason.Busy or EndpointLeaseRejectionReason.NoEligibleEndpoint
            ? reason : throw new ArgumentOutOfRangeException(nameof(reason));
    }

    /// <summary>The reason admission did not succeed.</summary>
    public EndpointLeaseRejectionReason Reason { get; }
}
