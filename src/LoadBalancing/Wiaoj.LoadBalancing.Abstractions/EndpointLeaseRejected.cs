namespace Wiaoj.LoadBalancing;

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
