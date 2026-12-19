using System.Text.Json.Serialization;

namespace Wiaoj.RateLimiting;

/// <summary>Permission to proceed, optionally with the available balance.</summary>
public readonly record struct RateLimitAdmission {
    /// <summary>Creates an admission with an optional nonnegative balance.</summary>
    [JsonConstructor]
    public RateLimitAdmission(long? remaining) {
        if(remaining < 0) throw new ArgumentOutOfRangeException(nameof(remaining));
        this.RemainingQuota = remaining is { } value ? new RemainingQuota(value) : null;
    }

    /// <summary>The remaining balance when known, as a non-negative value object.</summary>
    [JsonIgnore]
    public RemainingQuota? RemainingQuota { get; }

    /// <summary>The remaining balance when known.</summary>
    public long? Remaining => this.RemainingQuota?.Value;
}
