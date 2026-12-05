namespace Wiaoj.LoadBalancing.Policies;

/// <summary>Samples two distinct eligible endpoints uniformly and chooses the one with fewer active leases.</summary>
/// <remarks>
/// Equal counts use ordinal endpoint ID. Sampling uses Random.Shared.
/// The pool still scans endpoints for eligibility.
/// </remarks>
public sealed class PowerOfTwoChoicesPolicy<T> : ILoadBalancingPolicy<T> {
    public string Name => "PowerOfTwoChoices";

    public IEndpointState<T>? Select(
        ReadOnlySpan<IEndpointState<T>> eligibleCandidates,
        in LoadBalancingContext context) {
        int index = SelectIndex(eligibleCandidates);
        return index < 0 ? null : eligibleCandidates[index];
    }

    internal static int SelectIndex(ReadOnlySpan<IEndpointState<T>> eligibleCandidates) {
        int count = eligibleCandidates.Length;
        if(count <= 1)
            return count - 1;

        int firstIndex = Random.Shared.Next(count);
        int secondIndex = Random.Shared.Next(count - 1);
        if(secondIndex >= firstIndex)
            secondIndex++;

        IEndpointState<T> first = eligibleCandidates[firstIndex];
        IEndpointState<T> second = eligibleCandidates[secondIndex];
        int firstCount = first.InFlight;
        int secondCount = second.InFlight;
        return firstCount < secondCount || (firstCount == secondCount && first.Id.CompareTo(second.Id) <= 0)
            ? firstIndex
            : secondIndex;
    }
}
