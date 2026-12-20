using Microsoft.Extensions.Time.Testing;

namespace Wiaoj.Resilience.Tests.Unit.CircuitBreaker;

// Adversarial pass over the administration compare-and-set: repeated 64 rounds, not one lucky run.
public sealed class CircuitAdministrationConcurrencyTests {
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Concurrent_isolates_with_one_expected_version_apply_exactly_once() {
        for(int round = 0; round < 64; round++) {
            CircuitAdministration administration = new(new FakeTimeProvider());
            const int workers = 16;
            Task<CircuitAdministrationResult>[] attempts = [.. Enumerable.Range(0, workers).Select(i =>
                Task.Run(() => administration.IsolateAsync(new("catalog", 0, $"isolate-{i}"), Ct).AsTask(), Ct))];

            CircuitAdministrationResult[] results = await Task.WhenAll(attempts).WaitAsync(TimeSpan.FromSeconds(10), Ct);

            Assert.Equal(1, results.Count(static result => result.Outcome == CircuitAdministrationOutcome.Applied));
            Assert.Equal(workers - 1, results.Count(static result => result.Outcome == CircuitAdministrationOutcome.StaleVersion));
            CircuitAdministrationSnapshot snapshot = administration.GetSnapshot("catalog");
            Assert.Equal(1, snapshot.Version);
            Assert.True(snapshot.IsIsolated);
        }
    }

    [Fact]
    public async Task Overlapping_isolate_and_reset_never_apply_twice_and_the_winner_is_the_final_state() {
        for(int round = 0; round < 64; round++) {
            CircuitAdministration administration = new(new FakeTimeProvider());
            const int workers = 16;
            Task<CircuitAdministrationResult>[] attempts = [.. Enumerable.Range(0, workers).Select(i =>
                Task.Run(() => (i % 2 == 0
                    ? administration.IsolateAsync(new("catalog", 0, $"cmd-{i}"), Ct)
                    : administration.ResetAsync(new("catalog", 0, $"cmd-{i}"), Ct)).AsTask(), Ct))];

            CircuitAdministrationResult[] results = await Task.WhenAll(attempts).WaitAsync(TimeSpan.FromSeconds(10), Ct);

            CircuitAdministrationResult winner = Assert.Single(results, static result => result.Outcome == CircuitAdministrationOutcome.Applied);
            Assert.Equal(workers - 1, results.Count(static result => result.Outcome == CircuitAdministrationOutcome.StaleVersion));
            CircuitAdministrationSnapshot snapshot = administration.GetSnapshot("catalog");
            Assert.Equal(1, snapshot.Version);
            Assert.Equal(winner.IsIsolated, snapshot.IsIsolated);
        }
    }
}
