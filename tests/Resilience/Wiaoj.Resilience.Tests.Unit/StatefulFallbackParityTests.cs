using Microsoft.Extensions.DependencyInjection;
using Wiaoj.DistributedCounter;

namespace Wiaoj.Resilience.Tests.Unit;

public sealed class StatefulFallbackParityTests {
    [Theory]
    [InlineData("retry")]
    [InlineData("timeout")]
    [InlineData("breaker")]
    [InlineData("pipeline")]
    public async Task SupportsStateWithFixedAndFactoryFallback(string kind) {
        var ct = TestContext.Current.CancellationToken;
        var services = new ServiceCollection();
        services.AddDistributedCounter(counter => counter.UseInMemory());
        services.AddWiaojResilience(resilience => resilience.AddConsecutiveBreaker("test", options => options.FailureThreshold = 5));
        using ServiceProvider provider = services.BuildServiceProvider();

        var retry = RetryPolicy.Constant(0, TimeSpan.Zero);
        var timeout = new FixedTimeoutStrategy(TimeSpan.FromSeconds(5));
        var breaker = provider.GetRequiredService<ICircuitBreakerFactory>().Create("test");
        var pipeline = ResiliencePipeline.Empty;

        static ValueTask<int> Operation(int state, CancellationToken token) =>
            state >= 0 ? ValueTask.FromResult(state) : ValueTask.FromException<int>(new InvalidOperationException());
        static ValueTask<int> Fallback(Exception error, CancellationToken token) {
            Assert.IsType<InvalidOperationException>(error);
            return ValueTask.FromResult(42);
        }

        ValueTask<int> Run(int state, bool factory) => (kind, factory) switch {
            ("retry", false) => retry.ExecuteWithFallbackAsync("retry", state, Operation, -1, ct),
            ("retry", true) => retry.ExecuteWithFallbackAsync("retry", state, Operation, Fallback, ct),
            ("timeout", false) => timeout.ExecuteWithFallbackAsync("timeout", state, Operation, -1, ct),
            ("timeout", true) => timeout.ExecuteWithFallbackAsync("timeout", state, Operation, Fallback, ct),
            ("breaker", false) => breaker.ExecuteWithFallbackAsync("breaker", state, Operation, -1, ct),
            ("breaker", true) => breaker.ExecuteWithFallbackAsync("breaker", state, Operation, Fallback, ct),
            ("pipeline", false) => pipeline.ExecuteWithFallbackAsync("pipeline", state, Operation, -1, ct),
            _ => pipeline.ExecuteWithFallbackAsync("pipeline", state, Operation, Fallback, ct)
        };

        Assert.Equal(7, await Run(7, factory: true));
        Assert.Equal(-1, await Run(-5, factory: false));
        Assert.Equal(42, await Run(-5, factory: true));
    }

    [Fact]
    public async Task StatefulResultFallbackDistinguishesRetryableResultFromFailure() {
        var ct = TestContext.Current.CancellationToken;
        var retry = RetryPolicy.Constant(1, TimeSpan.Zero);
        int[] sequence = [503, 200];
        int attempt = 0;

        int recovered = await retry.ExecuteWithFallbackAsync("recover", sequence,
            (codes, _) => ValueTask.FromResult(codes[attempt++]),
            static status => status == 503, -1, ct);
        Assert.Equal(200, recovered);
        Assert.Equal(2, attempt);

        int exhausted = await retry.ExecuteWithFallbackAsync("exhaust", 503,
            static (status, _) => ValueTask.FromResult(status),
            static status => status == 503, static (exception, _) => {
                Assert.Null(exception);
                return ValueTask.FromResult(-1);
            }, ct);
        Assert.Equal(-1, exhausted);
    }

    [Fact]
    public async Task StatefulFallbackPropagatesCallerCancellation() {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var strategy = RetryPolicy.Constant(1, TimeSpan.Zero);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            strategy.ExecuteWithFallbackAsync("cancelled", 5,
                static (value, ct) => ValueTask.FromCanceled<int>(ct),
                static _ => true,
                static (_, _) => throw new InvalidOperationException("Unexpected fallback."),
                cancellation.Token).AsTask());
    }
}
