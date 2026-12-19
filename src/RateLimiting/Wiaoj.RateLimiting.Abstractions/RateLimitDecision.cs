using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace Wiaoj.RateLimiting;

/// <summary>An admission or a rejection. The default decision is an unspecified rejection.</summary>
[Union]
[JsonConverter(typeof(RateLimitDecisionJsonConverter))]
public readonly record struct RateLimitDecision : IUnion {
    private readonly RateLimitAdmission _admission;
    private readonly RateLimitRejection _rejection;
    private readonly bool _admitted;

    /// <summary>Creates an admission.</summary>
    public RateLimitDecision(RateLimitAdmission admission) {
        this._admission = admission;
        this._admitted = true;
    }

    /// <summary>Creates a rejection.</summary>
    public RateLimitDecision(RateLimitRejection rejection) => this._rejection = rejection;

    /// <summary>Whether the request may proceed.</summary>
    public bool IsAllowed => this._admitted;

    /// <summary>Optional retry estimate from the rejecting rule.</summary>
    public TimeSpan? RetryAfter => this._admitted ? null : this._rejection.RetryAdvice?.Delay;

    /// <summary>The remaining balance when known.</summary>
    public long? Remaining => this._admitted ? this._admission.RemainingQuota?.Value : this._rejection.RemainingQuota?.Value;

    /// <summary>None on admission, otherwise the rejection cause.</summary>
    public RateLimitRejectionReason RejectionReason => this._admitted
        ? RateLimitRejectionReason.Admitted
        : this._rejection.Reason;

    /// <summary>Admits with an unknown balance.</summary>
    public static RateLimitDecision Allowed() => new RateLimitAdmission();

    /// <summary>Admits with a known balance.</summary>
    public static RateLimitDecision Allowed(long remaining) => new RateLimitAdmission(remaining);

    /// <summary>Rejects with a cause and optional delay and balance estimates.</summary>
    public static RateLimitDecision Denied(RateLimitRejectionReason reason, TimeSpan? retryAfter = null, long? remaining = null)
        => new RateLimitRejection(reason, retryAfter, remaining);

    /// <summary>Boxed case for untyped consumers. Prefer typed patterns.</summary>
    public object Value => this._admitted ? this._admission : this._rejection;

    /// <summary>Every decision, including default, has a case.</summary>
    public bool HasValue => true;

    /// <summary>Extracts the admission without boxing.</summary>
    public bool TryGetValue(out RateLimitAdmission value) {
        value = this._admission;
        return this._admitted;
    }

    /// <summary>Extracts the rejection without boxing.</summary>
    public bool TryGetValue(out RateLimitRejection value) {
        value = this._rejection;
        return !this._admitted;
    }
}
