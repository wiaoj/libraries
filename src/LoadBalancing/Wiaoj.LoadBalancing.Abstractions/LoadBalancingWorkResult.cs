using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing;

/// <summary>A transport's completed operation value and optional real backend observation.</summary>
public readonly struct LoadBalancingWorkResult<TResult> {
    public LoadBalancingWorkResult(TResult value, EndpointObservation? observation = null,
        LoadBalancingReplaySafety replaySafety = LoadBalancingReplaySafety.Unknown) {
        Preca.ThrowIf(observation is not (null or EndpointObservation.Responded or EndpointObservation.BackendFailure),
            static () => new ArgumentOutOfRangeException(nameof(observation)));
        Preca.ThrowIf(replaySafety is not (LoadBalancingReplaySafety.Unknown or
                LoadBalancingReplaySafety.NotReplayable or LoadBalancingReplaySafety.ReplaySafe),
            static () => new ArgumentOutOfRangeException(nameof(replaySafety)));
        Value = value;
        Observation = observation;
        ReplaySafety = replaySafety;
    }

    public TResult Value { get; }
    public EndpointObservation? Observation { get; }

    /// <summary>Whether the completed operation may be attempted again. The default is never replay.</summary>
    public LoadBalancingReplaySafety ReplaySafety { get; }
}
