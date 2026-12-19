namespace Wiaoj.RateLimiting;

/// <summary>A non-negative estimate of how long to wait before retrying.</summary>
public readonly record struct RetryAdvice {
    /// <summary>Creates retry advice; negative values are rejected.</summary>
    /// <param name="delay">The suggested wait.</param>
    public RetryAdvice(TimeSpan delay) {
        if(delay < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(delay), "Retry advice cannot be negative.");
        Delay = delay;
    }

    /// <summary>The suggested wait.</summary>
    public TimeSpan Delay { get; }
}
