namespace Wiaoj.Resilience.Tests.Unit.Retry;

public sealed class RetryFallbackTests {
    [Fact]
    public async Task ResultFallbackFactoryRunsOnceWhenItThrows() {
        var strategy = new RetryStrategy(new RetryOptions { MaxRetryAttempts = 0 });
        var failure = new InvalidOperationException("Fallback failed.");
        int calls = 0;

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            strategy.ExecuteWithFallbackAsync(
                "fallback", static _ => ValueTask.FromResult(503),
                static status => status == 503, (_, _) => {
                    calls++;
                    return ValueTask.FromException<int>(failure);
                }, TestContext.Current.CancellationToken).AsTask());

        Assert.Same(failure, error);
        Assert.Equal(1, calls);
    }
}
