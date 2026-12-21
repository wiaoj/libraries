using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Primitives;

namespace Wiaoj.RateLimiting.Tests.Unit.Algorithms;

[Trait("Category", "Unit")]
[Trait("Component", "Algorithms")]
[Trait("Feature", "TypedBucketCancellation")]
public sealed class TypedBucketCancellationTests {
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private sealed record Request(string Tenant);

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task PartitionedBucketCancellationDuringClockSamplingDoesNotChargeOrTrack(bool nested, bool warm) {
        CancelOnSample clock = new();
        using var provider = Create(clock, rate => rate.AddPartitionedPolicy<Request>(root => {
            if(nested) root.PartitionBy(x => x.Tenant).UseTokenBucket(2, Window, maxKeys: 1);
            else root.UseTokenBucket(2, Window);
        }));
        var limiter = provider.GetRequiredService<IPartitionedRateLimiter<Request>>();
        Request original = new("original");
        if(warm) Assert.True((await limiter.TryAcquireAsync(original, 1, Ct)).IsAllowed);

        using CancellationTokenSource canceled = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        clock.Arm(canceled);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => limiter.TryAcquireAsync(original, 1, canceled.Token).AsTask());
        Assert.True(canceled.IsCancellationRequested);

        // A cold scoped cancellation must leave the only retained slot available to another key.
        Request probe = nested && !warm ? new("other") : original;
        int available = warm ? 1 : 2;
        Assert.True((await limiter.TryAcquireAsync(probe, available, Ct)).IsAllowed);
        Assert.Equal(RateLimitRejectionReason.QuotaExceeded, (await limiter.TryAcquireAsync(probe, 1, Ct)).RejectionReason);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MixedPolicyReleasesThePermitAndDoesNotChargeTheCanceledBucket(bool warm) {
        CancelOnSample clock = new();
        using var provider = Create(clock, rate => rate.AddPolicy<Request>(root => {
            root.MaxConcurrency(1);
            root.PartitionBy(x => x.Tenant).UseTokenBucket(2, Window, maxKeys: 1);
        }));
        var limiter = provider.GetRequiredService<IRequestLimiter<Request>>();
        Request original = new("original");
        if(warm) {
            using var initial = Permit(await limiter.TryAcquireAsync(original, 1, Ct));
        }

        using CancellationTokenSource canceled = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        clock.Arm(canceled);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => limiter.TryAcquireAsync(original, 1, canceled.Token).AsTask());
        Assert.True(canceled.IsCancellationRequested);

        Request probe = warm ? original : new("other");
        using(var next = Permit(await limiter.TryAcquireAsync(probe, warm ? 1 : 2, Ct))) {
            var occupied = await limiter.TryAcquireAsync(probe, 1, Ct);
            Assert.True(occupied.TryGetValue(out RateLimitRejection refusal));
            Assert.Equal(RateLimitRejectionReason.ConcurrencyLimitReached, refusal.Reason);
        }
        var exhausted = await limiter.TryAcquireAsync(probe, 1, Ct);
        Assert.True(exhausted.TryGetValue(out RateLimitRejection quota));
        Assert.Equal(RateLimitRejectionReason.QuotaExceeded, quota.Reason);
    }

    [Fact]
    public async Task CancellationInLaterRuleDoesNotRefundAnEarlierCharge() {
        CancelOnSample clock = new();
        using var provider = Create(clock, rate => rate.AddPartitionedPolicy<Request>(root => {
            root.UseTokenBucket(2, Window);
            root.PartitionBy(x => x.Tenant).UseTokenBucket(1, Window, maxKeys: 2);
        }));
        var limiter = provider.GetRequiredService<IPartitionedRateLimiter<Request>>();
        Request original = new("original");
        using CancellationTokenSource canceled = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        clock.Arm(canceled, sample: 2);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => limiter.TryAcquireAsync(original, 1, canceled.Token).AsTask());

        // The child was never charged; the second request uses the remaining root unit.
        Assert.True((await limiter.TryAcquireAsync(original, 1, Ct)).IsAllowed);
        Assert.Equal(RateLimitRejectionReason.QuotaExceeded, (await limiter.TryAcquireAsync(new("other"), 1, Ct)).RejectionReason);
    }

    private static ServiceProvider Create(TimeProvider clock, Action<IRateLimitingBuilder> configure) {
        ServiceCollection services = new();
        services.AddSingleton(clock);
        services.AddWiaojRateLimiting(configure);
        return services.BuildServiceProvider();
    }

    private static IConcurrencyPermit Permit(ConcurrencyAcquisition acquisition) {
        Assert.True(acquisition.TryGetValue(out IConcurrencyPermit? permit));
        return permit;
    }

    // Clock callbacks run synchronously inside the actual bucket gate, without timing-based races.
    private sealed class CancelOnSample : TimeProvider {
        // Warm the per-provider timestamp origin without allocating or charging any bucket.
        internal CancelOnSample() => _ = MonotonicTimestamp.From(this);

        private CancellationTokenSource? _cancel;
        private int _untilCancellation;
        internal void Arm(CancellationTokenSource source, int sample = 1) {
            this._cancel = source;
            this._untilCancellation = sample;
        }
        public override long GetTimestamp() {
            if(this._cancel is not null && --this._untilCancellation == 0) {
                var cancel = this._cancel;
                this._cancel = null;
                cancel.Cancel();
            }
            return 0;
        }
    }
}
