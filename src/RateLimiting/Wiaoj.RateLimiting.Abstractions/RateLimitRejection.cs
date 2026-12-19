using System.Text.Json.Serialization;

namespace Wiaoj.RateLimiting;

/// <summary>Refusal with an explicit cause. Default represents an unspecified refusal.</summary>
public readonly record struct RateLimitRejection {
    private readonly RateLimitRejectionReason _reason;

    /// <summary>Creates a refusal with optional delay and balance estimates.</summary>
    [JsonConstructor]
    public RateLimitRejection(RateLimitRejectionReason reason, TimeSpan? retryAfter = null, long? remaining = null) {
        if(reason == RateLimitRejectionReason.Admitted || !Enum.IsDefined(reason)) throw new ArgumentOutOfRangeException(nameof(reason));
        if(remaining < 0) throw new ArgumentOutOfRangeException(nameof(remaining));
        if(retryAfter < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(retryAfter));
        if(reason == RateLimitRejectionReason.CostExceedsCapacity && retryAfter.HasValue) {
            throw new ArgumentException("Waiting cannot make this cost fit.", nameof(retryAfter));
        }
        this._reason = reason == RateLimitRejectionReason.Unspecified ? default : reason;
        RetryAfter = retryAfter;
        Remaining = remaining;
    }

    /// <summary>Why the request was refused.</summary>
    public RateLimitRejectionReason Reason => this._reason == default ? RateLimitRejectionReason.Unspecified : this._reason;

    /// <summary>Optional retry estimate.</summary>
    public TimeSpan? RetryAfter { get; }

    /// <summary>The remaining balance when known.</summary>
    public long? Remaining { get; }
}
