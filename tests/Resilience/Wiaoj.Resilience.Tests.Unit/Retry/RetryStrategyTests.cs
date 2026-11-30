using Microsoft.Extensions.Time.Testing;
using System.Diagnostics;
using Wiaoj.Primitives;
using Wiaoj.Resilience.Diagnostics;
using Wiaoj.Resilience.Tests.Unit.Helpers;

namespace Wiaoj.Resilience.Tests.Unit.Retry;

public sealed class RetryStrategyTests {
    [Fact]
    public async Task ExecuteAsync_WhenFirstAttemptSucceeds_ShouldNotInvokeOnRetry() {
        FakeTimeProvider fakeTime = new();
        int onRetryCalls = 0;
        RetryStrategy strategy = new(new RetryOptions {
            OnRetry = _ => {
                onRetryCalls++;
                return ValueTask.CompletedTask;
            }
        }, fakeTime);

        int calls = 0;
        string result = await strategy.ExecuteAsync("test:ok", _ => {
            calls++;
            return ValueTask.FromResult("done");
        });

        Assert.Equal("done", result);
        Assert.Equal(1, calls);
        Assert.Equal(0, onRetryCalls);
    }

    [Fact]
    public async Task ExecuteAsync_WhenTransientFailuresRecover_ShouldWaitExponentialDelaysAndReturnResult() {
        FakeTimeProvider fakeTime = new();
        List<TimeSpan> recordedDelays = [];
        List<int> recordedAttempts = [];

        RetryStrategy strategy = new(new RetryOptions {
            MaxRetryAttempts = 3,
            Delay = TimeSpan.FromSeconds(1),
            MaxDelay = TimeSpan.FromSeconds(10),
            BackoffType = RetryBackoffType.Exponential,
            Jitter = Percentage.Zero,
            OnRetry = ctx => {
                recordedAttempts.Add(ctx.AttemptNumber);
                recordedDelays.Add(ctx.Delay);
                return ValueTask.CompletedTask;
            }
        }, fakeTime);

        int calls = 0;
        int result = await FakeTimeHelper.RunToCompletionAsync(fakeTime, () =>
            strategy.ExecuteAsync("test:recover", _ => {
                calls++;
                if(calls <= 3) {
                    throw new InvalidOperationException($"Failure #{calls}");
                }

                return ValueTask.FromResult(42);
            }), TimeSpan.FromMilliseconds(250));

        Assert.Equal(42, result);
        Assert.Equal(4, calls);
        Assert.Equal([1, 2, 3], recordedAttempts);
        Assert.Equal([TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)], recordedDelays);
    }

    [Fact]
    public async Task ExecuteAsync_VoidOverload_ShouldRetryAndRecover() {
        FakeTimeProvider fakeTime = new();
        RetryStrategy strategy = new(new RetryOptions {
            MaxRetryAttempts = 2,
            Delay = TimeSpan.FromMilliseconds(200),
            BackoffType = RetryBackoffType.Constant,
            Jitter = Percentage.Zero
        }, fakeTime);

        int calls = 0;
        await FakeTimeHelper.RunToCompletionAsync(fakeTime, () =>
            strategy.ExecuteAsync("test:void", _ => {
                calls++;
                if(calls < 3) {
                    throw new TimeoutException("timed out");
                }

                return ValueTask.CompletedTask;
            }), TimeSpan.FromMilliseconds(50));

        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task ExecuteAsync_WhenRetriesExhausted_ShouldThrowOriginalExceptionWithStackTrace() {
        FakeTimeProvider fakeTime = new();
        RetryStrategy strategy = new(new RetryOptions {
            MaxRetryAttempts = 2,
            Delay = TimeSpan.FromMilliseconds(100),
            Jitter = Percentage.Zero
        }, fakeTime);

        InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            FakeTimeHelper.RunToCompletionAsync(fakeTime, () =>
                strategy.ExecuteAsync<int>("test:exhaust", _ => ThrowHelperMethod())));

        Assert.Equal("boom", ex.Message);
        Assert.Contains(nameof(ThrowHelperMethod), ex.StackTrace);

        static ValueTask<int> ThrowHelperMethod() => throw new InvalidOperationException("boom");
    }

    [Fact]
    public async Task ExecuteAsync_ShouldNeverRetryArgumentException() {
        FakeTimeProvider fakeTime = new();
        RetryStrategy strategy = new(new RetryOptions {
            MaxRetryAttempts = 3,
            Delay = TimeSpan.FromMilliseconds(50),
            Jitter = Percentage.Zero
        }, fakeTime);

        int calls = 0;
        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await strategy.ExecuteAsync<int>("test:arg", _ => {
                calls++;
                throw new ArgumentException("invalid input");
            }));

        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task ExecuteAsync_CircuitBreakerOpenException_ShouldRespectRetryOnCircuitOpenFlag() {
        FakeTimeProvider fakeTime = new();

        RetryStrategy failFastStrategy = new(new RetryOptions {
            MaxRetryAttempts = 3,
            Delay = TimeSpan.FromMilliseconds(50),
            Jitter = Percentage.Zero,
            RetryOnCircuitOpen = false
        }, fakeTime);

        int fastFailCalls = 0;
        await Assert.ThrowsAsync<CircuitBreakerOpenException>(async () =>
            await failFastStrategy.ExecuteAsync<int>("test:cb-closed", _ => {
                fastFailCalls++;
                throw new CircuitBreakerOpenException("cb", TimeSpan.FromSeconds(5));
            }));

        Assert.Equal(1, fastFailCalls);

        RetryStrategy retryOnOpenStrategy = new(new RetryOptions {
            MaxRetryAttempts = 2,
            Delay = TimeSpan.FromMilliseconds(50),
            Jitter = Percentage.Zero,
            RetryOnCircuitOpen = true
        }, fakeTime);

        int retriedCalls = 0;
        int result = await FakeTimeHelper.RunToCompletionAsync(fakeTime, () =>
            retryOnOpenStrategy.ExecuteAsync("test:cb-retry", _ => {
                retriedCalls++;
                if(retriedCalls == 1) {
                    throw new CircuitBreakerOpenException("cb", TimeSpan.FromMilliseconds(10));
                }

                return ValueTask.FromResult(99);
            }));

        Assert.Equal(99, result);
        Assert.Equal(2, retriedCalls);
    }

    [Fact]
    public async Task ExecuteAsync_WithShouldRetryResult_ShouldRetryUntilValidResultOrExhaustion() {
        FakeTimeProvider fakeTime = new();
        RetryStrategy strategy = new(new RetryOptions {
            MaxRetryAttempts = 3,
            Delay = TimeSpan.FromMilliseconds(100),
            Jitter = Percentage.Zero
        }, fakeTime);

        int calls = 0;
        int recovered = await FakeTimeHelper.RunToCompletionAsync(fakeTime, () =>
            strategy.ExecuteAsync(
                key: "test:result-ok",
                operation: _ => {
                    calls++;
                    return ValueTask.FromResult(calls < 3 ? -1 : 10);
                },
                shouldRetryResult: static x => x < 0));

        Assert.Equal(10, recovered);
        Assert.Equal(3, calls);

        int exhaustedCalls = 0;
        int exhausted = await FakeTimeHelper.RunToCompletionAsync(fakeTime, () =>
            strategy.ExecuteAsync(
                key: "test:result-exhaust",
                operation: _ => {
                    exhaustedCalls++;
                    return ValueTask.FromResult(-5);
                },
                shouldRetryResult: static x => x < 0));

        Assert.Equal(-5, exhausted);
        Assert.Equal(4, exhaustedCalls);
    }

    [Fact]
    public async Task ExecuteAsync_WhenCallerCancelsInOperation_ShouldNotRetry() {
        FakeTimeProvider fakeTime = new();
        RetryStrategy strategy = new(new RetryOptions {
            MaxRetryAttempts = 3,
            Delay = TimeSpan.FromSeconds(1),
            Jitter = Percentage.Zero
        }, fakeTime);

        using CancellationTokenSource cts = new();
        int calls = 0;

        await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await strategy.ExecuteAsync<int>("test:cancel-op", ct => {
                calls++;
                cts.Cancel();
                ct.ThrowIfCancellationRequested();
                return ValueTask.FromResult(1);
            }, cts.Token));

        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task ExecuteAsync_WhenCallerCancelsDuringBackoffDelay_ShouldAbortImmediately() {
        FakeTimeProvider fakeTime = new();
        TaskCompletionSource delayStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);

        RetryStrategy strategy = new(new RetryOptions {
            MaxRetryAttempts = 3,
            Delay = TimeSpan.FromSeconds(30),
            Jitter = Percentage.Zero,
            OnRetry = _ => {
                delayStarted.TrySetResult();
                return ValueTask.CompletedTask;
            }
        }, fakeTime);

        using CancellationTokenSource cts = new();
        int calls = 0;

        Task<int> runTask = strategy.ExecuteAsync("test:cancel-delay", _ => {
            calls++;
            return ValueTask.FromException<int>(new TimeoutException("transient"));
        }, cts.Token).AsTask();

        await delayStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(runTask.IsCompleted);

        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runTask.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task ExecuteAsync_WhenNonCallerOperationCanceledExceptionThrown_ShouldRetry() {
        FakeTimeProvider fakeTime = new();
        RetryStrategy strategy = new(new RetryOptions {
            MaxRetryAttempts = 2,
            Delay = TimeSpan.FromMilliseconds(50),
            Jitter = Percentage.Zero
        }, fakeTime);

        int calls = 0;
        int result = await FakeTimeHelper.RunToCompletionAsync(fakeTime, () =>
            strategy.ExecuteAsync("test:inner-oce", _ => {
                calls++;
                if(calls == 1) {
                    throw new OperationCanceledException("inner client timeout");
                }

                return ValueTask.FromResult(7);
            }));

        Assert.Equal(7, result);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task ExecuteAsync_WhenOnRetryThrows_ShouldPropagateWithoutRetryingHookFailure() {
        FakeTimeProvider fakeTime = new();
        RetryStrategy strategy = new(new RetryOptions {
            MaxRetryAttempts = 3,
            Delay = TimeSpan.FromMilliseconds(50),
            Jitter = Percentage.Zero,
            OnRetry = _ => throw new InvalidDataException("hook failed")
        }, fakeTime);

        int calls = 0;
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await strategy.ExecuteAsync<int>("test:hook-fail", _ => {
                calls++;
                throw new TimeoutException("op failed");
            }));

        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task ExecuteWithFallbackAsync_ShouldReturnFallbackOnFailureAndRethrowCallerCancellation() {
        FakeTimeProvider fakeTime = new();
        RetryStrategy strategy = new(new RetryOptions {
            MaxRetryAttempts = 1,
            Delay = TimeSpan.FromMilliseconds(10),
            Jitter = Percentage.Zero
        }, fakeTime);

        string staticFallback = await FakeTimeHelper.RunToCompletionAsync(fakeTime, () =>
            strategy.ExecuteWithFallbackAsync<string>(
                "test:fb-static",
                _ => ValueTask.FromException<string>(new TimeoutException("down")),
                "cached"));

        Assert.Equal("cached", staticFallback);

        string factoryFallback = await FakeTimeHelper.RunToCompletionAsync(fakeTime, () =>
            strategy.ExecuteWithFallbackAsync<string>(
                "test:fb-factory",
                _ => ValueTask.FromException<string>(new InvalidOperationException("err")),
                (ex, _) => ValueTask.FromResult($"recovered:{ex.Message}")));

        Assert.Equal("recovered:err", factoryFallback);

        using CancellationTokenSource cts = new();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await strategy.ExecuteWithFallbackAsync<string>(
                "test:fb-cancel",
                _ => ValueTask.FromResult("ok"),
                "fallback",
                cts.Token));
    }

    [Fact]
    public async Task RetryPolicy_Factories_ShouldCreateWorkingStrategies() {
        Assert.NotNull(RetryPolicy.Default);
        Assert.NotNull(RetryPolicy.Builder);

        IRetryStrategy constant = RetryPolicy.Constant(1, TimeSpan.Zero);
        IRetryStrategy linear = RetryPolicy.Linear(1, TimeSpan.Zero);
        IRetryStrategy exponential = RetryPolicy.Exponential(1, TimeSpan.Zero);
        IRetryStrategy custom = RetryPolicy.Create(o => {
            o.MaxRetryAttempts = 1;
            o.Delay = TimeSpan.Zero;
        });

        foreach(IRetryStrategy s in new[] { constant, linear, exponential, custom }) {
            int calls = 0;
            int value = await s.ExecuteAsync("policy:factory", _ => {
                calls++;
                if(calls == 1) {
                    throw new TimeoutException("first");
                }

                return ValueTask.FromResult(123);
            });

            Assert.Equal(123, value);
            Assert.Equal(2, calls);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithShouldRetryResult_ShouldProvideResultAndNullExceptionInContext() {
        FakeTimeProvider fakeTime = new();
        List<RetryAttemptContext> contexts = [];

        RetryStrategy strategy = new(new RetryOptions {
            MaxRetryAttempts = 2,
            Delay = TimeSpan.Zero,
            Jitter = Percentage.Zero,
            OnRetry = ctx => {
                contexts.Add(ctx);
                return ValueTask.CompletedTask;
            }
        }, fakeTime);

        int calls = 0;
        int final = await strategy.ExecuteAsync(
            "test:result-ctx",
            _ => {
                calls++;
                return ValueTask.FromResult(calls == 1 ? -99 : 42);
            },
            shouldRetryResult: static v => v < 0);

        Assert.Equal(42, final);
        RetryAttemptContext ctx = Assert.Single(contexts);
        Assert.True(ctx.IsResultRetry);
        Assert.Null(ctx.Exception);
        Assert.Equal(-99, ctx.Result);
    }

    [Fact]
    public async Task ExecuteWithFallbackAsync_WithShouldRetryResult_ShouldFallbackOnExhaustedRetryableResult() {
        RetryStrategy strategy = new(new RetryOptions {
            MaxRetryAttempts = 1,
            Delay = TimeSpan.Zero
        });

        int staticResult = await strategy.ExecuteWithFallbackAsync(
            "test:fb-result-static",
            _ => ValueTask.FromResult(-1),
            shouldRetryResult: static x => x < 0,
            fallbackValue: 999);

        Assert.Equal(999, staticResult);

        int factoryResult = await strategy.ExecuteWithFallbackAsync(
            "test:fb-result-factory",
            _ => ValueTask.FromResult(-1),
            shouldRetryResult: static x => x < 0,
            fallbackFactory: (ex, _) => {
                Assert.Null(ex);
                return ValueTask.FromResult(888);
            });

        Assert.Equal(888, factoryResult);
    }

    [Fact]
    public async Task RetryPolicy_Constant_ShouldNotApplyJitter() {
        FakeTimeProvider fakeTime = new();
        List<TimeSpan> delays = [];
        int calls = 0;

        IRetryStrategy strategy = new RetryStrategy(new RetryOptions {
            MaxRetryAttempts = 3,
            Delay = TimeSpan.FromSeconds(2),
            MaxDelay = TimeSpan.FromSeconds(2),
            BackoffType = RetryBackoffType.Constant,
            Jitter = Percentage.Zero,
            OnRetry = ctx => {
                delays.Add(ctx.Delay);
                return ValueTask.CompletedTask;
            }
        }, fakeTime);

        await FakeTimeHelper.RunToCompletionAsync(fakeTime, () =>
            strategy.ExecuteAsync("const:exact", _ => {
                calls++;
                if(calls <= 3) {
                    throw new TimeoutException();
                }

                return ValueTask.FromResult(1);
            }), TimeSpan.FromSeconds(1));

        Assert.All(delays, d => Assert.Equal(TimeSpan.FromSeconds(2), d));
        Assert.Equal(TimeSpan.FromSeconds(2), Internal.RetryDelayCalculator.Calculate(new RetryOptions {
            Delay = TimeSpan.FromSeconds(2),
            MaxDelay = TimeSpan.FromSeconds(2),
            BackoffType = RetryBackoffType.Constant,
            Jitter = Percentage.Zero
        }, 1));
    }

    [Fact]
    public async Task ExecuteAsync_WhenOnRetryThrows_ShouldMarkActivityAsFailed() {
        string key = $"hook-trace-{Guid.NewGuid():N}";
        List<Activity> captured = [];

        using ActivityListener listener = new() {
            ShouldListenTo = s => s.Name == RetryTracing.SourceName,
            Sample = (ref _) =>
                ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = a => {
                if(Equals(a.GetTagItem("resilience.key"), key)) {
                    captured.Add(a);
                }
            }
        };
        ActivitySource.AddActivityListener(listener);

        RetryStrategy strategy = new(new RetryOptions {
            MaxRetryAttempts = 2,
            Delay = TimeSpan.Zero,
            OnRetry = _ => throw new InvalidDataException("hook boom")
        });

        await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await strategy.ExecuteAsync<int>(key, _ => ValueTask.FromException<int>(new TimeoutException("op"))));

        Activity activity = Assert.Single(captured);
        Assert.Equal(RetryTracing.Outcomes.Failure, activity.GetTagItem(RetryTracing.Tags.Outcome));
        Assert.Equal(ActivityStatusCode.Error, activity.Status);
    }

    [Fact]
    public async Task ExecuteAsync_WithStateOverloads_ShouldForwardStateAcrossRetriesAndAvoidClosure() {
        FakeTimeProvider fakeTime = new();
        IRetryStrategy strategy = new RetryStrategy(new RetryOptions {
            MaxRetryAttempts = 2,
            Delay = TimeSpan.FromMilliseconds(50),
            Jitter = Percentage.Zero
        }, fakeTime);

        int[] state = [0, 21];

        int result = await FakeTimeHelper.RunToCompletionAsync(fakeTime, () =>
            strategy.ExecuteAsync(
                "test:state",
                state,
                static (s, _) => {
                    s[0]++;
                    if(s[0] < 2) {
                        return ValueTask.FromException<int>(new TimeoutException("retry"));
                    }

                    return ValueTask.FromResult(s[1] * 2);
                }));

        Assert.Equal(42, result);
        Assert.Equal(2, state[0]);

        state[0] = 0;
        int resultRetry = await FakeTimeHelper.RunToCompletionAsync(fakeTime, () =>
            strategy.ExecuteAsync(
                "test:state-result",
                state,
                static (s, _) => {
                    s[0]++;
                    return ValueTask.FromResult(s[0] < 3 ? -1 : 100);
                },
                shouldRetryResult: static v => v < 0));

        Assert.Equal(100, resultRetry);
        Assert.Equal(3, state[0]);

        state[0] = 0;
        await FakeTimeHelper.RunToCompletionAsync(fakeTime, () =>
            strategy.ExecuteAsync(
                "test:state-void",
                state,
                static (s, _) => {
                    s[0]++;
                    if(s[0] < 2) {
                        return ValueTask.FromException(new TimeoutException("retry void"));
                    }

                    return ValueTask.CompletedTask;
                }));

        Assert.Equal(2, state[0]);
    }
}