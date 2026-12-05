using Wiaoj.LoadBalancing.Policies;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.Unit.Policies;

[Trait("Category", "Policies")]
public sealed class ConcurrentPolicyScheduleTests {
    [Fact]
    public async Task SmoothWeightedRoundRobin_PublishesEachScheduleStepExactlyOnceUnderContention() {
        var policy = new SmoothWeightedRoundRobinPolicy<string>();
        IEndpointState<string>[] candidates = [
            new Candidate("a", 5), new Candidate("b", 3), new Candidate("c", 2)
        ];
        using var start = new ManualResetEventSlim();
        CancellationToken token = TestContext.Current.CancellationToken;

        var workers = Enumerable.Range(0, 8).Select(_ => Task.Run(() => {
            start.Wait(token);
            var counts = new int[3];
            for(int i = 0; i < 100; i++) {
                var selected = policy.Select(candidates, default);
                Assert.NotNull(selected);
                counts[selected.Id.Value[0] - 'a']++;
            }
            return counts;
        }, token)).ToArray();
        start.Set();

        var results = await Task.WhenAll(workers);
        Assert.Equal([400, 240, 160], new[] {
            results.Sum(run => run[0]), results.Sum(run => run[1]), results.Sum(run => run[2])
        });
    }

    [Fact]
    public void SmoothWeightedRoundRobin_ReplacementUsesIdentityInsteadOfInheritingThePreviousPhase() {
        var policy = new SmoothWeightedRoundRobinPolicy<string>();
        var first = new Candidate("a", 1);
        var second = new Candidate("b", 1);
        Assert.Same(first, policy.Select([first, second], default));
        var replacement = new Candidate("b", 1);
        var unrelated = new Candidate("c", 1);

        Assert.Same(unrelated, policy.Select([unrelated, replacement], default));
        Assert.Same(second, policy.Select([unrelated, second], default));
    }

    private sealed class Candidate(string id, int weight) : IEndpointState<string> {
        public EndpointId Id { get; } = EndpointId.From(id);
        public string Endpoint => Id.Value;
        public int Weight { get; } = weight;
        public bool IsEnabled => true;
        public int InFlight => 0;
    }
}
