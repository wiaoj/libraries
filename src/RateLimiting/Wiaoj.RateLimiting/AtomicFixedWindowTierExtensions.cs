using Wiaoj.DistributedCounter;
using Wiaoj.Preconditions;
using Wiaoj.RateLimiting.Internal;

namespace Wiaoj.RateLimiting;

/// <summary>Opt-in all-or-none composition for supported named fixed-window policies.</summary>
public static class AtomicFixedWindowTierExtensions {
    /// <summary>Charges the same positive cost to every named tier as one operation, or charges none.</summary>
    /// <remarks>
    /// Only unwrapped built-in fixed-window policies and immediate counters on the same atomic storage instance
    /// are supported. No sequential fallback or automatic retry occurs. If a cost is larger than any tier's capacity,
    /// the first oversized tier wins after route validation; otherwise the provider identifies the first quota
    /// rejection. A known quota rejection has no retry estimate. Provider failures, including an indeterminate
    /// submitted update, propagate rather than being represented as a quota decision.
    /// <para>
    /// This is one atomic unit for a supported group of fixed-window counter charges. It does not include local
    /// concurrency permits, mixed typed policies, decorators, or any other state owner: those configurations are
    /// rejected instead of being charged as if they shared the counter transaction.
    /// </para>
    /// </remarks>
    /// <param name="limiter">The built-in rate limiter containing the named policies.</param>
    /// <param name="tiers">The nonempty list of up to 64 ordered policy and identity pairs.</param>
    /// <param name="cost">The positive cost applied to each tier.</param>
    /// <param name="cancellationToken">Cancels work before the provider's commit boundary.</param>
    /// <returns>A denial identifying its tier, or the remaining balance in the last committed tier.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="limiter"/> or <paramref name="tiers"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="cost"/> is not positive, or <paramref name="tiers"/> is empty or has more than 64 entries.</exception>
    /// <exception cref="ArgumentException">A tier has a blank policy name or key, or two tiers resolve to one physical key.</exception>
    /// <exception cref="KeyNotFoundException">A named policy is not registered.</exception>
    /// <exception cref="NotSupportedException">A tier is not an unwrapped fixed-window policy, or the resolved counters do not share one provider that supports atomic groups.</exception>
    /// <exception cref="OperationCanceledException">Cancellation was requested before the provider's commit boundary.</exception>
    public static async ValueTask<RateLimitTierDecision> TryAcquireAtomicFixedWindowTiersAsync(
        this IRateLimiter limiter, IReadOnlyList<RateLimitTier> tiers, int cost, CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(limiter);
        Preca.ThrowIfNull(tiers);
        Preca.ThrowIfNegativeOrZero(cost);
        cancellationToken.ThrowIfCancellationRequested();
        if(limiter is not DefaultRateLimiter)
            throw new NotSupportedException("Atomic fixed-window tiers require the built-in rate limiter.");

        int count = tiers.Count;
        Preca.ThrowIfOutOfRange(count, 1, IAtomicCounterIncrementStorage.MaxKeys, nameof(tiers));

        RateLimitTier[] requested = new RateLimitTier[count];
        for(int i = 0; i < count; i++) {
            RateLimitTier tier = tiers[i];
            Preca.ThrowIfNullOrWhiteSpace(tier.PolicyName);
            Preca.ThrowIfNullOrWhiteSpace(tier.Key);
            requested[i] = tier;
        }

        CounterLimitTarget[] charges = new CounterLimitTarget[count];
        int oversized = -1;
        for(int i = 0; i < count; i++) {
            cancellationToken.ThrowIfCancellationRequested();
            RateLimitTier tier = requested[i];
            if(limiter.GetPolicy(tier.PolicyName) is not FixedWindowRateLimiter policy)
                throw new NotSupportedException("Atomic tiers require unwrapped fixed-window policies.");
            charges[i] = policy.DescribeAtomicCharge(tier.Key, cost);
            if(oversized < 0 && cost > policy.Limit) oversized = i;
        }

        CounterLimitGroup group = CounterLimitGroup.Prepare(charges, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if(oversized >= 0)
            return new(RateLimitDecision.Denied(RateLimitRejectionReason.CostExceedsCapacity), requested[oversized].PolicyName);

        CounterValue[] committed = new CounterValue[count];
        CounterGroupLimitResult result = await group.TryIncrementAsync(committed, cancellationToken).ConfigureAwait(false);
        if(result.Rejection is { } rejection) {
            int refused = group.IndexOf(rejection.Key);
            if(refused < 0)
                throw new InvalidOperationException("The atomic provider reported a key outside the submitted group.");
            return new(RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, remaining: 0), requested[refused].PolicyName);
        }

        return new(RateLimitDecision.Allowed(long.CreateSaturating((Int128)charges[^1].Ceiling - committed[^1].Value)), null);
    }
}
