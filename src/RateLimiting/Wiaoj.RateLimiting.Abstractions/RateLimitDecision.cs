using System.Text.Json.Serialization;
using Wiaoj.Preconditions;

namespace Wiaoj.RateLimiting;

/// <summary>
/// Represents an admission or rejection. Legacy denials carry an unspecified reason.
/// </summary>
public readonly record struct RateLimitDecision {
    private readonly RateLimitRejectionReason _reason;

    /// <summary>Creates an admission or a legacy denial with unspecified cause.</summary>
    public RateLimitDecision(bool IsAllowed, TimeSpan? RetryAfter, long? Remaining) {
        this.IsAllowed = IsAllowed;
        this.RetryAfter = RetryAfter;
        this.Remaining = Remaining;
    }

    /// <summary>Changing a denial to an admission clears all denial-only metadata.</summary>
    public bool IsAllowed {
        get;
        init {
            field = value;
            if(value) {
                this._reason = default;
                this.RetryAfter = null;
            }
        }
    }

    /// <summary>Optional retry estimate. Absence conveys no rejection reason.</summary>
    public TimeSpan? RetryAfter {
        get;
        init {
            if(value < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(RetryAfter));
            if(value.HasValue && (IsAllowed || RejectionReason == RateLimitRejectionReason.CostExceedsCapacity)) {
                throw new ArgumentException("This decision cannot include retry advice.", nameof(RetryAfter));
            }
            field = value;
        }
    }

    /// <summary>The remaining capacity or tokens for the key, if available.</summary>
    public long? Remaining {
        get;
        init {
            if(value < 0) throw new ArgumentOutOfRangeException(nameof(Remaining));
            field = value;
        }
    }

    /// <summary>Deconstructs a decision into its original three components.</summary>
    public void Deconstruct(out bool IsAllowed, out TimeSpan? RetryAfter, out long? Remaining) {
        IsAllowed = this.IsAllowed;
        RetryAfter = this.RetryAfter;
        Remaining = this.Remaining;
    }

    /// <summary>None on admission. Legacy and default denials are Unspecified.</summary>
    public RateLimitRejectionReason RejectionReason => IsAllowed ? RateLimitRejectionReason.None
        : this._reason == RateLimitRejectionReason.None ? RateLimitRejectionReason.Unspecified : this._reason;

    /// <summary>Reads both legacy three-field payloads and explicit rejection causes.</summary>
    [JsonConstructor]
    public RateLimitDecision(bool isAllowed, TimeSpan? retryAfter, long? remaining, RateLimitRejectionReason rejectionReason)
        : this(isAllowed, null, remaining) {
        if(!Enum.IsDefined(rejectionReason) || (isAllowed && rejectionReason != RateLimitRejectionReason.None)) {
            throw new ArgumentOutOfRangeException(nameof(rejectionReason));
        }
        this._reason = rejectionReason == RateLimitRejectionReason.Unspecified ? default : rejectionReason;
        this.RetryAfter = retryAfter;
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
