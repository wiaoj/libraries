using Microsoft.Extensions.Time.Testing;

namespace Wiaoj.Resilience.Tests.Unit.CircuitBreaker;

// Adversarial pass over the manual control compare-and-set: repeated 64 rounds, not one lucky run.
public sealed class CircuitBreakerManualControlConcurrencyTests {
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Concurrent_isolates_with_one_expected_version_apply_exactly_once() {
        for(int round = 0; round < 64; round++) {
            CircuitBreakerManualControl manualControl = new(new FakeTimeProvider());
            const int workers = 16;
            Task<CircuitControlResult>[] attempts = [.. Enumerable.Range(0, workers).Select(i =>
                Task.Run(() => manualControl.IsolateAsync(new("catalog", 0, $"isolate-{i}"), Ct).AsTask(), Ct))];

            CircuitControlResult[] results = await Task.WhenAll(attempts).WaitAsync(TimeSpan.FromSeconds(10), Ct);

            Assert.Equal(1, results.Count(static result => result.Outcome == CircuitControlOutcome.Applied));
            Assert.Equal(workers - 1, results.Count(static result => result.Outcome == CircuitControlOutcome.StaleVersion));
            CircuitControlSnapshot snapshot = manualControl.GetSnapshot("catalog");
            Assert.Equal(1, snapshot.Version);
            Assert.True(snapshot.IsIsolated);
        }
    }

    [Fact]
    public async Task Overlapping_isolate_and_reset_never_apply_twice_and_the_winner_is_the_final_state() {
        for(int round = 0; round < 64; round++) {
            CircuitBreakerManualControl manualControl = new(new FakeTimeProvider());
            const int workers = 16;
            Task<CircuitControlResult>[] attempts = [.. Enumerable.Range(0, workers).Select(i =>
                Task.Run(() => (i % 2 == 0
                    ? manualControl.IsolateAsync(new("catalog", 0, $"cmd-{i}"), Ct)
                    : manualControl.ResumeAsync(new("catalog", 0, $"cmd-{i}"), Ct)).AsTask(), Ct))];

            CircuitControlResult[] results = await Task.WhenAll(attempts).WaitAsync(TimeSpan.FromSeconds(10), Ct);

            CircuitControlResult winner = Assert.Single(results, static result => result.Outcome == CircuitControlOutcome.Applied);
            Assert.Equal(workers - 1, results.Count(static result => result.Outcome == CircuitControlOutcome.StaleVersion));
            CircuitControlSnapshot snapshot = manualControl.GetSnapshot("catalog");
            Assert.Equal(1, snapshot.Version);
            Assert.Equal(winner.IsIsolated, snapshot.IsIsolated);
        }
    }
}
