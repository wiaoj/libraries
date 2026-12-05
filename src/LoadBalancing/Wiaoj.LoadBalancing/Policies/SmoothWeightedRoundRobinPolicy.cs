using System.Runtime.CompilerServices;
using Wiaoj.LoadBalancing.Internal;

namespace Wiaoj.LoadBalancing.Policies;

public sealed class SmoothWeightedRoundRobinPolicy<T> : ILoadBalancingPolicy<T> {
    // Leave room to add or subtract the total weight of any span of positive int weights.
    private const long WeightLimit = long.MaxValue / 2;

    private sealed class WeightSlot {
        public long CurrentWeight;
    }

    // Fixed-point resolution preserves fractional influence even for a configured weight of one.
    private const int WeightScale = 1024;
    private static readonly Int128 WarmWeightLimit = Int128.MaxValue / 2;

    private sealed class WarmSlot {
        public Int128 CurrentWeight;
        public long Phase;
    }

    private readonly Lock _lock = new();
    private readonly ConditionalWeakTable<EndpointAccounting, WarmSlot> _warmSlots = [];
    private readonly ConditionalWeakTable<IEndpointState<T>, WeightSlot> _slots = [];

    public string Name => "SmoothWeightedRoundRobin";

    public IEndpointState<T>? Select(
        ReadOnlySpan<IEndpointState<T>> eligibleCandidates,
        in LoadBalancingContext context) {
        if(eligibleCandidates.IsEmpty)
            return null;

        using(_lock.EnterScope()) {
            long totalWeight = 0;
            IEndpointState<T>? best = null;
            WeightSlot? bestSlot = null;

            for(int i = 0; i < eligibleCandidates.Length; i++) {
                IEndpointState<T> candidate = eligibleCandidates[i];
                int weight = candidate.Weight;
                if(weight <= 0)
                    continue;

                totalWeight += weight;

                WeightSlot slot = _slots.GetOrCreateValue(candidate);
                slot.CurrentWeight = Math.Min(slot.CurrentWeight + weight, WeightLimit);

                if(bestSlot is null || slot.CurrentWeight > bestSlot.CurrentWeight) {
                    best = candidate;
                    bestSlot = slot;
                }
            }

            bestSlot?.CurrentWeight = Math.Max(bestSlot.CurrentWeight - totalWeight, -WeightLimit);

            return best;
        }
    }

    internal IEndpointState<T>? SelectWarming(ReadOnlySpan<IEndpointState<T>> eligibleCandidates, long now) {
        using(_lock.EnterScope()) {
            Int128 totalWeight = 0;
            EndpointRuntime<T>? best = null;
            WarmSlot? bestSlot = null;
            foreach(var candidate in eligibleCandidates) {
                var entry = (EndpointRuntime<T>)candidate;
                EndpointAccounting accounting = entry.Accounting;
                EndpointSignals signals = accounting.Signals ??
                    throw new InvalidOperationException("A slow-start candidate must track endpoint signals.");
                double fraction = signals.GetSlowStartFraction(now, out long phase);
                long weight = Math.Max(1, (long)Math.Round((long)entry.Weight * WeightScale * fraction));
                totalWeight += weight;
                WarmSlot slot = _warmSlots.GetOrCreateValue(accounting);
                if(slot.Phase != phase) {
                    slot.CurrentWeight = 0;
                    slot.Phase = phase;
                }
                slot.CurrentWeight = Int128.Min(slot.CurrentWeight + weight, WarmWeightLimit);

                if(bestSlot is null || slot.CurrentWeight > bestSlot.CurrentWeight) {
                    best = entry;
                    bestSlot = slot;
                }
            }

            if(bestSlot is not null)
                bestSlot.CurrentWeight = Int128.Max(bestSlot.CurrentWeight - totalWeight, -WarmWeightLimit);

            return best;
        }
    }
}
