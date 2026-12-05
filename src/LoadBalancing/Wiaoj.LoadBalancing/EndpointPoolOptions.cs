using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing;

public sealed class EndpointPoolOptions {
    internal static EndpointPoolOptions Default { get; } = new();

    /// <summary>Enables passive health cooldowns. An absent setting leaves admission unchanged.</summary>
    public PassiveHealthOptions? PassiveHealth { get; init; }

    /// <summary>Requires a successful active readiness check before admitting a backend.</summary>
    public bool RequireActiveReadiness { get; init; }

    /// <summary>Enables relative weight warm-up for Smooth Weighted Round Robin and Weighted Least In Flight; disabled when absent.</summary>
    public SlowStartOptions? SlowStart { get; init; }

    /// <summary>Records successful response-header latency for latency-aware policies.</summary>
    public bool TrackLatency { get; init; }

    /// <summary>Half-life of the previous peak above the latest latency sample.</summary>
    public TimeSpan LatencyHalfLife {
        get;
        init {
            Preca.ThrowIfLessThanOrEqualTo(value.Ticks, 0L, nameof(LatencyHalfLife));
            field = value;
        }
    } = TimeSpan.FromSeconds(10);

    /// <summary>The thread-safe clock used for cooldowns, slow start, and latency observations.</summary>
    public TimeProvider TimeProvider {
        get;
        init {
            Preca.ThrowIfNull(value);
            field = value;
        }
    } = TimeProvider.System;
}
