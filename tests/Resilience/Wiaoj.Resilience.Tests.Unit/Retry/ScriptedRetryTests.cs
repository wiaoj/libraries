using Microsoft.Extensions.Time.Testing;
using Wiaoj.Primitives;
using Wiaoj.Resilience.Tests.Unit.Helpers;

namespace Wiaoj.Resilience.Tests.Unit.Retry;

public sealed class ScriptedRetryTests {
    [Fact]
    public async Task Storage_error_then_a_slow_success_replays_on_virtual_time_without_leaks() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        FakeTimeProvider clock = new();
        TrackingTimeProvider time = new(clock);
        using CancellationTokenSource caller = CancellationTokenSource.CreateLinkedTokenSource(ct);
        DisposalProbe owner = DisposalProbe.Wrap(caller);
        RetryOptions options = new() {
            MaxRetryAttempts = 1,
            Delay = TimeSpan.FromSeconds(1),
            Jitter = Percentage.Zero
        };
        ScriptedOperation<int> operation = new ScriptedOperation<int>()
            .ThenStorageError(new IOException("counter store unreachable"))
            .ThenSlow(TimeSpan.FromSeconds(2), time, 200);
        Task<int> pending = new RetryStrategy(options, time)
            .ExecuteAsync("catalog", token => operation.InvokeAsync(token), caller.Token).AsTask();

        try {
            await WaitUntilAsync(() => operation.Invocations == 1 && time.PendingTimers == 1, ct);
            clock.Advance(TimeSpan.FromSeconds(1));
            await WaitUntilAsync(() => operation.Invocations == 2, ct);
            clock.Advance(TimeSpan.FromSeconds(2));

            Assert.Equal(200, await pending.WaitAsync(TimeSpan.FromSeconds(5), ct));
            Assert.Equal(2, operation.Invocations);
            LeakAssertions.AssertCompleted(pending);
            LeakAssertions.AssertNoPendingTimers(time);
        } finally {
            owner.Dispose();
        }

        LeakAssertions.AssertDisposed(owner);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken cancellationToken) {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(5);
        while(!condition()) {
            Assert.True(DateTimeOffset.UtcNow < deadline, "The scripted condition did not become true before its safety deadline.");
            await Task.Delay(TimeSpan.FromMilliseconds(10), cancellationToken);
        }
    }
}
