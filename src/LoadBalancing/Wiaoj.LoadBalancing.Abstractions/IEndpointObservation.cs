namespace Wiaoj.LoadBalancing;

/// <summary>Optional ability to report one real backend outcome to a reserved endpoint.</summary>
public interface IEndpointObservation {
    /// <summary>Records an outcome before releasing the lease. Returns false when signals are disabled or the observation is late.</summary>
    bool TryRecord(EndpointObservation outcome);
}

public enum EndpointObservation {
    Responded,
    BackendFailure
}

/// <summary>Optional latency signal supplied by a pool to policies that consume it.</summary>
public interface IEndpointLatencyState {
    /// <summary>Gets the estimated response-header latency, if a successful observation exists.</summary>
    bool TryGetLatency(out TimeSpan latency);
}
