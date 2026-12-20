using Microsoft.Extensions.Time.Testing;
using Wiaoj.DistributedCounter.Testing;

namespace Wiaoj.RateLimiting.Tests.Unit.Support;

[Trait("Category", "Unit")]
[Trait("Component", "RateLimiting")]
[Trait("Feature", "ShadowMode")]
public sealed class ShadowRateLimitHarnessTests {
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AStricterCandidateIsReportedAndTheLiveDecisionIsUnchanged() {
        FakeTimeProvider clock = new();
        TokenBucketRateLimiter candidate = new(1, Window, clock);
        Assert.True((await candidate.TryAcquireAsync("client", 1, Ct)).IsAllowed);
        ShadowRateLimitHarness harness = new(candidate);
        RateLimitDecision live = RateLimitDecision.Allowed(remaining: 5);

        ShadowObservation observation = await harness.ObserveAsync("client", 1, live, Ct);

        Assert.Equal(ShadowVerdict.CandidateStricter, observation.Verdict);
        Assert.Equal(RateLimitHeadroom.Of(1, 0, Window), observation.Peek);
        Assert.Equal(RateLimitDecision.Allowed(remaining: 5), live);
    }

    [Fact]
    public async Task PeekIsReadOnlyButTheCandidateDecisionIsSimulatedConsumption() {
        FakeTimeProvider clock = new();
        TokenBucketRateLimiter candidate = new(2, Window, clock);
        ShadowRateLimitHarness harness = new(candidate);

        ShadowObservation observation = await harness.ObserveAsync("client", 1, RateLimitDecision.Allowed(), Ct);

        Assert.Equal(ShadowVerdict.Agree, observation.Verdict);
        Assert.Equal(RateLimitHeadroom.Of(2, 2, TimeSpan.Zero), observation.Peek);
        Assert.Equal(1, (await candidate.PeekAsync("client", Ct)).Remaining);
    }

    [Fact]
    public async Task AnUnavailableCandidateStoreIsBoundedToAnObservation() {
        FakeTimeProvider clock = new();
        DistributedCounterTestContext counters = new(clock);
        counters.Storage.SimulateTryIncrementFailure(new InvalidOperationException("store unavailable"));
        FixedWindowRateLimiter candidate = new(counters.Factory, 5, Window);
        ShadowRateLimitHarness harness = new(candidate);

        ShadowObservation observation = await harness.ObserveAsync("client", 1, RateLimitDecision.Allowed(), Ct);

        Assert.Equal(ShadowVerdict.CandidateUnavailable, observation.Verdict);
        Assert.Null(observation.Candidate);
    }

    [Fact]
    public async Task CancellationStopsTheCandidateWithoutAnException() {
        FakeTimeProvider clock = new();
        ShadowRateLimitHarness harness = new(new TokenBucketRateLimiter(2, Window, clock));
        using CancellationTokenSource canceled = new();
        canceled.Cancel();

        ShadowObservation observation = await harness.ObserveAsync(
            "client", 1, RateLimitDecision.Allowed(), canceled.Token);

        Assert.Equal(ShadowVerdict.CandidateCanceled, observation.Verdict);
    }

    [Fact]
    public async Task PromotionKeepsCandidateStateAndStartsEnforcing() {
        FakeTimeProvider clock = new();
        TokenBucketRateLimiter candidate = new(1, Window, clock);
        ShadowRateLimitHarness harness = new(candidate);
        Assert.Equal(ShadowVerdict.Agree,
            (await harness.ObserveAsync("client", 1, RateLimitDecision.Allowed(), Ct)).Verdict);

        IRateLimitAlgorithm promoted = harness.Promote();

        Assert.Same(candidate, promoted);
        Assert.False((await promoted.TryAcquireAsync("client", 1, Ct)).IsAllowed);
    }
}
