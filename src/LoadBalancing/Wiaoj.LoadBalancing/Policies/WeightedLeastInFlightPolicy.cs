using Wiaoj.LoadBalancing.Internal;

namespace Wiaoj.LoadBalancing.Policies;

/// <summary>Chooses the candidate with the smallest projected load per unit of weight.</summary>
/// <remarks>The score is (in-flight + 1) / weight. A pool with slow start uses effective weight. Equal scores use ordinal endpoint ID.</remarks>
public sealed class WeightedLeastInFlightPolicy<T> : ILoadBalancingPolicy<T>, IPreviewableLoadBalancingPolicy<T>, ISlowStartAwarePreviewPolicy<T> {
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

    IEndpointState<T>? ISlowStartAwarePolicy<T>.SelectWithEffectiveWeights(
        ReadOnlySpan<IEndpointState<T>> eligibleCandidates,
        in LoadBalancingContext context, EffectiveEndpointWeights<T> weights) =>
        SelectWithEffectiveWeights(eligibleCandidates, weights);

    bool ISlowStartAwarePreviewPolicy<T>.TryPreviewWithEffectiveWeights(
        ReadOnlySpan<IEndpointState<T>> eligibleCandidates,
        in LoadBalancingContext context, EffectiveEndpointWeights<T> weights, out IEndpointState<T>? selection) {
        selection = SelectWithEffectiveWeights(eligibleCandidates, weights);
        return true;
    }

    private static IEndpointState<T>? SelectWithEffectiveWeights(
        ReadOnlySpan<IEndpointState<T>> eligibleCandidates, EffectiveEndpointWeights<T> weights) {
        if(eligibleCandidates.IsEmpty)
            return null;

        var best = (EndpointRuntime<T>)eligibleCandidates[0];
        long bestProjected = (long)best.InFlight + 1;
        long bestWeight = weights.Get(best, out _);
        foreach(IEndpointState<T> candidate in eligibleCandidates[1..]) {
            var entry = (EndpointRuntime<T>)candidate;
            long projected = (long)entry.InFlight + 1;
            long weight = weights.Get(entry, out _);
            // The fixed-point scale can push these products beyond Int64.
            Int128 left = (Int128)projected * bestWeight;
            Int128 right = (Int128)bestProjected * weight;
            if(left < right || (left == right && entry.Id.CompareTo(best.Id) < 0)) {
                best = entry;
                bestProjected = projected;
                bestWeight = weight;
            }
        }
        return best;
    }
}
