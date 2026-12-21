namespace Wiaoj.RateLimiting;

/// <summary>A non-negative amount of quota that is still available.</summary>
public readonly record struct RemainingQuota {
    /// <summary>Creates a quota reading; negative values are rejected.</summary>
    /// <param name="value">The available units.</param>
    public RemainingQuota(long value) {
        if(value < 0)
            throw new ArgumentOutOfRangeException(nameof(value), "Remaining quota cannot be negative.");
        Value = value;
    }

    /// <summary>The available units.</summary>
    public long Value { get; }
}
