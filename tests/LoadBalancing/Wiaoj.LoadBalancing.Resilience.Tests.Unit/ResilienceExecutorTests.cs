using Wiaoj.LoadBalancing.Policies;
using Wiaoj.LoadBalancing.Resilience.Internal;
using Wiaoj.Resilience;

namespace Wiaoj.LoadBalancing.Resilience.Tests.Unit;

public sealed class ResilienceExecutorTests {
    private static readonly EndpointId A = EndpointId.From("a");
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Two_pools_with_the_same_endpoint_id_have_independent_circuit_scopes() {
        var circuit = new ScriptedCircuitBreaker();
        Fixture left = Create("left", circuit);
        Fixture right = Create("right", circuit);

        await left.Executor.ExecuteOnceAsync(default, Attempt(), Timeout, Failure);
        await right.Executor.ExecuteOnceAsync(default, Attempt(), Timeout, Success);

        Assert.Equal(2, circuit.Keys.Count);
        string leftKey = Assert.Single(circuit.Keys, key => key.Contains("left", StringComparison.Ordinal));
        string rightKey = Assert.Single(circuit.Keys, key => key.Contains("right", StringComparison.Ordinal));
        Assert.NotEqual(leftKey, rightKey);
        Assert.Equal(CircuitState.Open, circuit.For(leftKey).State);
        Assert.Equal(CircuitState.Closed, circuit.For(rightKey).State);
    }

    [Fact]
    public async Task Denied_circuit_releases_the_lease_and_records_no_backend_failure() {
        Fixture fixture = Create();
        fixture.Circuit.Deny = true;

        var result = await fixture.Executor.ExecuteOnceAsync(default, Attempt(), Timeout, Failure);

        Assert.True(result.IsCircuitDenied);
        Assert.False(result.IsExecution);
        Assert.Equal(A, result.Rejection!.Value.EndpointId);
        Assert.Equal(0, fixture.Pool.Endpoints[0].InFlight);
        ScriptedCircuitBreaker.Scope scope = Assert.Single(
            fixture.Circuit.Keys.Select(fixture.Circuit.For));
        Assert.Equal(1, scope.Acquires);
        Assert.Equal(1, scope.StateReads); // GetState is consulted as a hint.
        Assert.Equal(0, scope.FailuresRecorded);
        Assert.Equal(0, scope.Probes);
    }

    [Fact]
    public async Task A_closed_state_hint_cannot_bypass_the_final_acquire_decision() {
        Fixture fixture = Create();
        fixture.Circuit.Deny = true;

        var result = await fixture.Executor.ExecuteOnceAsync(default, Attempt(), Timeout, Success);

        Assert.True(result.IsCircuitDenied);
        ScriptedCircuitBreaker.Scope scope = Assert.Single(fixture.Circuit.Keys.Select(fixture.Circuit.For));
        Assert.Equal(CircuitState.Closed, scope.State);
        Assert.Equal(1, scope.StateReads);
        Assert.Equal(1, scope.Acquires);
    }

    [Fact]
    public async Task Caller_cancellation_does_not_record_a_backend_failure() {
        Fixture fixture = Create();
        using var caller = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            fixture.Executor.ExecuteOnceAsync(default, Attempt(), Timeout,
                (_, token) => {
                    caller.Cancel();
                    token.ThrowIfCancellationRequested();
                    return Success(default!, token);
                }, caller.Token).AsTask());

        ScriptedCircuitBreaker.Scope scope = Assert.Single(fixture.Circuit.Keys.Select(fixture.Circuit.For));
        Assert.Equal(0, scope.FailuresRecorded);
        Assert.Equal(0, scope.Probes);
        Assert.Equal(0, fixture.Pool.Endpoints[0].InFlight);
    }

    [Fact]
    public async Task Quota_refusal_does_not_record_a_backend_failure() {
        Fixture fixture = Create();

        var result = await fixture.Executor.ExecuteOnceAsync(default, Attempt(), Timeout,
            static (_, _) => ValueTask.FromResult(new LoadBalancingWorkResult<string>("quota-denied")));

        Assert.True(result.IsExecution);
        Assert.Equal(LoadBalancingExecutionStatus.Completed, result.Execution.Status);
        Assert.Equal("quota-denied", result.Execution.Value);
        ScriptedCircuitBreaker.Scope scope = Assert.Single(fixture.Circuit.Keys.Select(fixture.Circuit.For));
        Assert.Equal(0, scope.FailuresRecorded);
        Assert.Equal(0, scope.Successes);
        Assert.Equal(0, fixture.Pool.Endpoints[0].InFlight);
    }

    [Fact]
    public async Task Admission_denial_never_reaches_the_circuit() {
        Fixture fixture = Create();
        Assert.True(fixture.Pool.SetEnabled(A, false));

        var result = await fixture.Executor.ExecuteOnceAsync(default, Attempt(), Timeout, Failure);

        Assert.True(result.IsExecution);
        Assert.Equal(LoadBalancingExecutionStatus.AdmissionDenied, result.Execution.Status);
        Assert.Empty(fixture.Circuit.Keys);
        Assert.Equal(0, fixture.Pool.Endpoints[0].InFlight);
    }

    [Fact]
    public async Task Half_open_probe_is_released_after_a_success_or_failure() {
        Fixture success = Create();
        ScriptedCircuitBreaker.Scope successScope = SetHalfOpen(success);
        await success.Executor.ExecuteOnceAsync(default, Attempt(), Timeout, Success);
        Assert.Equal(0, successScope.Probes);
        Assert.Equal(1, successScope.Successes);
        Assert.Equal(0, success.Pool.Endpoints[0].InFlight);

        Fixture failure = Create();
        ScriptedCircuitBreaker.Scope failureScope = SetHalfOpen(failure);
        await failure.Executor.ExecuteOnceAsync(default, Attempt(), Timeout, Failure);
        Assert.Equal(0, failureScope.Probes);
        Assert.Equal(1, failureScope.FailuresRecorded);
        Assert.Equal(0, failure.Pool.Endpoints[0].InFlight);
    }

    [Fact]
    public async Task Cancellation_before_dispatch_claims_no_probe_and_leaves_no_lease() {
        Fixture fixture = Create();
        using var caller = new CancellationTokenSource();
        caller.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            fixture.Executor.ExecuteOnceAsync(default, Attempt(), Timeout, Success, caller.Token).AsTask());

        Assert.Empty(fixture.Circuit.Keys);
        Assert.Equal(0, fixture.Pool.Endpoints[0].InFlight);
    }

    [Fact]
    public async Task Bound_pipeline_wraps_dispatched_work_once() {
        var pipeline = new CountingPipeline();
        Fixture fixture = Create(pipeline: pipeline);

        var result = await fixture.Executor.ExecuteOnceAsync(default, Attempt(), Timeout, Success);

        Assert.Equal(LoadBalancingExecutionStatus.Completed, result.Execution.Status);
        Assert.Equal(1, pipeline.Calls);
        ScriptedCircuitBreaker.Scope scope = Assert.Single(fixture.Circuit.Keys.Select(fixture.Circuit.For));
        Assert.Equal(1, scope.Successes);
        Assert.Equal(0, fixture.Pool.Endpoints[0].InFlight);
    }

    [Fact]
    public async Task Operation_exception_returns_the_claimed_probe_without_recording_a_failure() {
        Fixture fixture = Create();
        ScriptedCircuitBreaker.Scope scope = SetHalfOpen(fixture);
        InvalidOperationException original = new("unclassified");

        Assert.Same(original, await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Executor.ExecuteOnceAsync(default, Attempt(), Timeout,
                (_, _) => ValueTask.FromException<LoadBalancingWorkResult<string>>(original)).AsTask()));

        Assert.Equal(0, scope.Probes);
        Assert.Equal(0, scope.FailuresRecorded);
        Assert.Equal(0, scope.Successes);
        Assert.Equal(0, fixture.Pool.Endpoints[0].InFlight);
    }

    private static ScriptedCircuitBreaker.Scope SetHalfOpen(Fixture fixture) {
        string key = LoadBalancingResilienceScope.EndpointKey(
            LoadBalancingResilienceScope.ForPoolId(new LoadBalancingPoolId(fixture.PoolId)), A);
        ScriptedCircuitBreaker.Scope scope = fixture.Circuit.For(key);
        scope.State = CircuitState.HalfOpen;
        return scope;
    }

    private static Fixture Create(string poolId = "pool", ScriptedCircuitBreaker? circuit = null,
        IResiliencePipeline? pipeline = null) {
        var pool = new EndpointPool<string>([new(A, "a") { MaxInFlight = 1 }]);
        var selector = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());
        circuit ??= new ScriptedCircuitBreaker();
        var executor = new LoadBalancingResilienceExecutor<string>(
            selector, new LoadBalancingPoolId(poolId), circuit, pipeline);
        return new(poolId, pool, circuit, executor);
    }

    private static LoadBalancingAttemptId Attempt() => new("attempt");

    private static ValueTask<LoadBalancingWorkResult<string>> Success(
        string endpoint, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(new LoadBalancingWorkResult<string>("ok", EndpointObservation.Responded));
    }

    private static ValueTask<LoadBalancingWorkResult<string>> Failure(
        string endpoint, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(new LoadBalancingWorkResult<string>("failed", EndpointObservation.BackendFailure));
    }

    [Fact]
    public async Task Operation_exception_records_no_circuit_or_passive_health_observation() {
        // An unclassified exception can be caller cancellation, a local bug or a backend fault. The
        // adapter has no lease-aware sink to report passive health, and guessing would double-punish
        // the transport layer that owns status classification. It records nothing instead.
        var pool = new EndpointPool<string>([new(A, "a") { MaxInFlight = 1 }], new EndpointPoolOptions {
            PassiveHealth = new PassiveHealthOptions {
                FailureThreshold = 1,
                FailureWindow = TimeSpan.FromMinutes(1),
                Cooldown = TimeSpan.FromMinutes(1)
            },
            TimeProvider = TimeProvider.System
        });
        var selector = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());
        var circuit = new ScriptedCircuitBreaker { FailureThreshold = 10 };
        var executor = new LoadBalancingResilienceExecutor<string>(
            selector, new LoadBalancingPoolId("exceptions"), circuit);
        InvalidOperationException original = new("unclassified");

        Assert.Same(original, await Assert.ThrowsAsync<InvalidOperationException>(() =>
            executor.ExecuteOnceAsync(default, Attempt(), Timeout,
                (_, _) => ValueTask.FromException<LoadBalancingWorkResult<string>>(original)).AsTask()));
        ScriptedCircuitBreaker.Scope scope = Assert.Single(circuit.Keys.Select(circuit.For));
        Assert.Equal(0, scope.FailuresRecorded);
        Assert.Equal(0, scope.Successes);

        // A passive-health failure with threshold one would have cooled the endpoint and denied this.
        var probe = await executor.ExecuteOnceAsync(default, Attempt(), Timeout,
            static (_, _) => ValueTask.FromResult(new LoadBalancingWorkResult<string>("probe")));
        Assert.Equal(LoadBalancingExecutionStatus.Completed, probe.Execution.Status);
        Assert.Equal(0, pool.Endpoints[0].InFlight);
    }

    private sealed record Fixture(
        string PoolId, EndpointPool<string> Pool, ScriptedCircuitBreaker Circuit,
        LoadBalancingResilienceExecutor<string> Executor);
}
