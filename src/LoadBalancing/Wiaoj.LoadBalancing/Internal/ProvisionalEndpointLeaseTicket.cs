namespace Wiaoj.LoadBalancing.Internal;

// A provisional local lease has not yet been transferred to a caller. This ticket
// carries the exact eligibility state observed when that lease was reserved.
internal sealed class ProvisionalEndpointLeaseTicket<T> {
    public EndpointRuntime<T>? Runtime { get; private set; }
    public long AdministrativeGeneration { get; private set; }
    public EndpointObservationToken Observation { get; private set; }
    public long ReadinessRevision { get; private set; }

    public void Capture(EndpointRuntime<T> runtime, EndpointObservationToken observation, long readinessRevision) {
        Runtime = runtime;
        AdministrativeGeneration = runtime.Accounting.AdmissionGeneration;
        Observation = observation;
        ReadinessRevision = readinessRevision;
    }
}
