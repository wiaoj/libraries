namespace Wiaoj.LoadBalancing;

/// <summary>States whether repeating one completed operation could duplicate an effect.</summary>
public enum LoadBalancingReplaySafety {
    /// <summary>The write outcome is unknown. Never replay this operation.</summary>
    Unknown = 0,

    /// <summary>The operation is known not to be safe to replay. Never retry it.</summary>
    NotReplayable = 1,

    /// <summary>Repeating the operation cannot duplicate its effect. A retry policy may retry it.</summary>
    ReplaySafe = 2
}
