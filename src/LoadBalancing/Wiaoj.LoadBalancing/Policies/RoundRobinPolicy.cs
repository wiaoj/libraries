namespace Wiaoj.LoadBalancing.Policies;

public sealed class RoundRobinPolicy<T> : ILoadBalancingPolicy<T> {
    private uint _counter;

    public string Name => "RoundRobin";

    public IEndpointState<T>? Select(
        ReadOnlySpan<IEndpointState<T>> eligibleCandidates,
        in LoadBalancingContext context) {
        int index = SelectIndex(eligibleCandidates.Length);
        return index < 0 ? null : eligibleCandidates[index];
    }

    internal int SelectIndex(int eligibleCount) {
        if(eligibleCount == 0)
            return -1;

        uint index = unchecked(Interlocked.Increment(ref _counter) - 1);
        return (int)(index % (uint)eligibleCount);
    }
}
