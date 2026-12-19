using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace Wiaoj.RateLimiting;

/// <summary>An admission or a rejection. The default decision is an unspecified rejection.</summary>
[Union]
[JsonConverter(typeof(RateLimitDecisionJsonConverter))]
public readonly record struct RateLimitDecision : IUnion {
    private readonly RateLimitRejectionReason _reason;

    /// <summary>Creates an admission.</summary>
    public RateLimitDecision(RateLimitAdmission admission) {
        IsAllowed = true;
        Remaining = admission.Remaining;
    }

    /// <summary>Creates a rejection.</summary>
    public RateLimitDecision(RateLimitRejection rejection) {
        this._reason = rejection.Reason == RateLimitRejectionReason.Unspecified ? default : rejection.Reason;
        RetryAfter = rejection.RetryAfter;
        Remaining = rejection.Remaining;
    }

    /// <summary>Whether the request may proceed.</summary>
    public bool IsAllowed { get; }

    /// <summary>Optional retry estimate from the rejecting rule.</summary>
    public TimeSpan? RetryAfter { get; }

    /// <summary>The remaining balance when known.</summary>
    public long? Remaining { get; }

    /// <summary>None on admission, otherwise the rejection cause.</summary>
    public RateLimitRejectionReason RejectionReason => IsAllowed ? RateLimitRejectionReason.Admitted
        : this._reason == default ? RateLimitRejectionReason.Unspecified : this._reason;

    /// <summary>Admits with an unknown balance.</summary>
    public static RateLimitDecision Allowed() => new RateLimitAdmission();

    /// <summary>Admits with a known balance.</summary>
    public static RateLimitDecision Allowed(long remaining) => new RateLimitAdmission(remaining);

    /// <summary>Rejects with a cause and optional delay and balance estimates.</summary>
    public static RateLimitDecision Denied(RateLimitRejectionReason reason, TimeSpan? retryAfter = null, long? remaining = null)
        => new RateLimitRejection(reason, retryAfter, remaining);

    /// <summary>Boxed case for untyped consumers. Prefer typed patterns.</summary>
    public object Value => IsAllowed ? new RateLimitAdmission(Remaining) : new RateLimitRejection(RejectionReason, RetryAfter, Remaining);

    /// <summary>Every decision, including default, has a case.</summary>
    public bool HasValue => true;

    /// <summary>Extracts the admission without boxing.</summary>
    public bool TryGetValue(out RateLimitAdmission value) {
        value = IsAllowed ? new(Remaining) : default;
        return IsAllowed;
    }

    /// <summary>Extracts the rejection without boxing.</summary>
    public bool TryGetValue(out RateLimitRejection value) {
        value = IsAllowed ? default : new(RejectionReason, RetryAfter, Remaining);
        return !IsAllowed;
    }
}
