using System.Collections.Concurrent;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.Integration.Configuration;

[Trait("Category", "Configuration")]
public sealed class RetryExecutionTests {
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan TestGuard = TimeSpan.FromSeconds(5);
    private static readonly LoadBalancingAttemptId Attempt = new("operation");
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ReplaySafeRetryHasOneOrderedAdmissionWorkObservationReleaseAndBackoffPerAttempt() {
        ConcurrentQueue<string> events = new();
        var clock = new TraceClock(events, RetryDelay);
        var first = new Lease(events, "a", EndpointId.From("a"));
        var second = new Lease(events, "b", EndpointId.From("b"));
        var leases = new Queue<Lease>([first, second]);
        List<LoadBalancingContext> contexts = [];
        int admissions = 0, work = 0;
        var selector = new Selector((context, _, _) => {
            contexts.Add(context);
            events.Enqueue($"admission-{++admissions}");
            return Grant(leases.Dequeue());
        });
        var executor = new LoadBalancingExecutor<string>(selector, clock);
        var running = executor.ExecuteOnceAsync<int>(default, Attempt, Deadline, (_, _) => {
            events.Enqueue($"work-{++work}");
            return ValueTask.FromResult(new LoadBalancingWorkResult<int>(work, EndpointObservation.Responded,
                LoadBalancingReplaySafety.ReplaySafe));
        }, new LoadBalancingRetryPolicy<int>(2, RetryDelay), Cancellation).AsTask();

        await clock.BackoffScheduled.Task.WaitAsync(TestGuard, Cancellation);
        clock.Advance(RetryDelay);
        var result = await running.WaitAsync(TestGuard, Cancellation);

        Assert.Equal(LoadBalancingExecutionStatus.Completed, result.Status);
        Assert.Equal(2, result.Value);
        Assert.Equal([
            "admission-1", "work-1", "Responded", "release-a", "backoff",
            "admission-2", "work-2", "Responded", "release-b"
        ], events.ToArray());
        Assert.Contains(first.EndpointId, contexts[1].Excluded!);
    }

    [Fact]
    public async Task DeadlineExhaustedBetweenAttemptsStopsBeforeTheNextAdmission() {
        ConcurrentQueue<string> events = new();
        var clock = new TraceClock(events, TimeSpan.FromMinutes(1));
        var lease = new Lease(events, "a", EndpointId.From("a"));
        var selector = new Selector((_, _, _) => Grant(lease));
        var executor = new LoadBalancingExecutor<string>(selector, clock);
        int workCalls = 0;
        var running = executor.ExecuteOnceAsync<int>(default, Attempt, TimeSpan.FromSeconds(5), (_, _) => {
            workCalls++;
            return ValueTask.FromResult(new LoadBalancingWorkResult<int>(1, replaySafety: LoadBalancingReplaySafety.ReplaySafe));
        }, new LoadBalancingRetryPolicy<int>(2, TimeSpan.FromMinutes(1)), Cancellation).AsTask();

        await clock.BackoffScheduled.Task.WaitAsync(TestGuard, Cancellation);
        clock.Advance(TimeSpan.FromSeconds(5));
        var result = await running.WaitAsync(TestGuard, Cancellation);

        Assert.Equal(LoadBalancingExecutionStatus.DeadlineExceeded, result.Status);
        Assert.Equal(1, selector.Calls);
        Assert.Equal(1, workCalls);
        Assert.Equal(1, lease.Releases);
    }

    [Fact]
    public async Task CapacityIsReleasedBeforeBackoffBegins() {
        ConcurrentQueue<string> events = new();
        var clock = new TraceClock(events, RetryDelay);
        var first = new Lease(events, "a", EndpointId.From("a"));
        var second = new Lease(events, "b", EndpointId.From("b"));
        var leases = new Queue<Lease>([first, second]);
        var selector = new Selector((_, _, _) => Grant(leases.Dequeue()));
        var executor = new LoadBalancingExecutor<string>(selector, clock);
        int work = 0;
        var running = executor.ExecuteOnceAsync<int>(default, Attempt, Deadline, (_, _) =>
            ValueTask.FromResult(new LoadBalancingWorkResult<int>(++work, replaySafety: LoadBalancingReplaySafety.ReplaySafe)),
            new LoadBalancingRetryPolicy<int>(2, RetryDelay), Cancellation).AsTask();

        await clock.BackoffScheduled.Task.WaitAsync(TestGuard, Cancellation);
        var trace = events.ToArray();
        Assert.True(first.Released.Task.IsCompleted);
        Assert.Equal(1, first.Releases);
        Assert.True(Array.IndexOf(trace, "release-a") < Array.IndexOf(trace, "backoff"));

        clock.Advance(RetryDelay);
        await running.WaitAsync(TestGuard, Cancellation);
        Assert.Equal(2, work);
    }

    [Fact]
    public async Task ReselectionBetweenAttemptsUsesANewEndpointAndExcludesThePreviousOne() {
        ConcurrentQueue<string> events = new();
        var clock = new TraceClock(events, RetryDelay);
        var first = new Lease(events, "a", EndpointId.From("a"));
        var second = new Lease(events, "b", EndpointId.From("b"));
        var leases = new Queue<Lease>([first, second]);
        List<LoadBalancingContext> contexts = [];
        var selector = new Selector((context, _, _) => {
            contexts.Add(context);
            return Grant(leases.Dequeue());
        });
        var executor = new LoadBalancingExecutor<string>(selector, clock);
        var used = new List<string>();
        var running = executor.ExecuteOnceAsync<string>(default, Attempt, Deadline, (endpoint, _) => {
            used.Add(endpoint);
            return ValueTask.FromResult(new LoadBalancingWorkResult<string>(endpoint,
                replaySafety: LoadBalancingReplaySafety.ReplaySafe));
        }, new LoadBalancingRetryPolicy<string>(2, RetryDelay), Cancellation).AsTask();

        await clock.BackoffScheduled.Task.WaitAsync(TestGuard, Cancellation);
        clock.Advance(RetryDelay);
        var result = await running.WaitAsync(TestGuard, Cancellation);

        Assert.Equal(LoadBalancingExecutionStatus.Completed, result.Status);
        Assert.Equal("b", result.Value);
        Assert.Equal(["a", "b"], used);
        Assert.Equal(2, selector.Calls);
        Assert.Contains(first.EndpointId, contexts[1].Excluded!);
    }

    [Theory]
    [InlineData(LoadBalancingReplaySafety.Unknown)]
    [InlineData(LoadBalancingReplaySafety.NotReplayable)]
    public async Task NonReplayableResultIsNeverRetried(LoadBalancingReplaySafety replaySafety) {
        ConcurrentQueue<string> events = new();
        var clock = new TraceClock(events, RetryDelay);
        var lease = new Lease(events, "a", EndpointId.From("a"));
        var selector = new Selector((_, _, _) => Grant(lease));
        var executor = new LoadBalancingExecutor<string>(selector, clock);
        int workCalls = 0;
        var result = await executor.ExecuteOnceAsync<int>(default, Attempt, Deadline, (_, _) => {
            workCalls++;
            return ValueTask.FromResult(new LoadBalancingWorkResult<int>(7, replaySafety: replaySafety));
        }, new LoadBalancingRetryPolicy<int>(3, RetryDelay), Cancellation);

        Assert.Equal(LoadBalancingExecutionStatus.Completed, result.Status);
        Assert.Equal(7, result.Value);
        Assert.Equal(1, selector.Calls);
        Assert.Equal(1, workCalls);
        Assert.Equal(1, lease.Releases);
        Assert.DoesNotContain("backoff", events);
    }

    [Fact]
    public async Task OwnedRetryCleansTheDiscardedValueBeforeBackoffAndTransfersTheLastValue() {
        ConcurrentQueue<string> events = new();
        var clock = new TraceClock(events, RetryDelay);
        var first = new Lease(events, "a", EndpointId.From("a"));
        var second = new Lease(events, "b", EndpointId.From("b"));
        var leases = new Queue<Lease>([first, second]);
        var selector = new Selector((_, _, _) => Grant(leases.Dequeue()));
        var executor = new LoadBalancingExecutor<string>(selector, clock);
        var cleaned = new List<string>();
        int work = 0;
        var running = executor.ExecuteOwnedOnceAsync<string>(default, Attempt, Deadline, (_, _) =>
            ValueTask.FromResult(new LoadBalancingWorkResult<string>($"value-{++work}",
                replaySafety: LoadBalancingReplaySafety.ReplaySafe)), value => {
                cleaned.Add(value);
                events.Enqueue($"cleanup-{value}");
                return ValueTask.CompletedTask;
            }, new LoadBalancingRetryPolicy<string>(2, RetryDelay), Cancellation).AsTask();

        await clock.BackoffScheduled.Task.WaitAsync(TestGuard, Cancellation);
        Assert.Equal(["value-1"], cleaned);
        var trace = events.ToArray();
        int cleanupIndex = Array.IndexOf(trace, "cleanup-value-1");
        int backoffIndex = Array.IndexOf(trace, "backoff");
        Assert.True(cleanupIndex >= 0, "The discarded owned value was not cleaned up.");
        Assert.True(backoffIndex >= 0, "The retry backoff was not scheduled.");
        Assert.True(cleanupIndex < backoffIndex);

        clock.Advance(RetryDelay);
        var result = await running.WaitAsync(TestGuard, Cancellation);
        Assert.Equal(LoadBalancingExecutionStatus.Completed, result.Status);
        Assert.Equal("value-2", result.Value);
        Assert.Equal(["value-1"], cleaned);
    }

    [Fact]
    public async Task ThrowingRetryPredicateCleansTheProducedValueAndPropagates() {
        ConcurrentQueue<string> events = new();
        var clock = new TraceClock(events, RetryDelay);
        var lease = new Lease(events, "a", EndpointId.From("a"));
        var selector = new Selector((_, _, _) => Grant(lease));
        var executor = new LoadBalancingExecutor<string>(selector, clock);
        var cleaned = new List<string>();
        var error = new InvalidOperationException("predicate");
        var actual = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            executor.ExecuteOwnedOnceAsync<string>(default, Attempt, Deadline, (_, _) =>
                ValueTask.FromResult(new LoadBalancingWorkResult<string>("value",
                    replaySafety: LoadBalancingReplaySafety.ReplaySafe)), value => {
                    cleaned.Add(value);
                    return ValueTask.CompletedTask;
                }, new LoadBalancingRetryPolicy<string>(2, RetryDelay, (_, _) => throw error),
                Cancellation).AsTask());

        Assert.Same(error, actual);
        Assert.Equal(["value"], cleaned);
        Assert.Equal(1, lease.Releases);
        Assert.DoesNotContain("backoff", events);
    }

    [Fact]
    public async Task WithoutARetryPolicyAReplaySafeResultStillRunsOnce() {
        ConcurrentQueue<string> events = new();
        var clock = new TraceClock(events, RetryDelay);
        var lease = new Lease(events, "a", EndpointId.From("a"));
        var selector = new Selector((_, _, _) => Grant(lease));
        var executor = new LoadBalancingExecutor<string>(selector, clock);
        var result = await executor.ExecuteOnceAsync<int>(default, Attempt, Deadline, (_, _) =>
            ValueTask.FromResult(new LoadBalancingWorkResult<int>(7, replaySafety: LoadBalancingReplaySafety.ReplaySafe)),
            Cancellation);

        Assert.Equal(LoadBalancingExecutionStatus.Completed, result.Status);
        Assert.Equal(1, selector.Calls);
        Assert.Equal(1, lease.Releases);
        Assert.DoesNotContain("backoff", events);
    }

    private static ValueTask<EndpointLeaseResult<string>> Grant(IAsyncLoadBalancerLease<string> lease) =>
        ValueTask.FromResult<EndpointLeaseResult<string>>(new EndpointLeaseGranted<string>(lease));

    private sealed class Selector(Func<LoadBalancingContext, LoadBalancingAttemptId, CancellationToken,
        ValueTask<EndpointLeaseResult<string>>> acquire) : IAsyncLoadBalancer<string> {
        public int Calls { get; private set; }
        public ValueTask<EndpointLeaseResult<string>> AcquireAsync(
            LoadBalancingContext context, LoadBalancingAttemptId attemptId, CancellationToken cancellationToken = default) {
            Calls++;
            return acquire(context, attemptId, cancellationToken);
        }
    }

    private sealed class Lease(ConcurrentQueue<string> events, string endpoint, EndpointId endpointId)
        : IAsyncLoadBalancerLease<string>, IEndpointObservation {
        public TaskCompletionSource Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Releases { get; private set; }
        public EndpointId EndpointId { get; } = endpointId;
        public string Endpoint => endpoint;
        public bool TryRecord(EndpointObservation outcome) {
            events.Enqueue(outcome.ToString());
            return true;
        }
        public ValueTask DisposeAsync() {
            Releases++;
            events.Enqueue($"release-{endpoint}");
            Released.TrySetResult();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class TraceClock(ConcurrentQueue<string> events, TimeSpan backoff) : TimeProvider {
        private readonly FakeTimeProvider _clock = new();
        public TaskCompletionSource BackoffScheduled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override long TimestampFrequency => _clock.TimestampFrequency;
        public override long GetTimestamp() => _clock.GetTimestamp();
        public override DateTimeOffset GetUtcNow() => _clock.GetUtcNow();
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) {
            if(dueTime == backoff) {
                events.Enqueue("backoff");
                BackoffScheduled.TrySetResult();
            }
            return _clock.CreateTimer(callback, state, dueTime, period);
        }
        public void Advance(TimeSpan elapsed) => _clock.Advance(elapsed);
    }
}
