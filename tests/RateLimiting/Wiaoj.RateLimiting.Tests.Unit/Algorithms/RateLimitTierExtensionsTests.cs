namespace Wiaoj.RateLimiting.Tests.Unit.Algorithms;

[Trait("Category", "Unit")]
[Trait("Component", "Algorithms")]
[Trait("Feature", "Tiers")]
public sealed class RateLimitTierExtensionsTests {
    private static readonly RateLimitTier[] Tiers = [
        new("client", "a"), new("organization", "b"), new("global", "c")
    ];

    [Fact]
    public async Task First_denial_identifies_policy_and_does_not_call_later_tiers() {
        RateLimitDecision denied = RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, TimeSpan.FromSeconds(3), remaining: 0);
        RecordingLimiter limiter = new(policy => policy == "organization" ? denied : RateLimitDecision.Allowed(7));

        RateLimitTierDecision result = await limiter.TryAcquireTiersAsync(Tiers, 2, TestContext.Current.CancellationToken);

        Assert.Equal(new RateLimitTierDecision(denied, "organization"), result);
        Assert.Equal(new[] { ("client", "a", 2), ("organization", "b", 2) }, limiter.Calls);
    }

    [Fact]
    public async Task Allows_in_order_and_returns_the_last_decision_without_a_denial_policy() {
        RateLimitDecision last = RateLimitDecision.Allowed(29);
        RecordingLimiter limiter = new(policy => policy == "global" ? last : RateLimitDecision.Allowed(3));

        RateLimitTierDecision result = await limiter.TryAcquireTiersAsync(Tiers, 1, TestContext.Current.CancellationToken);

        Assert.Equal(new RateLimitTierDecision(last, null), result);
        Assert.Equal(new[] { ("client", "a", 1), ("organization", "b", 1), ("global", "c", 1) }, limiter.Calls);
    }

    [Fact]
    public async Task Invalid_input_does_not_charge_any_tier() {
        RecordingLimiter limiter = new(static _ => RateLimitDecision.Allowed());
        CancellationToken ct = TestContext.Current.CancellationToken;

        await Assert.ThrowsAnyAsync<ArgumentException>(async () => await limiter.TryAcquireTiersAsync([], 1, ct));
        await Assert.ThrowsAnyAsync<ArgumentException>(async () => await limiter.TryAcquireTiersAsync([Tiers[0], default], 1, ct));
        await Assert.ThrowsAnyAsync<ArgumentException>(async () => await limiter.TryAcquireTiersAsync(Tiers, 0, ct));
        Assert.Empty(limiter.Calls);
    }

    [Fact]
    public async Task Cancellation_after_a_successful_tier_never_calls_the_second_one() {
        using CancellationTokenSource cancellation = new();
        RecordingLimiter limiter = new(_ => {
            cancellation.Cancel();
            return RateLimitDecision.Allowed();
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await limiter.TryAcquireTiersAsync(Tiers, 1, cancellation.Token));

        Assert.Equal(("client", "a", 1), Assert.Single(limiter.Calls));
    }

    private sealed class RecordingLimiter(Func<string, RateLimitDecision> decide) : IRateLimiter {
        public List<(string Policy, string Key, int Cost)> Calls { get; } = [];

        public ValueTask<RateLimitDecision> TryAcquireAsync(
            string policyName, string key, int cost = 1, CancellationToken cancellationToken = default) {
            this.Calls.Add((policyName, key, cost));
            return ValueTask.FromResult(decide(policyName));
        }

        public ValueTask<RateLimitDecision> TryAcquireAsync(
            string key, int cost = 1, CancellationToken cancellationToken = default) {
            throw new NotSupportedException();
        }

        public IRateLimitAlgorithm GetPolicy(string policyName) => throw new NotSupportedException();
    }
}
