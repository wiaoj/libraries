using System.Runtime.CompilerServices;

namespace Wiaoj.RateLimiting;

/// <summary>Pattern matching view of a decision. Serialize the original decision for wire compatibility.</summary>
[Union]
public readonly struct RateLimitOutcome : IUnion {
    private readonly RateLimitDecision _decision;

    internal RateLimitOutcome(RateLimitDecision decision) => this._decision = decision;

    /// <summary>Creates an admitted outcome.</summary>
    public RateLimitOutcome(RateLimitAdmission admission) =>
        this._decision = admission.Remaining is long remaining ? RateLimitDecision.Allowed(remaining) : RateLimitDecision.Allowed();

    /// <summary>Creates a rejected outcome.</summary>
    public RateLimitOutcome(RateLimitRejection rejection) =>
        this._decision = RateLimitDecision.DeniedFor(rejection.Reason, rejection.RetryAfter, rejection.Remaining);

    /// <summary>Boxed case for untyped consumers. Use typed patterns on the hot path.</summary>
    public object Value => TryGetValue(out RateLimitAdmission admitted) ? admitted : Rejection;

    /// <summary>A default decision is an unspecified rejection.</summary>
    public bool HasValue => true;

    private RateLimitRejection Rejection => new(this._decision.RejectionReason, this._decision.RetryAfter, this._decision.Remaining);

    /// <summary>Extracts admission details.</summary>
    public bool TryGetValue(out RateLimitAdmission value) {
        value = this._decision.IsAllowed ? new(this._decision.Remaining) : default;
        return this._decision.IsAllowed;
    }

    /// <summary>Extracts rejection details.</summary>
    public bool TryGetValue(out RateLimitRejection value) {
        value = this._decision.IsAllowed ? default : Rejection;
        return !this._decision.IsAllowed;
    }
}

/// <summary>The admitted case of a rate limit decision.</summary>
public readonly record struct RateLimitAdmission(long? Remaining);

/// <summary>The denied case of a rate limit decision.</summary>
public readonly record struct RateLimitRejection(RateLimitRejectionReason Reason, TimeSpan? RetryAfter = null, long? Remaining = null);
