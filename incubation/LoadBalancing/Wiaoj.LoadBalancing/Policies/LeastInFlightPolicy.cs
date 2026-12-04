namespace Wiaoj.LoadBalancing.Policies;

public sealed class LeastInFlightPolicy<T> : ILoadBalancingPolicy<T> {
    private uint _tieBreaker;

    public string Name => "LeastInFlight";

    public IEndpointState<T>? Select(
        ReadOnlySpan<IEndpointState<T>> eligibleCandidates,
        in LoadBalancingContext context) {
        int count = eligibleCandidates.Length;
        if(count == 0)
            return null;

        int start = (int)((Interlocked.Increment(ref _tieBreaker) - 1) % (uint)count);

        IEndpointState<T> best = eligibleCandidates[start];
        int bestInFlight = best.InFlight;

        if(bestInFlight == 0)
            return best;

        int index = start;
        for(int i = 1; i < count; i++) {
            if(++index == count)
                index = 0;

            IEndpointState<T> candidate = eligibleCandidates[index];
            int inFlight = candidate.InFlight;

            if(inFlight == 0)
                return candidate;

            if(inFlight < bestInFlight) {
                best = candidate;
                bestInFlight = inFlight;
            }
        }

        return best;
    }
}
