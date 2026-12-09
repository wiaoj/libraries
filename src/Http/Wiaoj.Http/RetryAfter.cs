using System.Net.Http.Headers;

namespace Wiaoj.Http;

/// <summary>Interprets the HTTP Retry-After header without deciding whether or when to retry.</summary>
public static class RetryAfter {
    /// <summary>
    /// Returns the relative delay, or null for an absent/unusable field or an HTTP date that has elapsed.
    /// Explicit delta-seconds of zero remains a usable zero delay.
    /// </summary>
    /// <remarks>Uses the platform's typed parser. A malformed field or a delta outside its supported range is unusable.</remarks>
    public static TimeSpan? GetDelay(HttpResponseHeaders headers) => GetDelay(headers, TimeProvider.System);

    public static TimeSpan? GetDelay(HttpResponseHeaders headers, TimeProvider clock) {
        ArgumentNullException.ThrowIfNull(headers);
        ArgumentNullException.ThrowIfNull(clock);
        RetryConditionHeaderValue? value = headers.RetryAfter;
        if(value?.Delta is { } delta) {
            return delta;
        }

        if(value?.Date is { } date) {
            TimeSpan delay = date - clock.GetUtcNow();
            return delay > TimeSpan.Zero ? delay : null;
        }

        return null;
    }

    /// <summary>
    /// Captures the hint for deferred use. An HTTP date is interpreted once using UTC; subsequent time
    /// spent waiting is measured using the provider's monotonic timestamp, not the wall clock.
    /// </summary>
    public static RetryAfterCountdown? Capture(HttpResponseHeaders headers) => Capture(headers, TimeProvider.System);

    public static RetryAfterCountdown? Capture(HttpResponseHeaders headers, TimeProvider clock) =>
        GetDelay(headers, clock) is { } delay ? new(delay, clock) : null;

    /// <summary>
    /// Converts a relative delay to whole delta-seconds, rounding up without floating-point conversion.
    /// Clamps to the supported typed-header range. Nonpositive delays produce zero.
    /// </summary>
    public static int ToDeltaSeconds(TimeSpan delay) {
        if(delay <= TimeSpan.Zero) {
            return 0;
        }

        long seconds = Math.DivRem(delay.Ticks, TimeSpan.TicksPerSecond, out long remainder);
        return (int)Math.Min(int.MaxValue, seconds + (remainder == 0 ? 0 : 1));
    }
}

/// <summary>A process-local countdown for a previously interpreted Retry-After hint. Do not persist it.</summary>
public sealed class RetryAfterCountdown {
    private readonly TimeProvider _clock;
    private readonly long _timestamp;

    internal RetryAfterCountdown(TimeSpan delay, TimeProvider clock) {
        InitialDelay = delay;
        _clock = clock;
        _timestamp = clock.GetTimestamp();
    }

    /// <summary>The original delay before subtracting elapsed time.</summary>
    public TimeSpan InitialDelay { get; }

    /// <summary>Returns the remaining delay, with a lower bound of zero.</summary>
    public TimeSpan GetRemainingDelay() {
        TimeSpan elapsed = _clock.GetElapsedTime(_timestamp);
        return elapsed <= TimeSpan.Zero ? InitialDelay : elapsed >= InitialDelay ? TimeSpan.Zero : InitialDelay - elapsed;
    }
}
