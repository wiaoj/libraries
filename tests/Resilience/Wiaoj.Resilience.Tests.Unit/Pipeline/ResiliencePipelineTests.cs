using Wiaoj.Resilience.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Wiaoj.DistributedCounter;
using Wiaoj.Primitives;
using Wiaoj.Resilience.Tests.Unit.Helpers;

namespace Wiaoj.Resilience.Tests.Unit.Pipeline;

public sealed class ResiliencePipelineTests {
    private sealed class DatabasePolicy;

    [Fact]
    public async Task TypedPipeline_TimeoutRetryBreakerTimeout_ShouldComposeEndToEnd() {
        FakeTimeProvider fakeTime = new();
        ServiceCollection services = new();
        services.AddSingleton<TimeProvider>(fakeTime);
        services.AddDistributedCounter(dc => dc.UseInMemory());

        services.AddWiaojResilience(resilience => {
            resilience.AddConsecutiveBreaker("db-cb", o => {
                o.FailureThreshold = 2;
                o.BreakDuration = TimeSpan.FromMinutes(1);
            });

            resilience.AddPipeline<DatabasePolicy>(pipeline => {
                pipeline.AddTimeout(TimeSpan.FromSeconds(15));
                pipeline.AddRetry(o => {
                    o.MaxRetryAttempts = 2;
                    o.Delay = TimeSpan.FromMilliseconds(200);
                    o.Jitter = Percentage.Zero;
                });
                pipeline.AddCircuitBreaker("db-cb");
                pipeline.AddTimeout(TimeSpan.FromSeconds(2));
            });
        });

        using ServiceProvider sp = services.BuildServiceProvider();
        IResiliencePipeline<DatabasePolicy> pipeline = sp.GetRequiredService<IResiliencePipeline<DatabasePolicy>>();

        // First call: attempt 1 times out at 2s, attempt 2 succeeds -> breaker stays closed.
        int calls = 0;
        string result = await FakeTimeHelper.RunToCompletionAsync(fakeTime, () =>
            pipeline.ExecuteAsync("db:query", async ct => {
                calls++;
                if(calls == 1) {
                    await Task.Delay(TimeSpan.FromSeconds(5), fakeTime, ct);
                }

                return "ok";
            }), TimeSpan.FromMilliseconds(200));

        Assert.Equal("ok", result);
        Assert.Equal(2, calls);

        // Second call: keeps failing -> trips breaker after 2 failures, retry stops immediately on CircuitBreakerOpenException.
        int failCalls = 0;
        await Assert.ThrowsAsync<CircuitBreakerOpenException>(() =>
            FakeTimeHelper.RunToCompletionAsync(fakeTime, () =>
                pipeline.ExecuteAsync<string>("db:trip", _ => {
                    failCalls++;
                    throw new InvalidOperationException("db down");
                })));

        Assert.Equal(2, failCalls);
    }

    [Fact]
    public async Task Pipeline_VoidAndFallbackAndFactory_ShouldWorkCorrectly() {
        FakeTimeProvider fakeTime = new();
        ServiceCollection services = new();
        services.AddSingleton<TimeProvider>(fakeTime);

        services.AddWiaojResilience(resilience => {
            resilience.AddPipeline("worker", p => {
                p.AddRetry(o => {
                    o.MaxRetryAttempts = 1;
                    o.Delay = TimeSpan.Zero;
                    o.Jitter = Percentage.Zero;
                });
            });

            resilience.UseDefaultPipeline(p => {
                p.AddRetry(o => {
                    o.MaxRetryAttempts = 1;
                    o.Delay = TimeSpan.Zero;
                    o.Jitter = Percentage.Zero;
                });
            });
        });

        using ServiceProvider sp = services.BuildServiceProvider();
        IResiliencePipelineFactory factory = sp.GetRequiredService<IResiliencePipelineFactory>();

        IResiliencePipeline named = factory.Create("worker");
        Assert.Same(named, factory.Create("worker"));

        int voidCalls = 0;
        await named.ExecuteAsync("worker:void", _ => {
            voidCalls++;
            if(voidCalls == 1) {
                throw new TimeoutException("retry once");
            }

            return ValueTask.CompletedTask;
        });
        Assert.Equal(2, voidCalls);

        IResiliencePipeline defaultPipeline = factory.Create();
        string fallback = await defaultPipeline.ExecuteWithFallbackAsync<string>(
            "worker:fallback",
            _ => ValueTask.FromException<string>(new InvalidOperationException("broken")),
            (ex, _) => ValueTask.FromResult($"fb:{ex.Message}"));

        Assert.Equal("fb:broken", fallback);
        Assert.Throws<KeyNotFoundException>(() => factory.Create("missing"));
    }

    [Fact]
    public async Task StandalonePipelineBuilder_AndEmptyPipeline_ShouldExecuteCorrectly() {
        string passThrough = await ResiliencePipeline.Empty.ExecuteAsync("empty", _ => ValueTask.FromResult("raw"));
        Assert.Equal("raw", passThrough);

        IResiliencePipeline standalone = ResiliencePipeline.Builder
            .AddTimeout(TimeSpan.FromSeconds(5))
            .AddRetry(o => {
                o.MaxRetryAttempts = 1;
                o.Delay = TimeSpan.Zero;
                o.Jitter = Percentage.Zero;
            })
            .Build();

        int calls = 0;
        int result = await standalone.ExecuteAsync("standalone", _ => {
            calls++;
            if(calls == 1) {
                throw new TimeoutException("first");
            }

            return ValueTask.FromResult(77);
        });

        Assert.Equal(77, result);
        Assert.Equal(2, calls);

        Assert.Throws<InvalidOperationException>(() =>
            ResiliencePipeline.Builder.AddCircuitBreaker("needs-di"));
    }

    [Fact]
    public async Task Pipeline_WithStateOverloads_MultiStepShouldForwardStateWithoutLoss() {
        FakeTimeProvider fakeTime = new();
        ServiceCollection services = new();
        services.AddSingleton<TimeProvider>(fakeTime);
        services.AddDistributedCounter(dc => dc.UseInMemory());

        services.AddWiaojResilience(resilience => {
            resilience.AddConsecutiveBreaker("state-cb", o => {
                o.FailureThreshold = 5;
                o.BreakDuration = TimeSpan.FromSeconds(30);
            });

            resilience.AddPipeline<DatabasePolicy>(pipeline => {
                pipeline.AddTimeout(TimeSpan.FromSeconds(10));
                pipeline.AddRetry(o => {
                    o.MaxRetryAttempts = 2;
                    o.Delay = TimeSpan.FromMilliseconds(50);
                    o.Jitter = Percentage.Zero;
                });
                pipeline.AddCircuitBreaker("state-cb");
                pipeline.AddTimeout(TimeSpan.FromSeconds(2));
            });
        });

        using ServiceProvider sp = services.BuildServiceProvider();
        IResiliencePipeline<DatabasePolicy> pipeline = sp.GetRequiredService<IResiliencePipeline<DatabasePolicy>>();

        int[] counterState = [0];
        string value = await FakeTimeHelper.RunToCompletionAsync(fakeTime, () =>
            pipeline.ExecuteAsync(
                "pipeline:state-4step",
                (counterState, fakeTime),
                static async (s, ct) => {
                    s.counterState[0]++;
                    if(s.counterState[0] == 1) {
                        await Task.Delay(TimeSpan.FromSeconds(5), s.fakeTime, ct);
                    }

                    return "ok-state";
                }), TimeSpan.FromMilliseconds(100));

        Assert.Equal("ok-state", value);
        Assert.Equal(2, counterState[0]);

        counterState[0] = 0;
        await FakeTimeHelper.RunToCompletionAsync(fakeTime, () =>
            pipeline.ExecuteAsync(
                "pipeline:state-void",
                counterState,
                static (s, _) => {
                    s[0]++;
                    if(s[0] == 1) {
                        return ValueTask.FromException(new TimeoutException("first"));
                    }

                    return ValueTask.CompletedTask;
                }), TimeSpan.FromMilliseconds(20));

        Assert.Equal(2, counterState[0]);
    }
}