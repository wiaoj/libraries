using Wiaoj.Preconditions;

namespace Wiaoj.RateLimiting;

/// <summary>The result of checking ordered rate limit tiers.</summary>
/// <param name="Decision">The first denial, or the last tier's allowed decision.</param>
/// <param name="RejectedPolicyName">The first policy to deny the acquisition, or null when allowed.</param>
public readonly record struct RateLimitTierDecision(RateLimitDecision Decision, string? RejectedPolicyName);

/// <summary>Runs named policies with independent keys without depending on a host or transport.</summary>
public static class RateLimitTierExtensions {
    /// <summary>Acquires the same cost in each tier in order until one denies.</summary>
    /// <remarks>
    /// A prior successful tier is not rolled back if a later tier denies, fails, or is cancelled.
    /// Remaining capacity is for the deciding tier, not an aggregate. Do not mutate the tier list during the call.
    /// </remarks>
    /// <param name="limiter">The limiter with the named policies already configured.</param>
    /// <param name="tiers">The nonempty list of policy and key pairs.</param>
    /// <param name="cost">The positive cost applied to each tier.</param>
    /// <param name="cancellationToken">Cancels the current acquisition and stops subsequent tiers.</param>
    /// <returns>The deciding rate limit decision and any rejected policy name.</returns>
    public static async ValueTask<RateLimitTierDecision> TryAcquireTiersAsync(
        this IRateLimiter limiter, IReadOnlyList<RateLimitTier> tiers, int cost, CancellationToken cancellationToken) {
        Preca.ThrowIfNull(limiter);
        Preca.ThrowIfNull(tiers);
        Preca.ThrowIfNegativeOrZero(cost);
        if(tiers.Count == 0) {
            throw new ArgumentException("At least one rate limit tier is required.", nameof(tiers));
        }

        // Validate the request shape before any tier spends quota.
        foreach(RateLimitTier tier in tiers) {
            Preca.ThrowIfNullOrWhiteSpace(tier.PolicyName);
            Preca.ThrowIfNullOrWhiteSpace(tier.Key);
        }

        RateLimitDecision decision = RateLimitDecision.Allowed();
        foreach(RateLimitTier tier in tiers) {
            cancellationToken.ThrowIfCancellationRequested();
            decision = await limiter.TryAcquireAsync(tier.PolicyName, tier.Key, cost, cancellationToken).ConfigureAwait(false);
            if(!decision.IsAllowed) {
                return new RateLimitTierDecision(decision, tier.PolicyName);
            }
        }

        return new RateLimitTierDecision(decision, RejectedPolicyName: null);
    }
}
