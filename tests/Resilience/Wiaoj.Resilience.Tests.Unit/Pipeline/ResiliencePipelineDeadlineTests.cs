using Microsoft.Extensions.Time.Testing;
using Wiaoj.Primitives;

namespace Wiaoj.Resilience.Tests.Unit.Pipeline;

public sealed class ResiliencePipelineDeadlineTests {
    [Fact]
    public async Task Total_deadline_includes_retry_delay_and_never_starts_another_attempt() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        FakeTimeProvider time = new();
        IResiliencePipeline pipeline = WithRetry(time, TimeSpan.FromSeconds(10));
        int attempts = 0;

        Task<int> pending = pipeline.ExecuteWithinAsync("catalog", _ => {
            attempts++;
            return ValueTask.FromException<int>(new InvalidOperationException("catalog failed"));
        }, TimeSpan.FromSeconds(4), time, ct).AsTask();

        Assert.False(pending.IsCompleted);
        time.Advance(TimeSpan.FromSeconds(4));
        await Assert.ThrowsAsync<TimeoutException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5), ct));
        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task Deadline_stops_waiting_but_cannot_interrupt_noncooperative_primary_work() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        FakeTimeProvider time = new();
        IResiliencePipeline pipeline = ResiliencePipeline.Builder.Build();
        TaskCompletionSource<int> primary = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken primaryToken = default;
        try {
            Task<int> pending = pipeline.ExecuteWithinAsync("catalog", token => {
                primaryToken = token;
                return new ValueTask<int>(primary.Task);
            }, TimeSpan.FromSeconds(3), time, ct).AsTask();

            time.Advance(TimeSpan.FromSeconds(3));
            await Assert.ThrowsAsync<TimeoutException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5), ct));
            Assert.True(primaryToken.IsCancellationRequested);
            Assert.False(primary.Task.IsCompleted);
        } finally {
            primary.TrySetResult(0);
        }
    }

    [Fact]
    public async Task Reserved_fallback_time_is_bounded_by_the_same_deadline() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        FakeTimeProvider time = new();
        IResiliencePipeline pipeline = WithRetry(time, TimeSpan.FromSeconds(10));
        TaskCompletionSource<int> fallbackWork = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<CancellationToken> fallbackEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ResilienceFallback<int> fallback = ResilienceFallback<int>.WhenException(
            ex => ex is TimeoutException, (_, token) => {
                fallbackEntered.TrySetResult(token);
                return new ValueTask<int>(fallbackWork.Task);
            });
        try {
            Task<int> pending = pipeline.ExecuteWithinAsync("catalog",
                _ => ValueTask.FromException<int>(new InvalidOperationException("catalog failed")),
                TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1), fallback, time, ct).AsTask();

            time.Advance(TimeSpan.FromSeconds(4));
            CancellationToken fallbackToken = await fallbackEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            Assert.False(fallbackToken.IsCancellationRequested);
            Assert.False(pending.IsCompleted);
            time.Advance(TimeSpan.FromSeconds(1));
            await Assert.ThrowsAsync<TimeoutException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5), ct));
            Assert.True(fallbackToken.IsCancellationRequested);
        } finally {
            fallbackWork.TrySetResult(0);
        }
    }

    [Fact]
    public async Task Early_eligible_failure_can_use_fallback_once_without_reentering_retry_policy() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        FakeTimeProvider time = new();
        IResiliencePipeline pipeline = WithRetry(time, TimeSpan.Zero);
        int attempts = 0;
        int fallbackCalls = 0;
        InvalidOperationException fallbackFailure = new("database unavailable");
        ResilienceFallback<int> fallback = ResilienceFallback<int>.WhenException(ex => ex is InvalidOperationException, (_, _) => {
            fallbackCalls++;
            return ValueTask.FromException<int>(fallbackFailure);
        });

        Assert.Same(fallbackFailure, await Assert.ThrowsAsync<InvalidOperationException>(() =>
            pipeline.ExecuteWithinAsync("catalog", _ => {
                attempts++;
                return ValueTask.FromException<int>(new InvalidOperationException("origin unavailable"));
            }, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1), fallback, time, ct).AsTask()));
        Assert.Equal(2, attempts);
        Assert.Equal(1, fallbackCalls);
    }

    [Fact]
    public async Task Only_explicitly_selected_results_use_optional_async_fallback() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        IResiliencePipeline pipeline = ResiliencePipeline.Builder.Build();
        int fallbackCalls = 0;
        ResilienceFallback<int> fallback = ResilienceFallback<int>.WhenResult(status => status == 503, async (_, token) => {
            await Task.Yield();
            token.ThrowIfCancellationRequested();
            fallbackCalls++;
            return 200;
        });

        Assert.Equal(200, await pipeline.ExecuteWithFallbackAsync("catalog", _ => ValueTask.FromResult(503), fallback, ct));
        Assert.Equal(400, await pipeline.ExecuteWithFallbackAsync("catalog", _ => ValueTask.FromResult(400), fallback, ct));
        ArgumentException unexpected = new("invalid request");
        Assert.Same(unexpected, await Assert.ThrowsAsync<ArgumentException>(() =>
            pipeline.ExecuteWithFallbackAsync("catalog", _ => ValueTask.FromException<int>(unexpected), fallback, ct).AsTask()));
        Assert.Equal(1, fallbackCalls);
    }

    [Fact]
    public async Task Caller_cancellation_never_runs_even_a_broad_fallback() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using CancellationTokenSource caller = CancellationTokenSource.CreateLinkedTokenSource(ct);
        IResiliencePipeline pipeline = ResiliencePipeline.Builder.Build();
        FakeTimeProvider time = new();
        TaskCompletionSource<int> primary = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int eligibilityChecks = 0;
        ResilienceFallback<int> fallback = ResilienceFallback<int>.WhenException(_ => {
            eligibilityChecks++;
            return true;
        }, (_, _) => ValueTask.FromResult(200));

        try {
            Task<int> pending = pipeline.ExecuteWithinAsync("catalog", _ => new ValueTask<int>(primary.Task),
                TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1), fallback, time, caller.Token).AsTask();
            await caller.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5), ct));
            Assert.Equal(0, eligibilityChecks);
        } finally {
            primary.TrySetResult(0);
        }
    }

    [Fact]
    public async Task Fallback_does_not_start_when_primary_continuation_observes_total_expiration() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        FakeTimeProvider time = new();
        IResiliencePipeline pipeline = ResiliencePipeline.Builder.Build();
        TaskCompletionSource<int> primary = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int fallbackCalls = 0;
        ResilienceFallback<int> fallback = ResilienceFallback<int>.WhenException(
            ex => ex is TimeoutException, (_, _) => {
                fallbackCalls++;
                return ValueTask.FromResult(200);
            });

        try {
            Task<int> pending = pipeline.ExecuteWithinAsync("catalog", _ => new ValueTask<int>(primary.Task),
                TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1), fallback, time, ct).AsTask();
            time.Advance(TimeSpan.FromSeconds(6));
            await Assert.ThrowsAsync<TimeoutException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5), ct));
            Assert.Equal(0, fallbackCalls);
        } finally {
            primary.TrySetResult(0);
        }
    }

    [Fact]
    public async Task Caller_cancellation_during_fallback_wins_over_its_late_error() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using CancellationTokenSource caller = CancellationTokenSource.CreateLinkedTokenSource(ct);
        IResiliencePipeline pipeline = ResiliencePipeline.Builder.Build();
        TaskCompletionSource<int> alternative = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ResilienceFallback<int> fallback = ResilienceFallback<int>.WhenResult(status => status == 503,
            (_, _) => new ValueTask<int>(alternative.Task));

        Task<int> pending = pipeline.ExecuteWithFallbackAsync("catalog", _ => ValueTask.FromResult(503),
            fallback, caller.Token).AsTask();
        Assert.False(pending.IsCompleted);
        await caller.CancelAsync();
        alternative.TrySetException(new InvalidOperationException("late failure"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5), ct));
    }

    [Fact]
    public async Task Nonreturning_operation_observes_the_same_overall_deadline() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        FakeTimeProvider time = new();
        IResiliencePipeline pipeline = ResiliencePipeline.Builder.Build();
        CancellationToken operationToken = default;

        Task pending = pipeline.ExecuteWithinAsync("catalog", token => {
            operationToken = token;
            return new ValueTask(Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, token));
        }, TimeSpan.FromSeconds(2), time, ct).AsTask();

        time.Advance(TimeSpan.FromSeconds(2));
        await Assert.ThrowsAsync<TimeoutException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5), ct));
        Assert.True(operationToken.IsCancellationRequested);
    }

    [Fact]
    public async Task Blocking_primary_throw_past_its_cutoff_is_eligible_for_timeout_fallback() {
        var ct = TestContext.Current.CancellationToken;
        TimestampOnlyClock time = new();
        var pipeline = ResiliencePipeline.Builder.Build();
        int fallbackCalls = 0;
        var fallback = ResilienceFallback<int>.WhenException(error => error is TimeoutException, (_, _) => {
            fallbackCalls++;
            return ValueTask.FromResult(200);
        });

        int result = await pipeline.ExecuteWithinAsync<int>("catalog", _ => {
            time.Advance(TimeSpan.FromSeconds(4));
            throw new InvalidOperationException("error after primary cutoff");
        }, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1), fallback, time, ct);

        Assert.Equal(200, result);
        Assert.Equal(1, fallbackCalls);
    }

    [Fact]
    public async Task Blocking_fallback_throw_past_total_cutoff_is_reported_as_timeout() {
        var ct = TestContext.Current.CancellationToken;
        TimestampOnlyClock time = new();
        var pipeline = ResiliencePipeline.Builder.Build();
        var fallback = ResilienceFallback<int>.WhenResult(status => status == 503, (_, _) => {
            time.Advance(TimeSpan.FromSeconds(5));
            throw new InvalidOperationException("error after total deadline");
        });

        await Assert.ThrowsAsync<TimeoutException>(() => pipeline.ExecuteWithinAsync("catalog",
            _ => ValueTask.FromResult(503), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1),
            fallback, time, ct).AsTask());
    }

    [Fact]
    public async Task Producer_can_dispose_an_owned_stream_after_the_deadline_detaches_it() {
        var ct = TestContext.Current.CancellationToken;
        FakeTimeProvider time = new();
        var pipeline = ResiliencePipeline.Builder.Build();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disposed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tokenUsable = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<byte[]> pending = pipeline.ExecuteWithinAsync("catalog", async stageToken => {
            using var stream = new OwnedStream(disposed);
            await release.Task.WaitAsync(ct);
            try {
                tokenUsable.TrySetResult(stageToken.WaitHandle.WaitOne(0));
            } catch(Exception error) {
                tokenUsable.TrySetException(error);
                throw;
            }
            return stream.ToArray();
        }, TimeSpan.FromSeconds(2), time, ct).AsTask();

        try {
            time.Advance(TimeSpan.FromSeconds(2));
            await Assert.ThrowsAsync<TimeoutException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5), ct));
            Assert.False(disposed.Task.IsCompleted);
        } finally {
            release.TrySetResult();
        }

        await disposed.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.True(await tokenUsable.Task.WaitAsync(TimeSpan.FromSeconds(5), ct));
    }

    [Fact]
    public async Task Caller_cancellation_wins_over_an_eligibility_predicate_that_throws() {
        var ct = TestContext.Current.CancellationToken;
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var pipeline = ResiliencePipeline.Builder.Build();
        var fallback = ResilienceFallback<int>.WhenResult(_ => {
            caller.Cancel();
            throw new InvalidOperationException("predicate error after cancellation");
        }, (_, _) => ValueTask.FromResult(200));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pipeline.ExecuteWithFallbackAsync("catalog",
            _ => ValueTask.FromResult(503), fallback, caller.Token).AsTask());
    }

    // Models an executor where the monotonic clock crossed the cutoff before the timer callback ran.
    private sealed class TimestampOnlyClock : TimeProvider {
        private readonly FakeTimeProvider _timerClock = new();
        private long _timestamp;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => this._timestamp;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            this._timerClock.CreateTimer(callback, state, dueTime, period);

        public void Advance(TimeSpan amount) => this._timestamp += amount.Ticks;
    }

    private sealed class OwnedStream(TaskCompletionSource disposed) : MemoryStream([1, 2, 3]) {
        protected override void Dispose(bool disposing) {
            base.Dispose(disposing);
            if(disposing) {
                disposed.TrySetResult();
            }
        }
    }

    private static IResiliencePipeline WithRetry(TimeProvider time, TimeSpan delay) =>
        ResiliencePipeline.Builder.AddRetry(new RetryStrategy(new RetryOptions {
            Delay = delay, MaxRetryAttempts = 1, Jitter = Percentage.Zero
        }, time)).Build();
}
