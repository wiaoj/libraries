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

/// <summary>A closed asynchronous admission decision: ownership of an endpoint lease, or a refusal.</summary>
public abstract class LoadBalancingAdmissionResult<TEndpoint> {
    private LoadBalancingAdmissionResult() { }

    /// <summary>The admission authority or the selected registration was unavailable.</summary>
    public static Rejected Unavailable { get; } = new(LoadBalancingAdmissionRejectionReason.Unavailable);

    /// <summary>No capacity became available for this operation.</summary>
    public static Rejected Busy { get; } = new(LoadBalancingAdmissionRejectionReason.Busy);

    /// <summary>There was no eligible endpoint.</summary>
    public static Rejected NoEligibleEndpoint { get; } = new(LoadBalancingAdmissionRejectionReason.NoEligibleEndpoint);

    /// <summary>Transfers ownership of the non-null lease to the receiver.</summary>
    public sealed class Granted : LoadBalancingAdmissionResult<TEndpoint> {
        /// <summary>Creates a grant carrying the lease its receiver must release.</summary>
        public Granted(IAsyncLoadBalancerLease<TEndpoint> lease) {
            Preca.ThrowIfNull(lease);
            Lease = lease;
        }

        /// <summary>The selected endpoint and owned capacity.</summary>
        public IAsyncLoadBalancerLease<TEndpoint> Lease { get; }
    }

    /// <summary>Refuses admission without transferring ownership of any lease.</summary>
    public sealed class Rejected : LoadBalancingAdmissionResult<TEndpoint> {
        /// <summary>Creates a refusal with a known rejection reason.</summary>
        public Rejected(LoadBalancingAdmissionRejectionReason reason) {
            Reason = reason is LoadBalancingAdmissionRejectionReason.Unavailable or
                LoadBalancingAdmissionRejectionReason.Busy or LoadBalancingAdmissionRejectionReason.NoEligibleEndpoint
                ? reason : throw new ArgumentOutOfRangeException(nameof(reason));
        }

        /// <summary>The reason admission did not succeed.</summary>
        public LoadBalancingAdmissionRejectionReason Reason { get; }
    }
}
