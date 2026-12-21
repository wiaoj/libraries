using Microsoft.Extensions.DependencyInjection;
using Wiaoj.DistributedCounter;
using Wiaoj.LoadBalancing.Resilience.DependencyInjection;
using Wiaoj.LoadBalancing.Resilience.Internal;
using Wiaoj.Resilience;

namespace Wiaoj.LoadBalancing.Resilience.Tests.Unit;

public sealed class ResilienceBindingTests {
    private static readonly EndpointId A = EndpointId.From("a");
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Fact]
    public void Callback_builders_return_their_parent_and_registry_is_registered_once() {
        var services = new ServiceCollection();
        services.AddWiaojResilience(resilience => resilience.AddPolicy("shared", _ => new ScriptedCircuitBreaker()));
        ILoadBalancingPoolBuilder<string>? capturedPool = null;
        ILoadBalancingEndpointBuilder<string>? capturedEndpoint = null;

        services.AddLoadBalancing(lb => lb.AddKeyedPool<string>("orders", pool => {
            capturedPool = pool;
            Assert.Same(pool, pool.UseResilience(resilience => resilience.UseCircuitBreaker("shared")));
            pool.UseResilience(resilience => resilience.UseCircuitBreaker("shared"));
            pool.AddEndpoint(A, "a", endpoint => {
                capturedEndpoint = endpoint;
                Assert.Same(endpoint, endpoint.UseResilience(resilience => resilience.UseCircuitBreaker("shared")));
            });
        }));

        Assert.NotNull(capturedPool);
        Assert.NotNull(capturedEndpoint);
        Assert.Single(services, descriptor =>
            descriptor.ServiceType == typeof(LoadBalancingResilienceRegistry<string>));
    }

    [Fact]
    public async Task Endpoint_binding_overrides_the_pool_binding_for_that_endpoint_only() {
        var poolCircuit = new ScriptedCircuitBreaker();
        var endpointCircuit = new ScriptedCircuitBreaker();
        var pipeline = new CountingPipeline();
        using ServiceProvider provider = Build(services => {
            services.AddWiaojResilience(resilience => {
                resilience.AddPolicy("pool", _ => poolCircuit);
                resilience.AddPolicy("endpoint", _ => endpointCircuit);
                resilience.AddPipelinePolicy("work", _ => pipeline);
            });
            services.AddLoadBalancing(lb => {
                lb.AddKeyedPool<string>("override", pool => {
                    // Endpoint first: the pool binding is configured later and must still merge in.
                    pool.AddEndpoint(A, "a", endpoint =>
                        endpoint.UseResilience(resilience => resilience.UseCircuitBreaker("endpoint")));
                    pool.UseResilience(resilience => resilience.UsePipeline("work").UseCircuitBreaker("pool"));
                });
                lb.AddKeyedPool<string>("pool-only", pool => {
                    pool.UseResilience(resilience => resilience.UseCircuitBreaker("pool"));
                    pool.AddEndpoint(A, "a");
                });
            });
        });

        await ExecuteFailure(provider, "override");
        Assert.Single(endpointCircuit.Keys);
        Assert.Empty(poolCircuit.Keys);
        Assert.Equal(1, pipeline.Calls);

        await ExecuteFailure(provider, "pool-only");
        Assert.Single(poolCircuit.Keys);
        Assert.Equal(1, pipeline.Calls);
    }

    [Fact]
    public void Endpoint_pipeline_override_is_marked_by_policy_identity_not_factory_result() {
        var poolPipeline = new CountingPipeline();
        var endpointPipeline = new CountingPipeline();
        using ServiceProvider provider = Build(services => {
            services.AddWiaojResilience(resilience => {
                resilience.AddPipelinePolicy("pool", _ => poolPipeline);
                resilience.AddPipelinePolicy("endpoint", _ => endpointPipeline);
            });
            services.AddLoadBalancing(lb => lb.AddKeyedPool<string>("orders", pool => {
                pool.AddEndpoint(A, "a", endpoint =>
                    endpoint.UseResilience(resilience => resilience.UsePipeline("endpoint")));
                pool.UseResilience(resilience => resilience.UsePipeline("pool"));
            }));
        });

        var registry = provider.GetRequiredService<LoadBalancingResilienceRegistry<string>>();
        Assert.True(registry.Get("orders").Resolve(A).PipelineIsEndpointOverride);
        // An endpoint with no pipeline binding inherits the pool policy and is not an override.
        Assert.False(registry.Get("orders").Resolve(EndpointId.From("other")).PipelineIsEndpointOverride);
    }

    [Fact]
    public async Task Endpoint_only_pipeline_still_runs_when_the_pool_has_none() {
        var pipeline = new CountingPipeline();
        using ServiceProvider provider = Build(services => {
            services.AddWiaojResilience(resilience => resilience.AddPipelinePolicy("work", _ => pipeline));
            services.AddLoadBalancing(lb => lb.AddKeyedPool<string>("orders", pool => {
                pool.AddEndpoint(A, "a", endpoint =>
                    endpoint.UseResilience(resilience => resilience.UsePipeline("work")));
            }));
        });

        await ExecuteSuccess(provider, "orders");

        Assert.Equal(1, pipeline.Calls);
    }

    [Fact]
    public async Task Typed_circuit_reference_resolves_its_policy_and_keyed_scopes_stay_independent() {
        // Named circuit references are covered by Endpoint_binding_overrides_the_pool_binding...;
        // the strongly-typed circuit reference and its keyed scope isolation were not.
        using ServiceProvider provider = Build(services => {
            services.AddDistributedCounter(counter => counter.UseInMemory());
            services.AddWiaojResilience(resilience => resilience.AddConsecutiveBreaker<TypedCircuit>(options => {
                options.FailureThreshold = 1;
                options.BreakDuration = TimeSpan.FromMinutes(1);
            }));
            services.AddLoadBalancing(lb => {
                lb.AddKeyedPool<string>("left", pool => {
                    pool.AddEndpoint(A, "a");
                    pool.UseResilience(resilience => resilience.UseCircuitBreaker<TypedCircuit>());
                });
                lb.AddKeyedPool<string>("right", pool => {
                    pool.AddEndpoint(A, "a");
                    pool.UseResilience(resilience => resilience.UseCircuitBreaker<TypedCircuit>());
                });
            });
        });
        ICircuitBreaker<TypedCircuit> typed = provider.GetRequiredService<ICircuitBreaker<TypedCircuit>>();
        CancellationToken ct = TestContext.Current.CancellationToken;

        await ExecuteFailure(provider, "left");

        Assert.Equal(CircuitState.Open, await typed.GetStateAsync(EndpointKey("left", A), ct));
        Assert.Equal(CircuitState.Closed, await typed.GetStateAsync(EndpointKey("right", A), ct));
        await ExecuteSuccess(provider, "right");
    }

    private static string EndpointKey(string serviceKey, EndpointId endpointId) =>
        LoadBalancingResilienceScope.EndpointKey(
            LoadBalancingResilienceScope.ForServiceKey(serviceKey), endpointId);

    private sealed class TypedCircuit { }

    [Fact]
    public async Task Named_pipeline_reference_wraps_dispatched_work() {
        var pipeline = new CountingPipeline();
        var circuit = new ScriptedCircuitBreaker();
        using ServiceProvider provider = Build(services => {
            services.AddWiaojResilience(resilience => {
                resilience.AddPolicy("shared", _ => circuit);
                resilience.AddPipelinePolicy("work", _ => pipeline);
            });
            services.AddLoadBalancing(lb => lb.AddKeyedPool<string>("orders", pool => {
                pool.AddEndpoint(A, "a");
                pool.UseResilience(resilience => resilience.UsePipeline("work").UseCircuitBreaker("shared"));
            }));
        });

        await ExecuteSuccess(provider, "orders");

        Assert.Equal(1, pipeline.Calls);
        Assert.Single(circuit.Keys);
    }

    private static ServiceProvider Build(Action<IServiceCollection> configure) {
        var services = new ServiceCollection();
        configure(services);
        return services.BuildServiceProvider();
    }

    private static ValueTask<LoadBalancingResilienceResult<string>> ExecuteFailure(
        IServiceProvider provider, string key) =>
        provider.GetRequiredKeyedService<ILoadBalancingResilientExecutor<string>>(key)
            .ExecuteOnceAsync(default, new("attempt"), Timeout,
                static (_, token) => {
                    token.ThrowIfCancellationRequested();
                    return ValueTask.FromResult(
                        new LoadBalancingWorkResult<string>("failed", EndpointObservation.BackendFailure));
                });

    private static ValueTask<LoadBalancingResilienceResult<string>> ExecuteSuccess(
        IServiceProvider provider, string key) =>
        provider.GetRequiredKeyedService<ILoadBalancingResilientExecutor<string>>(key)
            .ExecuteOnceAsync(default, new("attempt"), Timeout,
                static (_, token) => {
                    token.ThrowIfCancellationRequested();
                    return ValueTask.FromResult(
                        new LoadBalancingWorkResult<string>("ok", EndpointObservation.Responded));
                });
}
