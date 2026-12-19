namespace Wiaoj.LoadBalancing;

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
