namespace Wiaoj.RateLimiting.Tests.Unit;

[Trait("Category", "Unit")]
[Trait("Component", "Concurrency")]
[Trait("Feature", "LocalConcurrency")]
public sealed class LocalConcurrencyLimiterTests {
    [Fact]
    public void TryAcquire_DistinguishesKeyAndPermitLimits() {
        LocalConcurrencyLimiter limiter = new(1, 1);
        var ct = TestContext.Current.CancellationToken;
        Assert.True(limiter.TryAcquire("A", out var lease, out var allowed, ct));
        using(lease) {
            Assert.True(allowed.IsAllowed);
            Assert.False(limiter.TryAcquire("A", out _, out var busy, ct));
            Assert.Equal(RateLimitRejectionReason.ConcurrencyLimitReached, busy.RejectionReason);
            Assert.False(limiter.TryAcquire("B", out _, out var full, ct));
            Assert.Equal(RateLimitRejectionReason.PartitionLimitReached, full.RejectionReason);
        }
    }

    [Fact]
    public void Isolates_keys_and_reclaims_last_lease() {
        LocalConcurrencyLimiter limiter = new(2, 2);
        Assert.True(limiter.TryAcquire("a", out var first, CancellationToken.None));
        Assert.True(limiter.TryAcquire("b", out var second, CancellationToken.None));
        Assert.False(limiter.TryAcquire("c", out _, CancellationToken.None));
        Assert.True(limiter.TryAcquire("a", out var third, CancellationToken.None));
        Assert.False(limiter.TryAcquire("a", out _, CancellationToken.None));
        first.Dispose();
        Assert.False(limiter.TryAcquire("c", out _, CancellationToken.None));
        third.Dispose();
        Assert.True(limiter.TryAcquire("c", out var replacement, CancellationToken.None));
        replacement.Dispose();
        second.Dispose();
    }

    [Fact]
    public void Cancellation_before_admission_does_not_consume_and_after_admission_does_not_release() {
        LocalConcurrencyLimiter limiter = new(1, 1);
        using CancellationTokenSource cancelled = new();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => limiter.TryAcquire("a", out _, cancelled.Token));

        using CancellationTokenSource inFlight = new();
        Assert.True(limiter.TryAcquire("a", out var lease, inFlight.Token));
        inFlight.Cancel();
        Assert.False(limiter.TryAcquire("a", out _, CancellationToken.None));
        lease.Dispose();
        Assert.True(limiter.TryAcquire("a", out var next, CancellationToken.None));
        next.Dispose();
    }

    [Fact]
    public async Task Concurrent_admissions_never_exceed_capacity_and_concurrent_disposal_is_idempotent() {
        for(int round = 0; round < 50; round++) {
            LocalConcurrencyLimiter limiter = new(3, 1);
            TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<LocalConcurrencyLimiter.Lease?>[] attempts = Enumerable.Range(0, 32).Select(_ => Task.Run(async () => {
                await start.Task;
                bool granted = limiter.TryAcquire("a", out var lease, out var decision, CancellationToken.None);
                Assert.Equal(granted, decision.IsAllowed);
                Assert.Equal(granted ? RateLimitRejectionReason.Admitted : RateLimitRejectionReason.ConcurrencyLimitReached,
                    decision.RejectionReason);
                return lease;
            }, TestContext.Current.CancellationToken)).ToArray();
            start.SetResult();
            LocalConcurrencyLimiter.Lease[] leases = (await Task.WhenAll(attempts)).OfType<LocalConcurrencyLimiter.Lease>().ToArray();
            Assert.Equal(3, leases.Length);
            await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => Task.Run(leases[0].Dispose, TestContext.Current.CancellationToken)));
            Assert.True(limiter.TryAcquire("a", out var replacement, CancellationToken.None));
            Assert.False(limiter.TryAcquire("a", out _, CancellationToken.None));
            replacement.Dispose();
            leases[1].Dispose();
            leases[2].Dispose();
        }
    }

    [Fact]
    public void Operation_exception_disposes_and_releases_the_reservation() {
        LocalConcurrencyLimiter limiter = new(1, 1);
        Assert.Throws<InvalidOperationException>((Action)(() => {
            Assert.True(limiter.TryAcquire("a", out var lease, CancellationToken.None));
            using(lease) {
                throw new InvalidOperationException();
            }
        }));
        Assert.True(limiter.TryAcquire("b", out var next, CancellationToken.None));
        next.Dispose();
    }
}
