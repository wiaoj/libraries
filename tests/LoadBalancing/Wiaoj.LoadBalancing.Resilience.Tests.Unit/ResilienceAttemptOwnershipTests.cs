using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Wiaoj.DistributedCounter;
using Wiaoj.LoadBalancing.Policies;
using Wiaoj.LoadBalancing.Resilience.Internal;
using Wiaoj.Resilience;

namespace Wiaoj.LoadBalancing.Resilience.Tests.Unit;

public sealed class ResilienceAttemptOwnershipTests {
    private static readonly EndpointId A = EndpointId.From("a");
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static LoadBalancingAttemptId Attempt() => new("attempt");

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
    public async Task Cancelled_work_that_settled_returns_its_half_open_probe() {
        // CircuitDispatchCancellationTests covers a dispatched probe that is still running; this
        // covers an operation that observes cancellation and settles, through the adapter.
        // Repeated 50 times because the release is a lease claim.
        FakeTimeProvider clock = new();
        (ServiceProvider provider, ICircuitBreaker breaker, string circuitKey, ILoadBalancingResilientExecutor<string> executor) =
            await CreateHalfOpenProbeAsync(clock);
        using(provider) {
            for(int round = 0; round < 50; round++) {
                using CancellationTokenSource caller = CancellationTokenSource.CreateLinkedTokenSource(Ct);
                TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
                Task execution = executor.ExecuteOnceAsync(default, Attempt(), Timeout, async (_, token) => {
                    entered.TrySetResult();
                    await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, token);
                    return new LoadBalancingWorkResult<string>("unreachable");
                }, caller.Token).AsTask();
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
                await caller.CancelAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => execution);

                CircuitProbeLease availableProbe = await WaitForProbeAsync(breaker, circuitKey);
                await availableProbe.ReleaseAsync();
            }

            var next = await executor.ExecuteOnceAsync(default, Attempt(), Timeout,
                static (_, _) => ValueTask.FromResult(new LoadBalancingWorkResult<string>("next", EndpointObservation.Responded)));
            Assert.True(next.IsExecution);
            Assert.Equal(LoadBalancingExecutionStatus.Completed, next.Execution.Status);
        }
    }

    [Fact]
    public async Task Still_running_cancelled_work_keeps_its_probe_until_it_settles() {
        FakeTimeProvider clock = new();
        (ServiceProvider provider, ICircuitBreaker breaker, string circuitKey, ILoadBalancingResilientExecutor<string> executor) =
            await CreateHalfOpenProbeAsync(clock);
        using(provider) {
            using CancellationTokenSource caller = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task execution = executor.ExecuteOnceAsync(default, Attempt(), Timeout, async (_, _) => {
                entered.TrySetResult();
                await release.Task; // Deliberately ignores the token.
                // No observation: the deferred release, not a circuit outcome, must return the probe.
                return new LoadBalancingWorkResult<string>("done");
            }, caller.Token).AsTask();
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
            await caller.CancelAsync();

            // The attempt is detached but still running, so its probe must stay claimed.
            CircuitProbeLease during = await breaker.TryAcquireProbeAsync(circuitKey, Ct);
            Assert.False(during.Decision.IsAllowed);

            release.TrySetResult();
            try {
                await execution.WaitAsync(TimeSpan.FromSeconds(5), Ct);
            } catch(OperationCanceledException) {
                // The caller already left; the lease release is what matters.
            }

            // No OnSuccess/OnFailure ran (the result has no observation), so the circuit is still
            // half-open and only ReleaseWhenSettledAsync can have freed the probe.
            Assert.Equal(CircuitState.HalfOpen, await breaker.GetStateAsync(circuitKey, Ct));
            CircuitProbeLease after = await WaitForProbeAsync(breaker, circuitKey);
            await after.ReleaseAsync();
        }
    }

    private static async Task<(ServiceProvider Provider, ICircuitBreaker Breaker, string CircuitKey,
        ILoadBalancingResilientExecutor<string> Executor)> CreateHalfOpenProbeAsync(FakeTimeProvider clock) {
        ServiceCollection services = new();
        services.AddSingleton<TimeProvider>(clock);
        services.AddDistributedCounter(counter => counter.UseInMemory());
        services.AddWiaojResilience(resilience => resilience.AddConsecutiveBreaker("probe", options => {
            options.FailureThreshold = 2;
            options.BreakDuration = TimeSpan.FromSeconds(30);
        }));
        services.AddLoadBalancing(lb => lb.AddKeyedPool<string>("probe-pool", pool => {
            pool.AddEndpoint(A, "a");
            pool.UseResilience(resilience => resilience.UseCircuitBreaker("probe"));
        }));
        ServiceProvider provider = services.BuildServiceProvider();
        ICircuitBreaker breaker = provider.GetRequiredService<ICircuitBreakerFactory>().Create("probe");
        string circuitKey = LoadBalancingResilienceScope.EndpointKey(
            LoadBalancingResilienceScope.ForServiceKey("probe-pool"), A);
        await breaker.OnFailureAsync(circuitKey, Ct);
        await breaker.OnFailureAsync(circuitKey, Ct);
        clock.Advance(TimeSpan.FromSeconds(31));
        return (provider, breaker, circuitKey,
            provider.GetRequiredKeyedService<ILoadBalancingResilientExecutor<string>>("probe-pool"));
    }

    // The release runs on the detached owner's continuation, which is not exposed. Poll a bound
    // generous against an in-memory CAS rather than waiting for the probe lease expiry.
    private static async Task<CircuitProbeLease> WaitForProbeAsync(ICircuitBreaker breaker, string key) {
        for(int check = 0; check < 200; check++) {
            CircuitProbeLease probe = await breaker.TryAcquireProbeAsync(key, Ct);
            if(probe.Decision.IsAllowed)
                return probe;
            await Task.Delay(5, Ct);
        }

        throw new Xunit.Sdk.XunitException("The settled attempt's probe was not released.");
    }

    // Both retry kinds must stop: the settled attempt is reported through a distinguished
    // exception, so a result predicate never receives a retryable result.
    [Theory]
    [InlineData(false, 1, 1)]
    [InlineData(true, 1, 1)]
    public async Task Inner_timeout_attempt_is_not_retried_by_exception_or_result_strategies(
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
