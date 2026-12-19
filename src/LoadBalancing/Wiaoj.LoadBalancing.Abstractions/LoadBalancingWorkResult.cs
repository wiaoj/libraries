using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing;

/// <summary>A transport's completed operation value and optional real backend observation.</summary>
public readonly struct LoadBalancingWorkResult<TResult> {
    public LoadBalancingWorkResult(TResult value, EndpointObservation? observation = null) {
        Preca.ThrowIf(observation is not (null or EndpointObservation.Responded or EndpointObservation.BackendFailure),
            static () => new ArgumentOutOfRangeException(nameof(observation)));
        Value = value;
        Observation = observation;
    }

    public TResult Value { get; }
    public EndpointObservation? Observation { get; }
}
