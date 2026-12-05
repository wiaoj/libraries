namespace Wiaoj.LoadBalancing.Policies;

/// <summary>Chooses the candidate with the smallest projected load per unit of weight.</summary>
/// <remarks>The score is (in-flight + 1) / weight. Equal scores use ordinal endpoint ID.</remarks>
public sealed class WeightedLeastInFlightPolicy<T> : ILoadBalancingPolicy<T>, IPreviewableLoadBalancingPolicy<T> {
    public string Name => "WeightedLeastInFlight";

    public IEndpointState<T>? Select(
        ReadOnlySpan<IEndpointState<T>> eligibleCandidates,
        in LoadBalancingContext context) {
        if(eligibleCandidates.IsEmpty)
            return null;

        IEndpointState<T> best = eligibleCandidates[0];
        long bestProjected = (long)best.InFlight + 1;
        foreach(IEndpointState<T> candidate in eligibleCandidates[1..]) {
            long projected = (long)candidate.InFlight + 1;
            // Both products fit in Int64 even at the maximum Int32 input.
            long left = projected * best.Weight;
            long right = bestProjected * candidate.Weight;
            if(left < right || (left == right && candidate.Id.CompareTo(best.Id) < 0)) {
                best = candidate;
                bestProjected = projected;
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
