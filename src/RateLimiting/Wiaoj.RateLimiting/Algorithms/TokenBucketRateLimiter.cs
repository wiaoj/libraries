using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Collections.Concurrent;
using Wiaoj.Concurrency;
using Wiaoj.Preconditions;
using Wiaoj.Primitives;
using Wiaoj.RateLimiting.Diagnostics;

namespace Wiaoj.RateLimiting;

/// <summary>
/// An in-memory token-bucket <see cref="IRateLimitAlgorithm"/> that allows bursts up to capacity and refills at a steady rate.
/// </summary>
public sealed class TokenBucketRateLimiter : IRateLimitAlgorithm, IRateLimitHeadroom {
    private const string AlgorithmName = "TokenBucket";
    private readonly int _capacity;
    private readonly TimeSpan _window;
    private static readonly RateLimitDecision Canceled = RateLimitDecision.Denied(RateLimitRejectionReason.AcquisitionCanceled);
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<TokenBucketRateLimiter> _logger;
    private readonly ConcurrentDictionary<string, BucketState> _state = new(StringComparer.Ordinal);

    /// <summary>
    /// Initializes a new instance of the <see cref="TokenBucketRateLimiter"/> class.
    /// </summary>
    /// <param name="capacity">The maximum token capacity.</param>
    /// <param name="window">The duration required to refill from empty to full capacity.</param>
    public TokenBucketRateLimiter(
        int capacity,
        TimeSpan window)
        : this(capacity, window, TimeProvider.System, NullLogger<TokenBucketRateLimiter>.Instance) { }

    /// <summary>
    /// Initializes a new instance of the <see cref="TokenBucketRateLimiter"/> class with a custom time provider.
    /// </summary>
    /// <param name="capacity">The maximum token capacity.</param>
    /// <param name="window">The duration required to refill from empty to full capacity.</param>
    /// <param name="timeProvider">The time provider instance.</param>
    public TokenBucketRateLimiter(
        int capacity,
        TimeSpan window,
        TimeProvider timeProvider)
        : this(capacity, window, timeProvider, NullLogger<TokenBucketRateLimiter>.Instance) { }

    /// <summary>
    /// Initializes a new instance of the <see cref="TokenBucketRateLimiter"/> class with a custom time provider and diagnostic logging.
    /// </summary>
    /// <param name="capacity">The maximum token capacity.</param>
    /// <param name="window">The duration required to refill from empty to full capacity.</param>
    /// <param name="timeProvider">The time provider instance.</param>
    /// <param name="logger">The logger instance.</param>
    public TokenBucketRateLimiter(
        int capacity,
        TimeSpan window,
        TimeProvider timeProvider,
        ILogger<TokenBucketRateLimiter> logger) {
        Preca.ThrowIfNegativeOrZero(capacity);
        Preca.ThrowIfNegativeOrZero(window);
        Preca.ThrowIfNull(timeProvider);
        Preca.ThrowIfNull(logger);

        this._capacity = capacity;
        this._window = window;
        this._timeProvider = timeProvider;
        this._logger = logger;
    }

    /// <inheritdoc/>
    public ValueTask<RateLimitDecision> TryAcquireAsync(
        string key,
        int cost,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNullOrEmpty(key);
        Preca.ThrowIfNegativeOrZero(cost);

        cancellationToken.ThrowIfCancellationRequested();

        MonotonicTimestamp now = this._timeProvider.GetMonotonicTimestamp();

        RateLimitDecision decision = this._state.CompareAndSwap(
            key,
            (cost, capacity: this._capacity, windowTicks: this._window.Ticks, now),
            static (current, state) => Charge(current, state.cost, state.capacity, state.windowTicks, state.now),
            Canceled,
            cancellationToken);

        RateLimitingDiagnostics.RecordDecision(this._logger, AlgorithmName, key, cost, decision);
        return ValueTask.FromResult(decision);
    }

    internal static (BucketState Next, RateLimitDecision Decision, bool Update) Charge(
        BucketState? current, int cost, int capacity, long windowTicks, MonotonicTimestamp now) {
        Int128 credits = AvailableCredits(current, capacity, windowTicks, now);
        long remaining = (long)(credits / windowTicks);
        if(cost > capacity) {
            return (default, RateLimitDecision.Denied(RateLimitRejectionReason.CostExceedsCapacity, remaining: remaining), false);
        }

        Int128 required = (Int128)cost * windowTicks;
        if(credits < required) {
            return (default, RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded,
                RefillTime(required - credits, capacity), remaining), false);
        }

        BucketState next = new(credits - required, now);
        return (next, RateLimitDecision.Allowed(remaining - cost), true);
    }

    /// <inheritdoc/>
    /// <remarks>ResetAfter is the projected time until a full refill with no additional spend.</remarks>
    public ValueTask<RateLimitHeadroom> PeekAsync(string key, CancellationToken cancellationToken = default) {
        Preca.ThrowIfNullOrEmpty(key);
        cancellationToken.ThrowIfCancellationRequested();

        BucketState? current = this._state.TryGetValue(key, out var snapshot) ? snapshot : null;
        MonotonicTimestamp now = this._timeProvider.GetMonotonicTimestamp();
        long windowTicks = this._window.Ticks;
        Int128 credits = AvailableCredits(current, this._capacity, windowTicks, now);
        return ValueTask.FromResult(RateLimitHeadroom.Of(this._capacity, (long)(credits / windowTicks),
            RefillTime((Int128)this._capacity * windowTicks - credits, this._capacity)));
    }

    // One token costs windowTicks credits; each elapsed tick restores capacity credits.
    // Int32 capacity × Int64 ticks fits in Int128, without rounding at either boundary.
    private static Int128 AvailableCredits(BucketState? current, int capacity, long windowTicks, MonotonicTimestamp now) {
        Int128 full = (Int128)capacity * windowTicks;
        if(current is not { } existing) return full;
        long elapsed = Math.Max(0L, (now - existing.LastRefill).Ticks);
        return Int128.Min(full, existing.Credits + (Int128)elapsed * capacity);
    }

    private static TimeSpan RefillTime(Int128 missingCredits, int capacity) =>
        TimeSpan.FromTicks((long)((missingCredits + capacity - 1) / capacity));

    internal int RetainedEntryCount => this._state.Count;

    /// <summary>
    /// Clears all tracked in-memory bucket state.
    /// </summary>
    public void Reset() {
        this._state.Clear();
    }

    internal readonly record struct BucketState(Int128 Credits, MonotonicTimestamp LastRefill);
}