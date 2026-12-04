namespace Wiaoj.RateLimiting.Tests.Unit;

public sealed class LocalConcurrencyLimiterTests {
    [Fact]
    public void Isolates_keys_and_reclaims_last_lease() {
        LocalConcurrencyLimiter limiter = new(2, 2);
        Assert.True(limiter.TryAcquire("a", CancellationToken.None, out var first));
        Assert.True(limiter.TryAcquire("b", CancellationToken.None, out var second));
        Assert.False(limiter.TryAcquire("c", CancellationToken.None, out _));
        Assert.True(limiter.TryAcquire("a", CancellationToken.None, out var third));
        Assert.False(limiter.TryAcquire("a", CancellationToken.None, out _));
        first.Dispose();
        Assert.False(limiter.TryAcquire("c", CancellationToken.None, out _));
        third.Dispose();
        Assert.True(limiter.TryAcquire("c", CancellationToken.None, out var replacement));
        replacement.Dispose();
        second.Dispose();
    }

    [Fact]
    public void Cancellation_before_admission_does_not_consume_and_after_admission_does_not_release() {
        LocalConcurrencyLimiter limiter = new(1, 1);
        using CancellationTokenSource cancelled = new();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => limiter.TryAcquire("a", cancelled.Token, out _));

        using CancellationTokenSource inFlight = new();
        Assert.True(limiter.TryAcquire("a", inFlight.Token, out var lease));
        inFlight.Cancel();
        Assert.False(limiter.TryAcquire("a", CancellationToken.None, out _));
        lease.Dispose();
        Assert.True(limiter.TryAcquire("a", CancellationToken.None, out var next));
        next.Dispose();
    }

    [Fact]
    public async Task Concurrent_admissions_never_exceed_capacity_and_concurrent_disposal_is_idempotent() {
        LocalConcurrencyLimiter limiter = new(3, 1);
        TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<LocalConcurrencyLimiter.Lease?>[] attempts = Enumerable.Range(0, 32).Select(_ => Task.Run(async () => {
            await start.Task;
            limiter.TryAcquire("a", CancellationToken.None, out var lease);
            return lease;
        }, TestContext.Current.CancellationToken)).ToArray();
        start.SetResult();
        LocalConcurrencyLimiter.Lease[] leases = (await Task.WhenAll(attempts)).OfType<LocalConcurrencyLimiter.Lease>().ToArray();
        Assert.Equal(3, leases.Length);
        await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => Task.Run(leases[0].Dispose, TestContext.Current.CancellationToken)));
        Assert.True(limiter.TryAcquire("a", CancellationToken.None, out var replacement));
        Assert.False(limiter.TryAcquire("a", CancellationToken.None, out _));
        replacement.Dispose();
        leases[1].Dispose();
        leases[2].Dispose();
    }

    [Fact]
    public void Operation_exception_disposes_and_releases_the_reservation() {
        LocalConcurrencyLimiter limiter = new(1, 1);
        Assert.Throws<InvalidOperationException>((Action)(() => {
            Assert.True(limiter.TryAcquire("a", CancellationToken.None, out var lease));
            using(lease) {
                throw new InvalidOperationException();
            }
        }));
        Assert.True(limiter.TryAcquire("b", CancellationToken.None, out var next));
        next.Dispose();
    }
}
