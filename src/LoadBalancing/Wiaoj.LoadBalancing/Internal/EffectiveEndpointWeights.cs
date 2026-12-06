namespace Wiaoj.LoadBalancing.Internal;

// The pool passes its original accounting-backed candidates and one clock reading per decision.
internal readonly struct EffectiveEndpointWeights<T>(long timestamp) {
    private const int Scale = 1024;

    internal long Get(EndpointRuntime<T> entry, out long phase) {
        EndpointSignals signals = entry.Accounting.Signals ??
            throw new InvalidOperationException("A slow-start candidate must track endpoint signals.");
        double fraction = signals.GetSlowStartFraction(timestamp, out phase);
        // Fixed point preserves fractional influence even for a configured weight of one.
        return Math.Max(1, (long)Math.Round((long)entry.Weight * Scale * fraction));
    }
}

internal interface ISlowStartAwarePolicy<T> {
    IEndpointState<T>? SelectWithEffectiveWeights(
        ReadOnlySpan<IEndpointState<T>> eligibleCandidates,
        in LoadBalancingContext context, EffectiveEndpointWeights<T> weights);
}

internal interface ISlowStartAwarePreviewPolicy<T> : ISlowStartAwarePolicy<T> {
    bool TryPreviewWithEffectiveWeights(
        ReadOnlySpan<IEndpointState<T>> eligibleCandidates,
        in LoadBalancingContext context, EffectiveEndpointWeights<T> weights, out IEndpointState<T>? selection);
}
