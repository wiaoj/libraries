namespace Wiaoj.RateLimiting.Tests.Unit.Support;

/// <summary>How a candidate's answer compares with the live answer, without keeping the key.</summary>
internal enum ShadowVerdict {
    Agree,
    CandidateStricter,
    CandidateLooser,
    CandidateUnavailable,
    CandidateCanceled
}

/// <summary>
/// One shadow observation. It deliberately carries no partition key or raw identifier.
/// </summary>
/// <param name="Verdict">The bounded outcome of the comparison.</param>
/// <param name="Peek">The read-only reading taken before the simulated spend, when supported.</param>
/// <param name="Candidate">The candidate's decision, when it produced one.</param>
internal readonly record struct ShadowObservation(
    ShadowVerdict Verdict,
    RateLimitHeadroom? Peek,
    RateLimitDecision? Candidate);

/// <summary>
/// An internal test harness that evaluates an isolated candidate policy next to an already-made
/// live decision. It is not on the request path and it adds no public API.
/// </summary>
/// <remarks>
/// The candidate owns its own limiter instance and state; the harness never shares the live
/// counters with it. One observation is at most one read-only peek plus one simulated acquire.
/// There is no retry and no queue waiting: a candidate exception becomes
/// <see cref="ShadowVerdict.CandidateUnavailable"/> and cancellation becomes
/// <see cref="ShadowVerdict.CandidateCanceled"/>. The live decision is passed by value and is
/// never changed.
/// </remarks>
internal sealed class ShadowRateLimitHarness(IRateLimitAlgorithm candidate) {
    /// <summary>Gets the isolated candidate that would be enforced after promotion.</summary>
    public IRateLimitAlgorithm Candidate { get; } = candidate;

    /// <summary>
    /// Observes one request against the candidate. The caller supplies the live decision so the
    /// harness cannot spend, delay or otherwise touch live quota.
    /// </summary>
    /// <param name="key">The identity key. It is not retained in the result.</param>
    /// <param name="cost">The request cost.</param>
    /// <param name="live">The decision the live policy already made.</param>
    /// <param name="cancellationToken">Bounds the candidate read and acquire.</param>
    public async ValueTask<ShadowObservation> ObserveAsync(
        string key,
        int cost,
        RateLimitDecision live,
        CancellationToken cancellationToken = default) {
        RateLimitHeadroom? peek = null;
        if(this.Candidate is IRateLimitHeadroom headroom) {
            try {
                peek = await headroom.PeekAsync(key, cancellationToken).ConfigureAwait(false);
            }
            catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested) {
                return new(ShadowVerdict.CandidateCanceled, null, null);
            }
            catch {
                return new(ShadowVerdict.CandidateUnavailable, null, null);
            }
        }

        try {
            RateLimitDecision decision = await this.Candidate
                .TryAcquireAsync(key, cost, cancellationToken)
                .ConfigureAwait(false);
            ShadowVerdict verdict = decision.IsAllowed == live.IsAllowed
                ? ShadowVerdict.Agree
                : live.IsAllowed ? ShadowVerdict.CandidateStricter : ShadowVerdict.CandidateLooser;
            return new(verdict, peek, decision);
        }
        catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested) {
            return new(ShadowVerdict.CandidateCanceled, peek, null);
        }
        catch {
            return new(ShadowVerdict.CandidateUnavailable, peek, null);
        }
    }

    /// <summary>
    /// Promotes the candidate to enforcement. Its accumulated state carries over; create a new
    /// candidate to start from empty state again.
    /// </summary>
    public IRateLimitAlgorithm Promote() => this.Candidate;
}
