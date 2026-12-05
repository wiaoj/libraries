using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing;

/// <summary>Per-selector admission and lease timing options.</summary>
public sealed class LoadBalancerOptions<T> {
    internal static LoadBalancerOptions<T> Default { get; } = new();

    /// <summary>Optionally restricts which of the pool's enabled backends this selector can reserve.</summary>
    public EndpointFilter<T>? Filter { get; init; }

    /// <summary>The thread-safe clock used to measure elapsed time on manually completed leases.</summary>
    public TimeProvider TimeProvider {
        get;
        init {
            Preca.ThrowIfNull(value, nameof(TimeProvider));
            field = value;
        }
    } = TimeProvider.System;
}
