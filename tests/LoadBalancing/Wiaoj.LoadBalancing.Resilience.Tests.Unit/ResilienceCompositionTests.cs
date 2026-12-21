using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.LoadBalancing.Policies;
using Wiaoj.LoadBalancing.Resilience.Internal;
using Wiaoj.Resilience;

namespace Wiaoj.LoadBalancing.Resilience.Tests.Unit;

public sealed class ResilienceCompositionTests {
    private static readonly EndpointId A = EndpointId.From("a");
    private static readonly EndpointId B = EndpointId.From("b");
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Typed_pipeline_reference_wraps_dispatched_work() {
        var pipeline = new CountingPipeline();
        var circuit = new ScriptedCircuitBreaker();
        using ServiceProvider provider = Build(services => {
            services.AddWiaojResilience(resilience => {
                resilience.AddPipelinePolicy<WorkPolicy>(_ => pipeline);
                resilience.AddPolicy("shared", _ => circuit);
            });
            services.AddLoadBalancing(lb => lb.AddKeyedPool<string>("orders", pool => {
                pool.AddEndpoint(A, "a");
                pool.UseResilience(resilience => resilience.UsePipeline<WorkPolicy>().UseCircuitBreaker("shared"));
            }));
        });

        await ExecuteSuccess(provider, "orders");

        Assert.Equal(1, pipeline.Calls);
        Assert.Single(circuit.Keys);
    }

    [Fact]
    public void Keyed_pools_resolve_distinct_executor_instances() {
        // The circuit-key/state half is already covered by
        // ResilienceExecutorTests.Two_pools_with_the_same_endpoint_id_have_independent_circuit_scopes;
        // the uncovered claim here is only the keyed DI executor identity.
        var circuit = new ScriptedCircuitBreaker();
        using ServiceProvider provider = Build(services => {
            services.AddWiaojResilience(resilience => resilience.AddPolicy("shared", _ => circuit));
            services.AddLoadBalancing(lb => {
                lb.AddKeyedPool<string>("left", pool => {
                    pool.AddEndpoint(A, "a");
                    pool.UseResilience(resilience => resilience.UseCircuitBreaker("shared"));
                });
                lb.AddKeyedPool<string>("right", pool => {
                    pool.AddEndpoint(A, "a");
                    pool.UseResilience(resilience => resilience.UseCircuitBreaker("shared"));
                });
            });
        });

        Assert.NotSame(
            provider.GetRequiredKeyedService<ILoadBalancingResilientExecutor<string>>("left"),
            provider.GetRequiredKeyedService<ILoadBalancingResilientExecutor<string>>("right"));
    }

    [Fact]
    public async Task Circuit_refusal_does_not_feed_passive_health_and_each_backend_failure_is_counted_once() {
        var clock = new ManualClock();
        var pool = new EndpointPool<string>([new(A, "a") { MaxInFlight = 1 }], new EndpointPoolOptions {
            PassiveHealth = new PassiveHealthOptions {
                FailureThreshold = 2,
                FailureWindow = TimeSpan.FromMinutes(1),
                Cooldown = TimeSpan.FromMinutes(1)
            },
            TimeProvider = clock
        });
        var selector = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());
        var circuit = new ScriptedCircuitBreaker { FailureThreshold = 10 };
        var executor = new LoadBalancingResilienceExecutor<string>(
            selector, new LoadBalancingPoolId("pool"), circuit);

        circuit.Deny = true;
        Assert.True((await executor.ExecuteOnceAsync(default, Attempt(), Timeout, Failure)).IsCircuitDenied);
        Assert.True((await executor.ExecuteOnceAsync(default, Attempt(), Timeout, Failure)).IsCircuitDenied);
        circuit.Deny = false;

        // The two circuit refusals must not count as passive-health failures: one real failure
        // still has to leave the endpoint selectable.
        await executor.ExecuteOnceAsync(default, Attempt(), Timeout, Failure);
        var afterOne = await executor.ExecuteOnceAsync(default, Attempt(), Timeout, Success);
        Assert.True(afterOne.IsExecution);
        Assert.Equal(LoadBalancingExecutionStatus.Completed, afterOne.Execution.Status);

        // Two real failures reach the threshold exactly once and cool the endpoint.
        await executor.ExecuteOnceAsync(default, Attempt(), Timeout, Failure);
        await executor.ExecuteOnceAsync(default, Attempt(), Timeout, Failure);
        var cooled = await executor.ExecuteOnceAsync(default, Attempt(), Timeout, Success);
        Assert.True(cooled.IsExecution);
        Assert.Equal(LoadBalancingExecutionStatus.AdmissionDenied, cooled.Execution.Status);
        Assert.Equal(0, pool.Endpoints[0].InFlight);
    }

    [Fact]
    public async Task Passive_cooldown_excludes_the_endpoint_until_its_window_elapses() {
        var clock = new ManualClock();
        var pool = new EndpointPool<string>([new(A, "a") { MaxInFlight = 1 }], new EndpointPoolOptions {
            PassiveHealth = new PassiveHealthOptions {
                FailureThreshold = 1,
                FailureWindow = TimeSpan.FromMinutes(1),
                Cooldown = TimeSpan.FromMinutes(1)
            },
            TimeProvider = clock
        });
        var selector = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());
        var executor = new LoadBalancingResilienceExecutor<string>(
            selector, new LoadBalancingPoolId("pool"), new ScriptedCircuitBreaker { FailureThreshold = 10 });

        await executor.ExecuteOnceAsync(default, Attempt(), Timeout, Failure);
        var cooled = await executor.ExecuteOnceAsync(default, Attempt(), Timeout, Success);
        Assert.Equal(LoadBalancingExecutionStatus.AdmissionDenied, cooled.Execution.Status);

        clock.Advance(TimeSpan.FromMinutes(1) - TimeSpan.FromTicks(1));
        var stillCooling = await executor.ExecuteOnceAsync(default, Attempt(), Timeout, Success);
        Assert.Equal(LoadBalancingExecutionStatus.AdmissionDenied, stillCooling.Execution.Status);

        clock.Advance(TimeSpan.FromTicks(1));
        var recovered = await executor.ExecuteOnceAsync(default, Attempt(), Timeout, Success);
        Assert.Equal(LoadBalancingExecutionStatus.Completed, recovered.Execution.Status);
        Assert.Equal(0, pool.Endpoints[0].InFlight);
    }

    [Fact]
    public async Task Adapter_pipeline_retry_spends_one_shared_budget_and_reacquires_each_attempt() {
        RetryTrace unguarded = await RunRetryAsync(budget: null, maxRetryAttempts: 5);
        CountingBudget budget = new(RetryBudget.Local(2, TimeSpan.FromMinutes(1), TimeProvider.System));
        RetryTrace guarded = await RunRetryAsync(budget, maxRetryAttempts: 5);

        Assert.Equal(6, unguarded.Sends);
        Assert.Equal(3, guarded.Sends);
        // Each send selected again; only its own lease is in flight (no earlier attempt retained).
        Assert.Equal(guarded.Sends, guarded.Selections);
        Assert.All(guarded.InFlightBeforeSend, static inFlight => Assert.Equal(1, inFlight));
        Assert.Equal(guarded.Sends, guarded.Endpoints.Distinct().Count());
        Assert.Equal(2, budget.Admissions);
        Assert.Equal(3, budget.Checks);
    }

    [Fact]
    public async Task Intermediate_failure_is_observed_once_and_the_final_success_once() {
        var circuit = new ScriptedCircuitBreaker { FailureThreshold = 10 };
        var pool = new EndpointPool<string>([new(A, "a") { MaxInFlight = 1 }, new(B, "b") { MaxInFlight = 1 }]);
        var selector = new CountingSelector(new LoadBalancer<string>(pool, new RoundRobinPolicy<string>()));
        var pipeline = new ResultRetryPipeline(attempts: 2,
            retryWhen: static result => result is LoadBalancingResilienceResult<string> { IsExecution: true } execution
                && execution.Execution.Value == "failed");
        var executor = new LoadBalancingResilienceExecutor<string>(
            selector, new LoadBalancingPoolId("observe"), circuit, pipeline);
        int sends = 0;

        var result = await executor.ExecuteOnceAsync(default, Attempt(), Timeout, (_, _) => {
            sends++;
            return ValueTask.FromResult(sends == 1
                ? new LoadBalancingWorkResult<string>("failed", EndpointObservation.BackendFailure)
                : new LoadBalancingWorkResult<string>("ok", EndpointObservation.Responded));
        });

        Assert.Equal("ok", result.Execution.Value);
        Assert.Equal(2, sends);
        Assert.Equal(2, selector.Calls);
        ScriptedCircuitBreaker.Scope first = circuit.For(KeyFor("observe", A));
        ScriptedCircuitBreaker.Scope second = circuit.For(KeyFor("observe", B));
        Assert.Equal(1, first.FailuresRecorded);
        Assert.Equal(0, first.Successes);
        Assert.Equal(0, second.FailuresRecorded);
        Assert.Equal(1, second.Successes);
        Assert.All(pool.Endpoints, static endpoint => Assert.Equal(0, endpoint.InFlight));
    }

    [Fact]
    public async Task Each_retried_attempt_reaches_passive_health_once() {
        var clock = new ManualClock();
        var pool = new EndpointPool<string>([
            new(A, "a") { MaxInFlight = 1 },
            new(B, "b") { MaxInFlight = 1 }
        ], new EndpointPoolOptions {
            PassiveHealth = new PassiveHealthOptions {
                FailureThreshold = 2,
                FailureWindow = TimeSpan.FromMinutes(1),
                Cooldown = TimeSpan.FromMinutes(1)
            },
            TimeProvider = clock
        });
        var selector = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());
        var circuit = new ScriptedCircuitBreaker { FailureThreshold = 10 };
        var pipeline = new ResultRetryPipeline(attempts: 2, retryWhen: static result =>
            result is LoadBalancingResilienceResult<string> { IsExecution: true } execution
            && execution.Execution.Value == "failed");
        var executor = new LoadBalancingResilienceExecutor<string>(
            selector, new LoadBalancingPoolId("passive"), circuit, pipeline);
        int sends = 0;

        var result = await executor.ExecuteOnceAsync(default, Attempt(), Timeout, (_, _) => ValueTask.FromResult(
            ++sends == 1
                ? new LoadBalancingWorkResult<string>("failed", EndpointObservation.BackendFailure)
                : new LoadBalancingWorkResult<string>("ok", EndpointObservation.Responded)));

        Assert.Equal("ok", result.Execution.Value);
        // A recorded exactly one failure. A second one is needed to reach the threshold of two;
        // a double-counted first attempt would already have cooled A.
        Assert.True(pool.SetEnabled(B, false));
        var direct = new LoadBalancingResilienceExecutor<string>(
            selector, new LoadBalancingPoolId("passive"), circuit);
        var afterOne = await direct.ExecuteOnceAsync(default, Attempt(), Timeout,
            static (_, _) => ValueTask.FromResult(new LoadBalancingWorkResult<string>("probe")));
        Assert.Equal(LoadBalancingExecutionStatus.Completed, afterOne.Execution.Status);

        await direct.ExecuteOnceAsync(default, Attempt(), Timeout, Failure);
        var cooled = await direct.ExecuteOnceAsync(default, Attempt(), Timeout,
            static (_, _) => ValueTask.FromResult(new LoadBalancingWorkResult<string>("probe")));
        Assert.Equal(LoadBalancingExecutionStatus.AdmissionDenied, cooled.Execution.Status);
        Assert.All(pool.Endpoints, static endpoint => Assert.Equal(0, endpoint.InFlight));
    }

    [Fact]
    public async Task Endpoint_override_is_anchored_at_the_first_endpoint_while_attempts_reselect() {
        var circuit = new ScriptedCircuitBreaker { FailureThreshold = 10 };
        var pipeline = new ResultRetryPipeline(attempts: 2, retryWhen: static result =>
            result is LoadBalancingResilienceResult<string> { IsExecution: true } execution
            && execution.Execution.Value == "failed");
        using ServiceProvider provider = Build(services => {
            services.AddWiaojResilience(resilience => {
                resilience.AddPolicy("shared", _ => circuit);
                resilience.AddPipelinePolicy("endpoint-work", _ => pipeline);
            });
            services.AddLoadBalancing(lb => lb.AddKeyedPool<string>("orders", pool => {
                pool.AddEndpoint(A, "a", endpoint =>
                    endpoint.UseResilience(resilience => resilience.UsePipeline("endpoint-work")));
                pool.AddEndpoint(B, "b");
                pool.UseResilience(resilience => resilience.UseCircuitBreaker("shared"));
            }));
        });
        var executor = provider.GetRequiredKeyedService<ILoadBalancingResilientExecutor<string>>("orders");
        var pool = provider.GetRequiredKeyedService<IEndpointPool<string>>("orders");
        List<EndpointId> endpoints = [];
        List<int> totalInFlight = [];
        int sends = 0;

        var result = await executor.ExecuteOnceAsync(default, Attempt(), Timeout, (endpoint, _) => {
            sends++;
            endpoints.Add(endpoint == "a" ? A : B);
            totalInFlight.Add(pool.Endpoints.Sum(static state => state.InFlight));
            return ValueTask.FromResult(sends == 1
                ? new LoadBalancingWorkResult<string>("failed", EndpointObservation.BackendFailure)
                : new LoadBalancingWorkResult<string>("ok", EndpointObservation.Responded));
        });

        Assert.Equal("ok", result.Execution.Value);
        Assert.Equal(2, sends);
        // The probe is pinned into the first attempt, so the pipeline key names the endpoint that ran.
        Assert.Equal([A, B], endpoints);
        // The override is a logical-operation policy: the second send ran on B but the key stays A's.
        Assert.NotNull(pipeline.LastKey);
        Assert.Contains($":endpoint:{A.Value.Length}:{A.Value}", pipeline.LastKey, StringComparison.Ordinal);
        // Only the current attempt's lease is in flight before each send.
        Assert.Equal([1, 1], totalInFlight);
        Assert.Equal(1, circuit.For(KeyForRegistration("orders", A)).FailuresRecorded);
        Assert.Equal(1, circuit.For(KeyForRegistration("orders", B)).Successes);
        Assert.All(pool.Endpoints, static state => Assert.Equal(0, state.InFlight));
    }

    [Fact]
    public async Task Exhausting_every_endpoint_rethrows_the_exception_instead_of_swallowing_it() {
        var circuit = new ScriptedCircuitBreaker { FailureThreshold = 10 };
        var pipeline = new ResiliencePipelineBuilder()
            .AddRetry(new RetryStrategy(new RetryOptions { MaxRetryAttempts = 5, Delay = TimeSpan.Zero, Jitter = Wiaoj.Primitives.Percentage.Zero }))
            .Build();
        using ServiceProvider provider = Build(services => services.AddLoadBalancing(lb => lb.AddKeyedPool<string>("solo", pool => {
            pool.AddEndpoint(A, "a");
            pool.UseResilience(resilience => resilience.UseCircuitBreaker("shared"));
        })).AddWiaojResilience(resilience => resilience.AddPolicy("shared", _ => circuit)));
        var executor = provider.GetRequiredKeyedService<ILoadBalancingResilientExecutor<string>>("solo");
        InvalidOperationException original = new("origin down");

        Assert.Same(original, await Assert.ThrowsAsync<InvalidOperationException>(() =>
            executor.ExecuteOnceAsync(default, Attempt(), Timeout,
                (_, _) => ValueTask.FromException<LoadBalancingWorkResult<string>>(original)).AsTask()));
    }

    [Fact]
    public async Task ACircuitRefusalOnRetryRethrowsTheExceptionItRetried() {
        var circuit = new ScriptedCircuitBreaker { FailureThreshold = 10 };
        IResiliencePipeline pipeline = new ResiliencePipelineBuilder()
            .AddRetry(new RetryStrategy(new RetryOptions {
                MaxRetryAttempts = 1,
                Delay = TimeSpan.Zero,
                Jitter = Wiaoj.Primitives.Percentage.Zero
            }))
            .Build();
        using ServiceProvider provider = Build(services => {
            services.AddWiaojResilience(resilience => {
                resilience.AddPolicy("shared", _ => circuit);
                resilience.AddPipelinePolicy("work", _ => pipeline);
            });
            services.AddLoadBalancing(lb => lb.AddKeyedPool<string>("orders", pool => {
                pool.AddEndpoint(A, "a");
                pool.AddEndpoint(B, "b");
                pool.UseResilience(resilience => resilience.UsePipeline("work").UseCircuitBreaker("shared"));
            }));
        });
        // The retry's next endpoint is refused by its own open circuit.
        circuit.For(KeyForRegistration("orders", B)).State = CircuitState.Open;
        var executor = provider.GetRequiredKeyedService<ILoadBalancingResilientExecutor<string>>("orders");
        InvalidOperationException original = new("origin down");

        Assert.Same(original, await Assert.ThrowsAsync<InvalidOperationException>(() =>
            executor.ExecuteOnceAsync(default, Attempt(), Timeout,
                (_, _) => ValueTask.FromException<LoadBalancingWorkResult<string>>(original)).AsTask()));
    }

    [Fact]
    public async Task Concurrent_attempts_inside_one_bound_pipeline_are_rejected() {
        var circuit = new ScriptedCircuitBreaker { FailureThreshold = 10 };
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var pipeline = new ConcurrentPipeline(release);
        using ServiceProvider provider = Build(services => {
            services.AddWiaojResilience(resilience => {
                resilience.AddPolicy("shared", _ => circuit);
                resilience.AddPipelinePolicy("concurrent", _ => pipeline);
            });
            services.AddLoadBalancing(lb => lb.AddKeyedPool<string>("parallel", pool => {
                pool.AddEndpoint(A, "a");
                pool.AddEndpoint(B, "b");
                pool.UseResilience(resilience => resilience.UsePipeline("concurrent").UseCircuitBreaker("shared"));
            }));
        });
        var executor = provider.GetRequiredKeyedService<ILoadBalancingResilientExecutor<string>>("parallel");

        InvalidOperationException rejected = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            executor.ExecuteOnceAsync(default, Attempt(), Timeout,
                async (_, _) => {
                    await release.Task;
                    return new LoadBalancingWorkResult<string>("ok", EndpointObservation.Responded);
                }).AsTask());

        Assert.Contains("sequentially", rejected.Message, StringComparison.Ordinal);
    }

    private static string KeyForRegistration(object? serviceKey, EndpointId endpointId) =>
        LoadBalancingResilienceScope.EndpointKey(
            LoadBalancingResilienceScope.ForServiceKey(serviceKey), endpointId);

    private sealed record RetryTrace(int Sends, int Selections, int[] InFlightBeforeSend, EndpointId[] Endpoints);

    private static async Task<RetryTrace> RunRetryAsync(IRetryBudget? budget, int maxRetryAttempts) {
        // Enough endpoints that the shared budget, not route exhaustion, is what stops the retries.
        var pool = new EndpointPool<string>([.. Enumerable.Range(0, 6).Select(i =>
            new EndpointDefinition<string>(EndpointId.From($"e{i}"), $"e{i}") { MaxInFlight = 1 })]);
        var selector = new CountingSelector(new LoadBalancer<string>(pool, new FirstEligiblePolicy()));
        RetryOptions options = new() {
            MaxRetryAttempts = maxRetryAttempts,
            Delay = TimeSpan.Zero,
            Jitter = Wiaoj.Primitives.Percentage.Zero
        };
        if(budget is not null) {
            options.UseRetryBudget(budget);
        }

        IResiliencePipeline pipeline = ResiliencePipeline.Builder
            .AddRetry(new RetryStrategy(options))
            .Build();
        var executor = new LoadBalancingResilienceExecutor<string>(
            selector, new LoadBalancingPoolId("budget"), new ScriptedCircuitBreaker(), pipeline);
        List<int> inFlight = [];
        List<EndpointId> endpoints = [];
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            executor.ExecuteOnceAsync(default, Attempt(), Timeout, (endpoint, _) => {
                inFlight.Add(pool.Endpoints.Sum(static candidate => candidate.InFlight));
                endpoints.Add(EndpointId.From(endpoint));
                return ValueTask.FromException<LoadBalancingWorkResult<string>>(new InvalidOperationException("origin down"));
            }).AsTask());
        Assert.All(pool.Endpoints, static endpoint => Assert.Equal(0, endpoint.InFlight));
        return new(inFlight.Count, selector.Calls, [.. inFlight], [.. endpoints]);
    }

    private static string KeyFor(string poolId, EndpointId endpointId) =>
        LoadBalancingResilienceScope.EndpointKey(
            LoadBalancingResilienceScope.ForPoolId(new LoadBalancingPoolId(poolId)), endpointId);

    private static ServiceProvider Build(Action<IServiceCollection> configure) {
        var services = new ServiceCollection();
        configure(services);
        return services.BuildServiceProvider();
    }

    private static LoadBalancingAttemptId Attempt() => new("attempt");

    private static ValueTask<LoadBalancingResilienceResult<string>> ExecuteSuccess(IServiceProvider provider, string key) =>
        provider.GetRequiredKeyedService<ILoadBalancingResilientExecutor<string>>(key)
            .ExecuteOnceAsync(default, Attempt(), Timeout,
                static (_, token) => {
                    token.ThrowIfCancellationRequested();
                    return ValueTask.FromResult(new LoadBalancingWorkResult<string>("ok", EndpointObservation.Responded));
                });

    private static ValueTask<LoadBalancingResilienceResult<string>> ExecuteFailure(IServiceProvider provider, string key) =>
        provider.GetRequiredKeyedService<ILoadBalancingResilientExecutor<string>>(key)
            .ExecuteOnceAsync(default, Attempt(), Timeout,
                static (_, token) => {
                    token.ThrowIfCancellationRequested();
                    return ValueTask.FromResult(new LoadBalancingWorkResult<string>("failed", EndpointObservation.BackendFailure));
                });

    private static ValueTask<LoadBalancingWorkResult<string>> Success(string endpoint, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        return ValueTask.FromResult(new LoadBalancingWorkResult<string>("ok", EndpointObservation.Responded));
    }

    private static ValueTask<LoadBalancingWorkResult<string>> Failure(string endpoint, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        return ValueTask.FromResult(new LoadBalancingWorkResult<string>("failed", EndpointObservation.BackendFailure));
    }

    private sealed class WorkPolicy;

    private sealed class CountingBudget(IRetryBudget inner) : IRetryBudget {
        private int _checks, _admissions;
        public int Checks => Volatile.Read(ref this._checks);
        public int Admissions => Volatile.Read(ref this._admissions);

        public async ValueTask<bool> TrySpendAsync(CancellationToken cancellationToken) {
            Interlocked.Increment(ref this._checks);
            bool admitted = await inner.TrySpendAsync(cancellationToken);
            if(admitted) {
                Interlocked.Increment(ref this._admissions);
            }

            return admitted;
        }
    }

    private sealed class ResultRetryPipeline(int attempts, Func<object?, bool> retryWhen) : IResiliencePipeline {
        public string? LastKey { get; private set; }

        public async ValueTask<TResult> ExecuteAsync<TResult>(
            string key, Func<CancellationToken, ValueTask<TResult>> operation, CancellationToken cancellationToken = default) {
            this.LastKey = key;
            for(int attempt = 1; ; attempt++) {
                TResult result = await operation(cancellationToken);
                if(attempt >= attempts || !retryWhen(result)) {
                    return result;
                }
            }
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

    // Always takes the first eligible endpoint: absent exclusion it would reselect the same one.
    private sealed class FirstEligiblePolicy : ILoadBalancingPolicy<string> {
        public string Name => nameof(FirstEligiblePolicy);

        public IEndpointState<string>? Select(ReadOnlySpan<IEndpointState<string>> eligibleCandidates, in LoadBalancingContext context) =>
            eligibleCandidates.IsEmpty ? null : eligibleCandidates[0];
    }

    // Invokes its callback twice at the same time, like a hedge would.
    private sealed class ConcurrentPipeline(TaskCompletionSource release) : IResiliencePipeline {
        public async ValueTask<TResult> ExecuteAsync<TResult>(
            string key, Func<CancellationToken, ValueTask<TResult>> operation, CancellationToken cancellationToken = default) {
            Task<TResult> first = operation(cancellationToken).AsTask();
            await Task.Yield();
            Exception? failure = null;
            try {
                await operation(cancellationToken);
            } catch(Exception error) {
                failure = error;
            }

            release.TrySetResult();
            TResult result = await first;
            if(failure is not null) {
                throw failure;
            }

            return result;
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

    private sealed class CountingSelector(ILoadBalancer<string> inner) : ILoadBalancer<string> {
        private int _calls;
        public int Calls => Volatile.Read(ref this._calls);
        public string PolicyName => inner.PolicyName;

        public bool TryAcquire(in LoadBalancingContext context, [NotNullWhen(true)] out ILoadBalancerLease<string>? lease) {
            Interlocked.Increment(ref this._calls);
            return inner.TryAcquire(in context, out lease);
        }
    }

    private sealed class ManualClock : TimeProvider {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => this._ticks;
        public override DateTimeOffset GetUtcNow() => new(this._ticks, TimeSpan.Zero);
        public void Advance(TimeSpan elapsed) => this._ticks += elapsed.Ticks;
    }
}
