using Wiaoj.LoadBalancing.Policies;
using Xunit;
using static Wiaoj.LoadBalancing.Tests.Unit.BalancerTestSupport;

namespace Wiaoj.LoadBalancing.Tests.Unit.Policies;

[Trait("Category", "Policies")]
public sealed class AdditionalPolicyTests {
    [Fact]
    public void WeightedLeastInFlight_UsesProjectedLoadAndOrdinalTieBreakWithoutOverflow() {
        var policy = new WeightedLeastInFlightPolicy<string>();
        var heavier = new Candidate("z", weight: 4, inFlight: 2);
        var idle = new Candidate("a", weight: 1, inFlight: 0);
        var tied = new Candidate("z", weight: 4, inFlight: 3);
        var max = new Candidate("z", weight: int.MaxValue, inFlight: int.MaxValue);
        var nearMax = new Candidate("a", weight: int.MaxValue, inFlight: int.MaxValue - 1);

        Assert.Same(heavier, policy.Select([idle, heavier], default));
        Assert.Same(idle, policy.Select([tied, idle], default));
        Assert.Same(nearMax, policy.Select([max, nearMax], default));
        Assert.True(policy.TryPreview([idle, heavier], default, out var preview));
        Assert.Same(heavier, preview);
        Assert.Null(policy.Select([], default));
    }

    [Fact]
    public void PowerOfTwoChoices_UsesDistinctSamplesAndDoesNotCompareUnsampledCandidates() {
        var policy = new PowerOfTwoChoicesPolicy<string>();
        Candidate[] candidates = [
            new("a", weight: 1, inFlight: 0),
            new("b", weight: 1, inFlight: 5),
            new("c", weight: 1, inFlight: 2)
        ];

        Assert.Null(policy.Select([], default));
        Assert.Same(candidates[0], policy.Select([candidates[0]], default));
        Assert.All(candidates, candidate => Assert.Equal(0, candidate.Reads));
        for(int i = 0; i < 32; i++) {
            foreach(var candidate in candidates)
                candidate.Reads = 0;

            var winner = policy.Select(candidates, default);
            var sampled = candidates.Where(candidate => candidate.Reads != 0).ToArray();
            Assert.Equal(2, sampled.Length);
            Assert.All(sampled, candidate => Assert.Equal(1, candidate.Reads));
            Assert.Same(sampled.MinBy(candidate => candidate.Load), winner);
        }
    }

    [Fact]
    public void PowerOfTwoChoices_BreaksTiesByOrdinalId() {
        var policy = new PowerOfTwoChoicesPolicy<string>();
        var a = new Candidate("a", weight: 1, inFlight: 2);
        var z = new Candidate("z", weight: 10, inFlight: 2);
        Assert.Same(a, policy.Select([z, a], default));
        Assert.Same(a, policy.Select([a, z], default));
    }

    [Fact]
    public void WeightedRendezvous_IsDeterministicWithProportionalWeightsAndMinimalMembershipMovement() {
        var policy = new WeightedRendezvousHashPolicy<string>();
        var first = new Candidate("a", weight: 1, inFlight: 0);
        var second = new Candidate("b", weight: 3, inFlight: 20);
        var added = new Candidate("c", weight: 2, inFlight: 0);
        int firstCount = 0;
        int addedCount = 0;

        for(int i = 0; i < 4000; i++) {
            var context = new LoadBalancingContext { SessionKey = $"fixture-{i}" };
            IEndpointState<string>? before = policy.Select([first, second], in context);
            Assert.Same(before, policy.Select([second, first], in context));
            if(ReferenceEquals(before, first))
                firstCount++;

            IEndpointState<string>? expanded = policy.Select([added, second, first], in context);
            if(ReferenceEquals(expanded, added))
                addedCount++;
            else
                Assert.Same(before, expanded);
        }

        Assert.InRange(firstCount, 880, 1120);
        Assert.InRange(addedCount, 1200, 1460);
    }

    [Fact]
    public void WeightedRendezvous_BlankKeyUsesFallbackWithoutKeyedSelectionsAdvancingIt() {
        var policy = new WeightedRendezvousHashPolicy<string>();
        var first = new Candidate("a", weight: 2, inFlight: 0);
        var second = new Candidate("b", weight: 1, inFlight: 0);

        Assert.Null(policy.Select([], default));
        Assert.False(policy.TryPreview([first, second], default, out var unsupported));
        Assert.Null(unsupported);
        Assert.Same(first, policy.Select([first, second], default));
        var keyed = new LoadBalancingContext { SessionKey = "real-key" };
        Assert.True(policy.TryPreview([first, second], in keyed, out var selected));
        Assert.NotNull(selected);
        Assert.Same(selected, policy.Select([first, second], in keyed));
        Assert.Same(second, policy.Select([first, second], new() { SessionKey = "  " }));
    }

    private sealed class Candidate(string id, int weight, int inFlight) : IEndpointState<string> {
        public EndpointId Id { get; } = BalancerTestSupport.Id(id);
        public string Endpoint => id;
        public int Weight => weight;
        public bool IsEnabled => true;
        public int Reads { get; set; }
        public int Load { get; } = inFlight;
        public int InFlight {
            get {
                Reads++;
                return Load;
            }
        }
    }
}
