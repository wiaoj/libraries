namespace Wiaoj.LoadBalancing.Http;

/// <summary>A load-balanced HTTP attempt ended without a completed work value.</summary>
/// <remarks>
/// <see cref="Status"/> distinguishes an expired total deadline from an admission denial.
/// <see cref="AdmissionDenial"/> carries the selector's reason only for a denial.
/// </remarks>
public sealed class LoadBalancingHttpExecutionException : HttpRequestException {
    /// <summary>Creates an exception for a non-completed executor outcome.</summary>
    public LoadBalancingHttpExecutionException(LoadBalancingExecutionStatus status,
        EndpointLeaseRejectionReason? admissionDenial, string message, Exception? innerException = null)
        : base(message, innerException) {
        Status = status;
        AdmissionDenial = admissionDenial;
    }

    /// <summary>The executor outcome that ended the attempt.</summary>
    public LoadBalancingExecutionStatus Status { get; }

    /// <summary>The admission denial reason, or null when the deadline expired.</summary>
    public EndpointLeaseRejectionReason? AdmissionDenial { get; }
}
