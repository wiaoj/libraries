namespace Wiaoj.LoadBalancing.Policies;

/// <summary>
/// SessionKey değerine göre deterministik ve minimum kaymalı (Rendezvous / HRW) seçim yapar.
/// SessionKey yoksa fallback politikasına düşer.
/// </summary>
public sealed class RendezvousHashPolicy<T> : ILoadBalancingPolicy<T>, IPreviewableLoadBalancingPolicy<T> {
    private readonly ILoadBalancingPolicy<T> _fallbackPolicy;

    public RendezvousHashPolicy(ILoadBalancingPolicy<T>? fallbackPolicy = null) {
        _fallbackPolicy = fallbackPolicy ?? new RoundRobinPolicy<T>();
    }

    public string Name => "RendezvousHash";

    public bool TryPreview(
        ReadOnlySpan<IEndpointState<T>> eligibleCandidates,
        in LoadBalancingContext context,
        out IEndpointState<T>? selection) {
        if(!string.IsNullOrWhiteSpace(context.SessionKey)) {
            selection = Select(eligibleCandidates, in context);
            return true;
        }

        if(_fallbackPolicy is IPreviewableLoadBalancingPolicy<T> fallback)
            return fallback.TryPreview(eligibleCandidates, in context, out selection);

        selection = null;
        return false;
    }

    public IEndpointState<T>? Select(
        ReadOnlySpan<IEndpointState<T>> eligibleCandidates,
        in LoadBalancingContext context) {
        if(eligibleCandidates.IsEmpty)
            return null;

        if(string.IsNullOrWhiteSpace(context.SessionKey))
            return _fallbackPolicy.Select(eligibleCandidates, in context);

        ReadOnlySpan<char> keySpan = context.SessionKey.AsSpan();

        IEndpointState<T> best = eligibleCandidates[0];
        ulong bestScore = ComputeScore(keySpan, best.Id.Value.AsSpan());

        for(int i = 1; i < eligibleCandidates.Length; i++) {
            IEndpointState<T> candidate = eligibleCandidates[i];
            ulong score = ComputeScore(keySpan, candidate.Id.Value.AsSpan());

            if(score > bestScore || (score == bestScore && candidate.Id.CompareTo(best.Id) < 0)) {
                best = candidate;
                bestScore = score;
            }
        }

        return best;
    }

    internal static ulong ComputeScore(ReadOnlySpan<char> key, ReadOnlySpan<char> endpointId) {
        const ulong offsetBasis = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;

        ulong hash = offsetBasis;
        for(int i = 0; i < key.Length; i++) {
            hash ^= key[i];
            hash *= prime;
        }

        // ("ab", "c") ile ("a", "bc") çakışmasın diye ayırıcı sabit
        hash ^= 0x9E3779B97F4A7C15UL;
        hash *= prime;

        for(int i = 0; i < endpointId.Length; i++) {
            hash ^= endpointId[i];
            hash *= prime;
        }

        // SplitMix64 avalanche (düşük bit dağılımını mükemmelleştirir)
        hash ^= hash >> 30;
        hash *= 0xBF58476D1CE4E5B9UL;
        hash ^= hash >> 27;
        hash *= 0x94D049BB133111EBUL;
        hash ^= hash >> 31;

        return hash;
    }
}
