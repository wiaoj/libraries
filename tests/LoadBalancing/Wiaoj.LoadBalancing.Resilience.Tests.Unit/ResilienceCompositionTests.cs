using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.LoadBalancing.Policies;
using Wiaoj.Resilience;

namespace Wiaoj.LoadBalancing.Resilience.Tests.Unit;

public sealed class ResilienceCompositionTests {
    private static readonly EndpointId A = EndpointId.From("a");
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

    // Characterization of the adapter lease path (open #593 criterion): retries inside the bound
    // pipeline spend one shared budget while the same endpoint lease stays held.
    [Fact]
    public async Task Adapter_pipeline_retry_spends_one_shared_budget_while_holding_one_lease() {
        (int unguardedSends, _) = await RunRetryAsync(budget: null, maxRetryAttempts: 5);
        CountingBudget budget = new(RetryBudget.Local(2, TimeSpan.FromMinutes(1), TimeProvider.System));
        (int guardedSends, int selections) = await RunRetryAsync(budget, maxRetryAttempts: 5);

        Assert.Equal(6, unguardedSends);
        Assert.Equal(3, guardedSends);
        Assert.Equal(1, selections); // one lease for all retries; reselection is the open criterion.
        Assert.Equal(2, budget.Admissions);
        Assert.Equal(3, budget.Checks);
    }

    private static async Task<(int Sends, int Selections)> RunRetryAsync(IRetryBudget? budget, int maxRetryAttempts) {
        var pool = new EndpointPool<string>([new(A, "a") { MaxInFlight = 1 }]);
        var selector = new CountingSelector(new LoadBalancer<string>(pool, new RoundRobinPolicy<string>()));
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
        int sends = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            executor.ExecuteOnceAsync(default, Attempt(), Timeout, (_, _) => {
                sends++;
                return ValueTask.FromException<LoadBalancingWorkResult<string>>(new InvalidOperationException("origin down"));
            }).AsTask());
        Assert.Equal(0, pool.Endpoints[0].InFlight);
        return (sends, selector.Calls);
    }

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
