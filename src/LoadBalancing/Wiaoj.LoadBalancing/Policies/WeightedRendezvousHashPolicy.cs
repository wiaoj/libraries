using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing.Policies;

/// <summary>Uses weighted rendezvous hashing to select an endpoint for a non-blank session key.</summary>
/// <remarks>
/// Chooses the minimum exponential score, -log(U) / weight, with ordinal endpoint ID breaking ties.
/// Requests with a blank or missing key use round robin unless a different fallback is supplied.
/// This policy is opt-in; assignments need not match those of unweighted rendezvous.
/// </remarks>
public sealed class WeightedRendezvousHashPolicy<T> : ILoadBalancingPolicy<T>, IPreviewableLoadBalancingPolicy<T> {
    private readonly ILoadBalancingPolicy<T> _fallback;

    public WeightedRendezvousHashPolicy() : this(new RoundRobinPolicy<T>()) {
    }

    public WeightedRendezvousHashPolicy(ILoadBalancingPolicy<T> fallback) {
        Preca.ThrowIfNull(fallback);
        _fallback = fallback;
    }

    public string Name => "WeightedRendezvousHash";

    public IEndpointState<T>? Select(
        ReadOnlySpan<IEndpointState<T>> eligibleCandidates,
        in LoadBalancingContext context) {
        if(eligibleCandidates.IsEmpty)
            return null;

        if(string.IsNullOrWhiteSpace(context.SessionKey))
            return _fallback.Select(eligibleCandidates, in context);

        ReadOnlySpan<char> key = context.SessionKey.AsSpan();
        IEndpointState<T> best = eligibleCandidates[0];
        double bestScore = Score(key, best);
        foreach(IEndpointState<T> candidate in eligibleCandidates[1..]) {
            double score = Score(key, candidate);
            if(score < bestScore || (score == bestScore && candidate.Id.CompareTo(best.Id) < 0)) {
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
        if(eligibleCandidates.IsEmpty || !string.IsNullOrWhiteSpace(context.SessionKey)) {
            selection = Select(eligibleCandidates, in context);
            return true;
        }

        if(_fallback is IPreviewableLoadBalancingPolicy<T> preview)
            return preview.TryPreview(eligibleCandidates, in context, out selection);

        selection = null;
        return false;
    }

    private static double Score(ReadOnlySpan<char> key, IEndpointState<T> candidate) {
        const double BucketCount = 4503599627370496d; // 2^52
        ulong hash = RendezvousHashPolicy<T>.ComputeScore(key, candidate.Id.Value.AsSpan());
        // Map to midpoints strictly inside (0, 1), avoiding both log(0) and rounded 1.
        double sample = ((hash >> 12) + 0.5) / BucketCount;
        return -Math.Log(sample) / candidate.Weight;
    }
}
