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

    [Fact]
    public async Task Inner_timeout_does_not_let_the_retry_acquire_a_second_lease() {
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
        IResiliencePipeline pipeline = ResiliencePipeline.Builder
            .AddRetry(new RetryStrategy(retry, clock))
            .AddTimeout(TimeSpan.FromMilliseconds(50))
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
            Assert.Equal(1, Volatile.Read(ref sends));
            Assert.Equal(1, Volatile.Read(ref maxInFlight));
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
}
