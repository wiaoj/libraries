using Microsoft.Extensions.Time.Testing;
using Wiaoj.LoadBalancing.Policies;
using Wiaoj.Resilience;

namespace Wiaoj.LoadBalancing.Resilience.Tests.Unit;

public sealed class ResilienceAttemptOwnershipTests {
    private static readonly EndpointId A = EndpointId.From("a");
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Deadline_stops_waiting_for_a_non_cooperating_pipeline() {
        FakeTimeProvider clock = new();
        var pool = new EndpointPool<string>([new(A, "a") { MaxInFlight = 1 }]);
        var selector = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());
        var circuit = new ScriptedCircuitBreaker { FailureThreshold = 10 };
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var executor = new LoadBalancingResilienceExecutor<string>(
            selector, new LoadBalancingPoolId("deadline"), circuit, new HangingPipeline(release.Task), clock);

        Task<LoadBalancingResilienceResult<string>> pending = executor.ExecuteOnceAsync(
            default, new("attempt"), TimeSpan.FromMilliseconds(100),
            (_, _) => ValueTask.FromResult(new LoadBalancingWorkResult<string>("ok", EndpointObservation.Responded))).AsTask();

        try {
            clock.Advance(TimeSpan.FromMilliseconds(100));
            var result = await pending.WaitAsync(TimeSpan.FromSeconds(5), Ct);
            Assert.True(result.IsExecution);
            Assert.Equal(LoadBalancingExecutionStatus.DeadlineExceeded, result.Execution.Status);
        } finally {
            release.TrySetResult();
        }
    }

    // The result-retrying row is a characterization of the documented limitation: settlement
    // stops an exception-only retry, but a result predicate can still retry the deadline result.
    [Theory]
    [InlineData(false, 1, 1)]
    [InlineData(true, 2, 2)]
    public async Task Inner_timeout_attempt_settlement_depends_on_the_retry_kind(
        bool resultRetrying, int expectedSends, int expectedMaxInFlight) {
        FakeTimeProvider clock = new();
        var pool = new EndpointPool<string>([new(A, "a") { MaxInFlight = 4 }]);
        var selector = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());
        var circuit = new ScriptedCircuitBreaker { FailureThreshold = 10 };
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int sends = 0, maxInFlight = 0;
        RetryOptions retry = new() {
            MaxRetryAttempts = 1,
            Delay = TimeSpan.Zero,
            Jitter = Wiaoj.Primitives.Percentage.Zero
        };
        ResiliencePipelineBuilder builder = ResiliencePipeline.Builder;
        if(resultRetrying) {
            builder.AddRetry(new AlwaysRetryStrategy(attempts: 2));
        } else {
            builder.AddRetry(new RetryStrategy(retry, clock));
        }

        IResiliencePipeline pipeline = builder
            // The standalone builder would resolve TimeProvider.System for a bare TimeSpan.
            .AddTimeout(new FixedTimeoutStrategy(TimeSpan.FromMilliseconds(50), clock))
            .Build();
        var executor = new LoadBalancingResilienceExecutor<string>(
            selector, new LoadBalancingPoolId("overlap"), circuit, pipeline, clock);

        Task<LoadBalancingResilienceResult<string>> pending = executor.ExecuteOnceAsync(
            default, new("attempt"), Timeout, async (_, _) => {
                Interlocked.Increment(ref sends);
                int inFlight = pool.Endpoints.Sum(static endpoint => endpoint.InFlight);
                int observed;
                do {
                    observed = Volatile.Read(ref maxInFlight);
                } while(inFlight > observed && Interlocked.CompareExchange(ref maxInFlight, inFlight, observed) != observed);

                entered.TrySetResult();
                await release.Task; // Deliberately ignores the callback token.
                return new LoadBalancingWorkResult<string>("ok", EndpointObservation.Responded);
            }).AsTask();

        try {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
            clock.Advance(TimeSpan.FromMilliseconds(50));
            await Task.Delay(200, Ct);
            Assert.Equal(expectedSends, Volatile.Read(ref sends));
            Assert.Equal(expectedMaxInFlight, Volatile.Read(ref maxInFlight));
        } finally {
            release.TrySetResult();
            try {
                await pending.WaitAsync(TimeSpan.FromSeconds(5), Ct);
            } catch(Exception) {
                // The detached attempt's own outcome is not this test's subject.
            }
        }
    }

    // Ignores its cancellation token, so only the adapter's wait-with-deadline can stop the caller.
    private sealed class HangingPipeline(Task release) : IResiliencePipeline {
        public async ValueTask<TResult> ExecuteAsync<TResult>(
            string key, Func<CancellationToken, ValueTask<TResult>> operation, CancellationToken cancellationToken = default) {
            await release;
            return default!;
        }

        public ValueTask<TResult> ExecuteAsync<TState, TResult>(
            string key, TState state, Func<TState, CancellationToken, ValueTask<TResult>> operation,
            CancellationToken cancellationToken = default) =>
            ExecuteAsync(key, token => operation(state, token), cancellationToken);

        public ValueTask ExecuteAsync(
            string key, Func<CancellationToken, ValueTask> operation, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public ValueTask ExecuteAsync<TState>(
            string key, TState state, Func<TState, CancellationToken, ValueTask> operation,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    // Retries every returned result, which is exactly what settlement cannot prevent.
    private sealed class AlwaysRetryStrategy(int attempts) : IRetryStrategy {
        public async ValueTask<TResult> ExecuteAsync<TResult>(
            string key, Func<CancellationToken, ValueTask<TResult>> operation, CancellationToken cancellationToken = default) {
            for(int attempt = 1; ; attempt++) {
                TResult result = await operation(cancellationToken);
                if(attempt >= attempts) {
                    return result;
                }
            }
        }

        public ValueTask<TResult> ExecuteAsync<TState, TResult>(
            string key, TState state, Func<TState, CancellationToken, ValueTask<TResult>> operation,
            CancellationToken cancellationToken = default) =>
            ExecuteAsync(key, token => operation(state, token), cancellationToken);

        public ValueTask<TResult> ExecuteAsync<TResult>(
            string key, Func<CancellationToken, ValueTask<TResult>> operation, Func<TResult, bool> shouldRetryResult,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public ValueTask<TResult> ExecuteAsync<TState, TResult>(
            string key, TState state, Func<TState, CancellationToken, ValueTask<TResult>> operation,
            Func<TResult, bool> shouldRetryResult, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public ValueTask ExecuteAsync(
            string key, Func<CancellationToken, ValueTask> operation, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public ValueTask ExecuteAsync<TState>(
            string key, TState state, Func<TState, CancellationToken, ValueTask> operation,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
