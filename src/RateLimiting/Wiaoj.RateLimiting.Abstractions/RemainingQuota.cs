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

    /// <summary>No quota left.</summary>
    public static RemainingQuota Zero => new(0);

    /// <summary>Parses a non-negative integer using the supplied culture.</summary>
    public static RemainingQuota Parse(string s, IFormatProvider? provider) =>
        new(long.Parse(s, System.Globalization.NumberStyles.Integer, provider));

    /// <summary>Attempts to parse a non-negative integer using the supplied culture.</summary>
    public static bool TryParse([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? s, IFormatProvider? provider,
        out RemainingQuota result) {
        if(long.TryParse(s, System.Globalization.NumberStyles.Integer, provider, out long value) && value >= 0) {
            result = new(value);
            return true;
        }
        result = default;
        return false;
    }
}
