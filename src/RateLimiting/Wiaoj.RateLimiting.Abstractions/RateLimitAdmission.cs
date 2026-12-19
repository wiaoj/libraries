using System.Text.Json.Serialization;

namespace Wiaoj.RateLimiting;

/// <summary>Permission to proceed, optionally with the available balance.</summary>
public readonly record struct RateLimitAdmission {
    /// <summary>Creates an admission with an optional nonnegative balance.</summary>
    [JsonConstructor]
    public RateLimitAdmission(long? remaining) {
        if(remaining < 0) throw new ArgumentOutOfRangeException(nameof(remaining));
        Remaining = remaining;
    }

    /// <summary>The remaining balance when known.</summary>
    public long? Remaining { get; }
}
