namespace Wiaoj.LoadBalancing;

/// <summary>The possible reasons an endpoint lease was not granted.</summary>
public enum EndpointLeaseRejectionReason {
    Unavailable,
    Busy,
    NoEligibleEndpoint
}
