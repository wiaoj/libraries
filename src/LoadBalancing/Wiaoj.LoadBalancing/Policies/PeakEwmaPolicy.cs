using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing.Policies;

/// <summary>Minimizes estimated response-header latency multiplied by the number of leases after admission.</summary>
/// <remarks>Enable latency tracking on the endpoint pool to supply observations.</remarks>
public sealed class PeakEwmaPolicy<T> : ILoadBalancingPolicy<T>, IPreviewableLoadBalancingPolicy<T> {
    private readonly TimeSpan _noHistory;

    public PeakEwmaPolicy() : this(TimeSpan.FromMilliseconds(100)) {
    }

    public PeakEwmaPolicy(TimeSpan noHistoryLatency) {
        Preca.ThrowIfLessThanOrEqualTo(noHistoryLatency.Ticks, 0L, nameof(noHistoryLatency));
        _noHistory = noHistoryLatency;
    }

    public string Name => "PeakEwma";

    public IEndpointState<T>? Select(
        ReadOnlySpan<IEndpointState<T>> eligibleCandidates,
        in LoadBalancingContext context) {
        IEndpointState<T>? best = null;
        double bestScore = double.PositiveInfinity;
        foreach(IEndpointState<T> candidate in eligibleCandidates) {
            TimeSpan latency = candidate is IEndpointLatencyState state && state.TryGetLatency(out var estimate)
                ? estimate : _noHistory;
            double score = latency.Ticks * (candidate.InFlight + 1d);
            if(best is null || score < bestScore || (score == bestScore && candidate.Id.CompareTo(best.Id) < 0)) {
                best = candidate;
                bestScore = score;
            }
        }

        return best;
    }

    public bool TryPreview(
        ReadOnlySpan<IEndpointState<T>> eligibleCandidates,
        in LoadBalancingContext context,
        out IEndpointState<T>? selection) {
        selection = Select(eligibleCandidates, in context);
        return true;
    }
}
