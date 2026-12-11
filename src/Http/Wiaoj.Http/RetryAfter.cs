using System.Net.Http.Headers;
using Wiaoj.Http.Internal;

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
        // Read the cached typed value directly: formatting and reparsing would allocate and lose subsecond precision.
        RetryConditionHeaderValue? value = headers.RetryAfter;
        if(value?.Delta is { } delta) return delta;
        if(value?.Date is { } date) {
            TimeSpan delay = date - clock.GetUtcNow();
            return delay > TimeSpan.Zero ? delay : null;
        }
        return null;
    }

    /// <summary>Reads an explicit delay, clamping an elapsed HTTP date to zero. Missing and unusable input remain distinct cases.</summary>
    public static HttpResult<TimeSpan> Read(HttpResponseHeaders headers, TimeProvider? clock = null, HttpInputLimits? limits = null) {
        ArgumentNullException.ThrowIfNull(headers);
        if(!headers.NonValidated.TryGetValues("Retry-After", out var fields)) return new HttpAbsent();
        limits ??= HttpInputLimits.Unlimited;
        long length = 0;
        foreach(string field in fields) {
            length += field.Length;
            if(!limits.Allows(length, fields.Count)) return new HttpLimitExceeded();
        }
        return fields.Count == 1 ? Read(fields.ToString(), clock, limits) : new HttpInvalid();
    }

    /// <summary>Reads one raw Retry-After field using the platform grammar and clock.</summary>
    public static HttpResult<TimeSpan> Read(string? fieldValue, TimeProvider? clock = null, HttpInputLimits? limits = null) {
        if(fieldValue is null) return new HttpAbsent();
        if(!(limits ?? HttpInputLimits.Unlimited).Allows(fieldValue.Length, 1)) return new HttpLimitExceeded();
        if(!RetryConditionHeaderValue.TryParse(fieldValue, out var value)) {
            var raw = fieldValue.AsSpan().Trim(HttpSyntax.OptionalWhitespace);
            bool numeric = !raw.IsEmpty;
            foreach(char c in raw) if(!char.IsAsciiDigit(c)) { numeric = false; break; }
            return numeric ? new HttpUnsupported() : new HttpInvalid();
        }
        if(value.Delta is { } delta) return new HttpSuccess<TimeSpan>(delta);
        var delay = value.Date!.Value - (clock ?? TimeProvider.System).GetUtcNow();
        return new HttpSuccess<TimeSpan>(delay > TimeSpan.Zero ? delay : TimeSpan.Zero);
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
