using Microsoft.Extensions.DependencyInjection;
using Wiaoj.DistributedCounter;

namespace Wiaoj.Resilience.Tests.Unit;

public sealed class LegacyFallbackCancellationTests {
    [Theory]
    [InlineData("retry", false, false, false)]
    [InlineData("retry", false, true, false)]
    [InlineData("retry", true, false, false)]
    [InlineData("retry", true, true, false)]
    [InlineData("retry-result", false, false, false)]
    [InlineData("retry-result", false, true, false)]
    [InlineData("retry-result", true, false, false)]
    [InlineData("retry-result", true, true, false)]
    [InlineData("timeout", false, false, false)]
    [InlineData("timeout", false, true, false)]
    [InlineData("timeout", true, false, false)]
    [InlineData("timeout", true, true, false)]
    [InlineData("breaker", false, false, false)]
    [InlineData("breaker", false, true, false)]
    [InlineData("breaker", true, false, false)]
    [InlineData("breaker", true, true, false)]
    [InlineData("pipeline", false, false, false)]
    [InlineData("pipeline", false, true, false)]
    [InlineData("pipeline", true, false, false)]
    [InlineData("pipeline", true, true, false)]
    [InlineData("retry-result", false, false, true)]
    [InlineData("retry-result", false, true, true)]
    [InlineData("retry-result", true, false, true)]
    [InlineData("retry-result", true, true, true)]
    public async Task CallerCancellationPreventsFallbackAfterFailureOrRetryExhaustion(
        string kind, bool hasState, bool useFactory, bool returnRetryableResult) {
        using CancellationTokenSource caller = new();
        ServiceCollection services = new();
        services.AddDistributedCounter(counter => counter.UseInMemory());
        services.AddWiaojResilience(resilience => resilience.AddConsecutiveBreaker("test", options => options.FailureThreshold = 5));
        using ServiceProvider provider = services.BuildServiceProvider();
        ICircuitBreaker breaker = provider.GetRequiredService<ICircuitBreakerFactory>().Create("test");
        IRetryStrategy retry = new PassThroughRetry();
        ITimeoutStrategy timeout = new FixedTimeoutStrategy(TimeSpan.FromMinutes(5));
        IResiliencePipeline pipeline = ResiliencePipeline.Empty;
        int attempts = 0;
        int fallbacks = 0;

        ValueTask<int> Operation(CancellationToken _) {
            attempts++;
            caller.Cancel();
            return returnRetryableResult
                ? ValueTask.FromResult(503)
                : ValueTask.FromException<int>(new IOException("Backend fault after caller cancellation."));
        }
        ValueTask<int> Stateful(int _, CancellationToken token) => Operation(token);
        ValueTask<int> Fallback(Exception? _, CancellationToken token) {
            fallbacks++;
            return ValueTask.FromResult(-1);
        }

        ValueTask<int> execution = (kind, hasState, useFactory) switch {
            ("retry", false, false) => retry.ExecuteWithFallbackAsync("resource", Operation, -1, caller.Token),
            ("retry", false, true) => retry.ExecuteWithFallbackAsync("resource", Operation, Fallback, caller.Token),
            ("retry", true, false) => retry.ExecuteWithFallbackAsync("resource", 0, Stateful, -1, caller.Token),
            ("retry", true, true) => retry.ExecuteWithFallbackAsync("resource", 0, Stateful, Fallback, caller.Token),
            ("retry-result", false, false) => retry.ExecuteWithFallbackAsync("resource", Operation, static value => value == 503, -1, caller.Token),
            ("retry-result", false, true) => retry.ExecuteWithFallbackAsync("resource", Operation, static value => value == 503, Fallback, caller.Token),
            ("retry-result", true, false) => retry.ExecuteWithFallbackAsync("resource", 0, Stateful, static value => value == 503, -1, caller.Token),
            ("retry-result", true, true) => retry.ExecuteWithFallbackAsync("resource", 0, Stateful, static value => value == 503, Fallback, caller.Token),
            ("timeout", false, false) => timeout.ExecuteWithFallbackAsync("resource", Operation, -1, caller.Token),
            ("timeout", false, true) => timeout.ExecuteWithFallbackAsync("resource", Operation, Fallback, caller.Token),
            ("timeout", true, false) => timeout.ExecuteWithFallbackAsync("resource", 0, Stateful, -1, caller.Token),
            ("timeout", true, true) => timeout.ExecuteWithFallbackAsync("resource", 0, Stateful, Fallback, caller.Token),
            ("breaker", false, false) => breaker.ExecuteWithFallbackAsync("resource", Operation, -1, caller.Token),
            ("breaker", false, true) => breaker.ExecuteWithFallbackAsync("resource", Operation, Fallback, caller.Token),
            ("breaker", true, false) => breaker.ExecuteWithFallbackAsync("resource", 0, Stateful, -1, caller.Token),
            ("breaker", true, true) => breaker.ExecuteWithFallbackAsync("resource", 0, Stateful, Fallback, caller.Token),
            ("pipeline", false, false) => pipeline.ExecuteWithFallbackAsync("resource", Operation, -1, caller.Token),
            ("pipeline", false, true) => pipeline.ExecuteWithFallbackAsync("resource", Operation, Fallback, caller.Token),
            ("pipeline", true, false) => pipeline.ExecuteWithFallbackAsync("resource", 0, Stateful, -1, caller.Token),
            ("pipeline", true, true) => pipeline.ExecuteWithFallbackAsync("resource", 0, Stateful, Fallback, caller.Token),
            _ => throw new InvalidOperationException("Unsupported test case."),
        };

        OperationCanceledException error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => execution.AsTask());
        Assert.Equal(caller.Token, error.CancellationToken);
        Assert.Equal(1, attempts);
        Assert.Equal(0, fallbacks);
    }

    // A public plug-in strategy may finish with a fault or an exhausted result instead of throwing OCE.
    // This verifies the fallback boundary independently from built-in retry strategy checks.
    private sealed class PassThroughRetry : IRetryStrategy {
        public ValueTask<TResult> ExecuteAsync<TResult>(string key, Func<CancellationToken, ValueTask<TResult>> operation,
            CancellationToken cancellationToken = default) => operation(cancellationToken);

        public ValueTask<TResult> ExecuteAsync<TState, TResult>(string key, TState state,
            Func<TState, CancellationToken, ValueTask<TResult>> operation, CancellationToken cancellationToken = default) =>
            operation(state, cancellationToken);

        public ValueTask<TResult> ExecuteAsync<TResult>(string key, Func<CancellationToken, ValueTask<TResult>> operation,
            Func<TResult, bool> shouldRetryResult, CancellationToken cancellationToken = default) => operation(cancellationToken);

        public ValueTask<TResult> ExecuteAsync<TState, TResult>(string key, TState state,
            Func<TState, CancellationToken, ValueTask<TResult>> operation, Func<TResult, bool> shouldRetryResult,
            CancellationToken cancellationToken = default) => operation(state, cancellationToken);

        public ValueTask ExecuteAsync(string key, Func<CancellationToken, ValueTask> operation,
            CancellationToken cancellationToken = default) => operation(cancellationToken);

        public ValueTask ExecuteAsync<TState>(string key, TState state, Func<TState, CancellationToken, ValueTask> operation,
            CancellationToken cancellationToken = default) => operation(state, cancellationToken);
    }
}
