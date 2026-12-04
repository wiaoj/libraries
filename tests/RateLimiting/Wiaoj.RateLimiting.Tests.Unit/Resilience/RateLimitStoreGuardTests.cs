using System.Diagnostics.Metrics;
using Microsoft.Extensions.Time.Testing;

namespace Wiaoj.RateLimiting.Tests.Unit.Resilience;

public sealed class RateLimitStoreGuardTests {
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Async_timeout_shares_cooldown_across_policies_and_recovers_at_the_boundary() {
        FakeTimeProvider clock = new();
        RateLimitStoreGuard guard = new(clock, Timeout, Cooldown, static ex => ex is TimeoutException);
        TaskCompletionSource<RateLimitDecision> blocked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource stopping = new(TaskCreationOptions.RunContinuationsAsynchronously);
        RecordingAlgorithm slow = new(token => {
            _ = token.Register(() => stopping.TrySetResult());
            return new(blocked.Task);
        });
        RecordingAlgorithm other = new(static _ => ValueTask.FromResult(RateLimitDecision.Denied(TimeSpan.FromSeconds(2))));
        IRateLimitAlgorithm a = guard.Protect(slow, "edge-guard-test-a");
        IRateLimitAlgorithm b = guard.Protect(other, "edge-guard-test-b");
        CancellationToken ct = TestContext.Current.CancellationToken;
        using MeterListener listener = new();
        int timeoutCount = 0;
        int cooldownCount = 0;
        listener.InstrumentPublished = (instrument, source) => {
            if(instrument.Meter.Name == "Wiaoj.RateLimiting" && instrument.Name == "rate_limit.store.fail_open") {
                source.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) => {
            if(tags[0].Value as string == "edge-guard-test-a" && tags[1].Value as string == "timeout") {
                Interlocked.Increment(ref timeoutCount);
            }
            if(tags[0].Value as string == "edge-guard-test-b" && tags[1].Value as string == "cooldown") {
                Interlocked.Increment(ref cooldownCount);
            }
        });
        listener.Start();

        Task<RateLimitDecision> pending = a.TryAcquireAsync("client", 1, ct).AsTask();
        clock.Advance(Timeout - TimeSpan.FromMilliseconds(1));
        Assert.False(pending.IsCompleted);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(RateLimitDecision.Allowed(), await pending.WaitAsync(ct));
        await stopping.Task.WaitAsync(ct);
        Assert.Equal(1, slow.Calls);
        Assert.Equal(RateLimitDecision.Allowed(), await b.TryAcquireAsync("org", 1, ct));
        Assert.Equal(0, other.Calls);

        // The first call can fault late; it neither reopens the cooldown nor retries.
        blocked.SetException(new TimeoutException());
        clock.Advance(Cooldown);
        Assert.False((await b.TryAcquireAsync("org", 1, ct)).IsAllowed);
        Assert.Equal(1, other.Calls);
        Assert.Equal(1, timeoutCount);
        Assert.Equal(1, cooldownCount);
    }

    [Fact]
    public async Task Distinguishes_caller_cancellation_store_failure_and_programming_errors() {
        FakeTimeProvider clock = new();
        RateLimitStoreGuard guard = new(clock, Timeout, Cooldown, static ex => ex is TimeoutException);
        RecordingAlgorithm healthy = new(static _ => ValueTask.FromResult(RateLimitDecision.Allowed(2)));
        IRateLimitAlgorithm b = guard.Protect(healthy, "healthy");
        CancellationToken ct = TestContext.Current.CancellationToken;
        using CancellationTokenSource caller = new();
        RecordingAlgorithm slow = new(token => new(Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, token)
            .ContinueWith(static t => { t.GetAwaiter().GetResult(); return RateLimitDecision.Allowed(); }, TaskScheduler.Default)));
        Task<RateLimitDecision> pending = guard.Protect(slow, "slow").TryAcquireAsync("client", 1, caller.Token).AsTask();
        await caller.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await pending);
        Assert.Equal(2L, (await b.TryAcquireAsync("org", 1, ct)).Remaining);

        RecordingAlgorithm bug = new(static _ => throw new InvalidOperationException());
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await guard.Protect(bug, "bug").TryAcquireAsync("client", 1, ct));
        Assert.Equal(2L, (await b.TryAcquireAsync("org", 1, ct)).Remaining);

        RecordingAlgorithm serviceDown = new(static _ => throw new TimeoutException());
        Assert.Equal(RateLimitDecision.Allowed(), await guard.Protect(serviceDown, "store").TryAcquireAsync("client", 1, ct));
        Assert.Equal(RateLimitDecision.Allowed(), await b.TryAcquireAsync("org", 1, ct));
        Assert.Equal(2, healthy.Calls);
    }

    [Fact]
    public async Task Guard_classifies_backend_cancellation_only_when_the_configured_predicate_matches() {
        FakeTimeProvider clock = new();
        using CancellationTokenSource backend = new();
        await backend.CancelAsync();
        CancellationToken ct = TestContext.Current.CancellationToken;
        RecordingAlgorithm canceled = new(_ => ValueTask.FromCanceled<RateLimitDecision>(backend.Token));
        RecordingAlgorithm synchronous = new(_ => throw new OperationCanceledException(backend.Token));

        RateLimitStoreGuard unmatched = new(clock, Timeout, Cooldown, static ex => ex is TimeoutException);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            unmatched.Protect(canceled, "unmatched").TryAcquireAsync("client", 1, ct).AsTask());

        RateLimitStoreGuard matchesTask = new(clock, Timeout, Cooldown, static ex => ex is TaskCanceledException);
        Assert.Equal(RateLimitDecision.Allowed(), await matchesTask.Protect(canceled, "task").TryAcquireAsync("client", 1, ct));

        RateLimitStoreGuard matchesSync = new(clock, Timeout, Cooldown, static ex => ex is OperationCanceledException);
        Assert.Equal(RateLimitDecision.Allowed(), await matchesSync.Protect(synchronous, "sync").TryAcquireAsync("client", 1, ct));
    }

    [Fact]
    public async Task Caller_cancellation_precedes_a_matching_failure_from_the_backend() {
        FakeTimeProvider clock = new();
        using CancellationTokenSource caller = new();
        using CancellationTokenSource backend = new();
        await backend.CancelAsync();
        int classifierCalls = 0;
        RateLimitStoreGuard guard = new(clock, Timeout, Cooldown, ex => {
            classifierCalls++;
            return ex is OperationCanceledException;
        });
        RecordingAlgorithm canceled = new(_ => {
            caller.Cancel();
            return ValueTask.FromCanceled<RateLimitDecision>(backend.Token);
        });
        OperationCanceledException error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            guard.Protect(canceled, "caller").TryAcquireAsync("client", 1, caller.Token).AsTask());
        Assert.Equal(caller.Token, error.CancellationToken);
        Assert.Equal(0, classifierCalls);
        RecordingAlgorithm healthy = new(static _ => ValueTask.FromResult(RateLimitDecision.Denied(TimeSpan.Zero)));
        Assert.False((await guard.Protect(healthy, "healthy").TryAcquireAsync("client", 1, TestContext.Current.CancellationToken)).IsAllowed);
    }

    private sealed class RecordingAlgorithm(Func<CancellationToken, ValueTask<RateLimitDecision>> acquire) : IRateLimitAlgorithm {
        public int Calls { get; private set; }

        public ValueTask<RateLimitDecision> TryAcquireAsync(string key, int cost, CancellationToken cancellationToken = default) {
            this.Calls++;
            return acquire(cancellationToken);
        }
    }
}
