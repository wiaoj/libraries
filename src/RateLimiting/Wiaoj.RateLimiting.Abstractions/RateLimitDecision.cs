using System.Text.Json.Serialization;
using Wiaoj.Preconditions;

namespace Wiaoj.RateLimiting;

/// <summary>
/// Represents an admission or rejection. Legacy denials carry an unspecified reason.
/// </summary>
/// <param name="IsAllowed">Indicates whether the request is allowed to proceed.</param>
/// <param name="RetryAfter">Optional retry estimate. Absence conveys no rejection reason.</param>
/// <param name="Remaining">The remaining request capacity or tokens for the key, if available.</param>
public readonly record struct RateLimitDecision(bool IsAllowed, TimeSpan? RetryAfter, long? Remaining) {
    private readonly RateLimitRejectionReason _reason;

    /// <summary>None on admission. Legacy and default denials are Unspecified.</summary>
    public RateLimitRejectionReason RejectionReason => IsAllowed ? RateLimitRejectionReason.None
        : this._reason == RateLimitRejectionReason.None ? RateLimitRejectionReason.Unspecified : this._reason;

    /// <summary>Reads both legacy three-field payloads and explicit rejection causes.</summary>
    [JsonConstructor]
    public RateLimitDecision(bool isAllowed, TimeSpan? retryAfter, long? remaining, RateLimitRejectionReason rejectionReason)
        : this(isAllowed, retryAfter, remaining) {
        if(!Enum.IsDefined(rejectionReason) || (isAllowed && rejectionReason != RateLimitRejectionReason.None)) {
            throw new ArgumentOutOfRangeException(nameof(rejectionReason));
        }
        if(retryAfter < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(retryAfter));
        if(remaining < 0) throw new ArgumentOutOfRangeException(nameof(remaining));
        if(rejectionReason == RateLimitRejectionReason.CostExceedsCapacity && retryAfter.HasValue) {
            throw new ArgumentException("Waiting cannot make this cost fit.", nameof(retryAfter));
        }
        this._reason = rejectionReason == RateLimitRejectionReason.Unspecified ? default : rejectionReason;
    }

    /// <summary>Creates a rejection with an explicit cause and optional retry and balance estimates.</summary>
    public static RateLimitDecision DeniedFor(RateLimitRejectionReason reason, TimeSpan? retryAfter = null, long? remaining = null) {
        if(reason == RateLimitRejectionReason.None) throw new ArgumentOutOfRangeException(nameof(reason));
        return new RateLimitDecision(false, retryAfter, remaining, reason);
    }

    /// <summary>Projects this decision into the admission or rejection case for pattern matching.</summary>
    public RateLimitOutcome AsOutcome() => new(this);

    /// <summary>
    /// Creates a decision indicating the request was permitted with unknown remaining capacity.
    /// </summary>
    /// <returns>An allowed <see cref="RateLimitDecision"/>.</returns>
    public static RateLimitDecision Allowed() {
        return new RateLimitDecision(true, null, null);
    }

    /// <summary>
    /// Creates a decision indicating the request was permitted with a known remaining capacity.
    /// </summary>
    /// <param name="remaining">The remaining capacity or tokens. Must be non-negative.</param>
    /// <returns>An allowed <see cref="RateLimitDecision"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="remaining"/> is negative.</exception>
    public static RateLimitDecision Allowed(long remaining) {
        Preca.ThrowIfNegative(remaining);
        return new RateLimitDecision(true, null, remaining);
    }

    /// <summary>
    /// Creates a decision indicating the request was denied with a retry duration.
    /// </summary>
    /// <param name="retryAfter">The duration to wait before retrying. Must be non-negative.</param>
    /// <returns>A denied <see cref="RateLimitDecision"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="retryAfter"/> is negative.</exception>
    public static RateLimitDecision Denied(TimeSpan retryAfter) {
        Preca.ThrowIfNegative(retryAfter);
        return new RateLimitDecision(false, retryAfter, 0);
    }

    /// <summary>
    /// Creates a decision indicating the request was denied with a retry duration and remaining capacity.
    /// </summary>
    /// <param name="retryAfter">The duration to wait before retrying. Must be non-negative.</param>
    /// <param name="remaining">The remaining capacity. Must be non-negative.</param>
    /// <returns>A denied <see cref="RateLimitDecision"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="retryAfter"/> or <paramref name="remaining"/> is negative.</exception>
    public static RateLimitDecision Denied(TimeSpan retryAfter, long remaining) {
        Preca.ThrowIfNegative(retryAfter);
        Preca.ThrowIfNegative(remaining);
        return new RateLimitDecision(false, retryAfter, remaining);
    }
}
