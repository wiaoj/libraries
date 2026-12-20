using Microsoft.Extensions.DependencyInjection;
using Wiaoj.DistributedCounter;

namespace Wiaoj.Resilience.Tests.Unit.Pipeline;

public sealed class ResiliencePipelineInspectionTests {
    [Fact]
    public async Task Built_plan_matches_step_order_without_touching_strategies_or_resolving_again() {
        int factoryCalls = 0;
        var breaker = new CountingBreaker();
        var services = new ServiceCollection();
        services.AddDistributedCounter(counter => counter.UseInMemory());
        services.AddWiaojResilience(resilience => {
            resilience.UseDefaultPolicy(_ => {
                Interlocked.Increment(ref factoryCalls);
                return breaker;
            });
            resilience.AddFixedTimeout("outer-policy", TimeSpan.FromMinutes(1));
            resilience.AddRetry<RetryPolicy>(options => options.MaxRetryAttempts = 0);
            resilience.AddPipeline<ActivePipeline>(pipeline => pipeline
                .AddTimeout("outer-policy")
                .AddRetry<RetryPolicy>()
                .AddCircuitBreaker()
                .AddCircuitBreaker(breaker)
                .AddTimeout(TimeSpan.FromMinutes(1)));
        });
        using ServiceProvider provider = services.BuildServiceProvider();
        IResiliencePipeline<ActivePipeline> pipeline = provider.GetRequiredService<IResiliencePipeline<ActivePipeline>>();
        Assert.Equal(1, factoryCalls);

        ResiliencePipelineStepDescription[] expected = [
            new(ResiliencePipelineStepKind.Timeout, ResiliencePipelineStepBinding.Named),
            new(ResiliencePipelineStepKind.Retry, ResiliencePipelineStepBinding.Typed),
            new(ResiliencePipelineStepKind.CircuitBreaker, ResiliencePipelineStepBinding.Default),
            new(ResiliencePipelineStepKind.CircuitBreaker, ResiliencePipelineStepBinding.Instance),
            new(ResiliencePipelineStepKind.Timeout, ResiliencePipelineStepBinding.Configured)
        ];
        Assert.True(pipeline.TryDescribeSteps(out IReadOnlyList<ResiliencePipelineStepDescription> first));
        Assert.Equal(expected, first);
        Assert.Throws<NotSupportedException>(() => ((IList<ResiliencePipelineStepDescription>)first)[0] = default);
        Assert.Equal(0, breaker.Acquires);
        Assert.Equal(0, breaker.Inspections);
        Assert.Equal(0, breaker.Outcomes);

        CancellationToken ct = TestContext.Current.CancellationToken;
        int[] results = await Task.WhenAll(Enumerable.Range(0, 32).Select(async n => {
            Assert.True(pipeline.TryDescribeSteps(out IReadOnlyList<ResiliencePipelineStepDescription> snapshot));
            Assert.Equal(expected, snapshot);
            return await pipeline.ExecuteAsync("execution-key", async _ => {
                await Task.Yield();
                return n;
            }, ct);
        }));
        Assert.Equal(Enumerable.Range(0, 32), results);
        Assert.Equal(64, breaker.Acquires);
        Assert.Equal(64, breaker.Outcomes);
        Assert.Equal(0, breaker.Inspections);
        Assert.Equal(1, factoryCalls);
    }

    [Fact]
    public void Snapshot_isolated_from_builder_mutations_and_empty_distinct_from_opaque() {
        ResiliencePipelineBuilder builder = ResiliencePipeline.Builder.AddTimeout(TimeSpan.FromSeconds(1));
        IResiliencePipeline first = builder.Build();
        IResiliencePipeline second = builder.AddRetry().Build();
        Assert.True(first.TryDescribeSteps(out IReadOnlyList<ResiliencePipelineStepDescription> original));
        Assert.True(second.TryDescribeSteps(out IReadOnlyList<ResiliencePipelineStepDescription> edited));
        Assert.Equal(ResiliencePipelineStepKind.Timeout, Assert.Single(original).Kind);
        Assert.Equal(new[] { ResiliencePipelineStepKind.Timeout, ResiliencePipelineStepKind.Retry }, edited.Select(x => x.Kind));
        Assert.True(ResiliencePipeline.Empty.TryDescribeSteps(out IReadOnlyList<ResiliencePipelineStepDescription> empty));
        Assert.Empty(empty);
        Assert.False(new OpaquePipeline().TryDescribeSteps(out IReadOnlyList<ResiliencePipelineStepDescription> unsupported));
        Assert.Empty(unsupported);
    }

    [Fact]
    public void Inspection_overhead_is_a_snapshot_allocation_and_nothing_else() {
        IResiliencePipeline pipeline = ResiliencePipeline.Builder
            .AddTimeout(TimeSpan.FromSeconds(1))
            .AddRetry()
            .AddTimeout(TimeSpan.FromSeconds(2))
            .AddRetry()
            .AddTimeout(TimeSpan.FromSeconds(3))
            .Build();
        const int iterations = 10_000;

        Assert.True(pipeline.TryDescribeSteps(out IReadOnlyList<ResiliencePipelineStepDescription> warmup));
        Assert.Equal(5, warmup.Count);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for(int i = 0; i < iterations; i++) {
            _ = pipeline.TryDescribeSteps(out _);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        long perCall = allocated / iterations;
        Assert.True(perCall <= 256, $"Inspection allocated {perCall} bytes per call over {iterations} calls.");
    }

    private sealed class ActivePipeline;
    private sealed class RetryPolicy;

    private sealed class CountingBreaker : ICircuitBreaker {
        private int _acquires;
        private int _inspections;
        private int _outcomes;
        public int Acquires => Volatile.Read(ref this._acquires);
        public int Inspections => Volatile.Read(ref this._inspections);
        public int Outcomes => Volatile.Read(ref this._outcomes);

        public ValueTask<CircuitExecutionDecision> TryAcquireAsync(string key, CancellationToken cancellationToken = default) {
            Interlocked.Increment(ref this._acquires);
            return ValueTask.FromResult(CircuitExecutionDecision.Allowed());
        }

        public ValueTask<CircuitState> GetStateAsync(string key, CancellationToken cancellationToken = default) {
            Interlocked.Increment(ref this._inspections);
            return ValueTask.FromResult(CircuitState.Closed);
        }

        public ValueTask OnSuccessAsync(string key, CancellationToken cancellationToken = default) {
            Interlocked.Increment(ref this._outcomes);
            return ValueTask.CompletedTask;
        }

        public ValueTask OnFailureAsync(string key, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Unexpected failure.");
    }

    private sealed class OpaquePipeline : IResiliencePipeline {
        public ValueTask<TResult> ExecuteAsync<TResult>(string key, Func<CancellationToken, ValueTask<TResult>> operation,
            CancellationToken cancellationToken = default) => throw new InvalidOperationException("Inspection must not execute.");

        public ValueTask<TResult> ExecuteAsync<TState, TResult>(string key, TState state,
            Func<TState, CancellationToken, ValueTask<TResult>> operation, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Inspection must not execute.");

        public ValueTask ExecuteAsync(string key, Func<CancellationToken, ValueTask> operation,
            CancellationToken cancellationToken = default) => throw new InvalidOperationException("Inspection must not execute.");

        public ValueTask ExecuteAsync<TState>(string key, TState state, Func<TState, CancellationToken, ValueTask> operation,
            CancellationToken cancellationToken = default) => throw new InvalidOperationException("Inspection must not execute.");
    }
}
