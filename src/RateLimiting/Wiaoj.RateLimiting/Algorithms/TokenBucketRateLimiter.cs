using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Collections.Concurrent;
using Wiaoj.Concurrency;
using Wiaoj.Preconditions;
using Wiaoj.Primitives;
using Wiaoj.RateLimiting.Diagnostics;
using Wiaoj.RateLimiting.Internal;

#pragma warning disable IDE0130 // Namespace does not match folder structure - Public API is intentionally grouped under the package root namespace; folders only organize the implementation.
namespace Wiaoj.RateLimiting;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// An in-memory token-bucket <see cref="IRateLimitAlgorithm"/> that allows bursts up to capacity and refills at a steady rate.
/// </summary>
public sealed class TokenBucketRateLimiter : IRateLimitAlgorithm, IRateLimitHeadroom {
    private const string AlgorithmName = "TokenBucket";
    private readonly int _capacity;
    private readonly double _refillPerSecond;
    private readonly TimeSpan _window;
    private static readonly RateLimitDecision Canceled = RateLimitDecision.Denied(RateLimitRejectionReason.AcquisitionCanceled);
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<TokenBucketRateLimiter> _logger;
    private readonly ConcurrentDictionary<string, BucketState> _state = new(StringComparer.Ordinal);
    private readonly BoundedTokenBuckets? _bounded;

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
        ILogger<TokenBucketRateLimiter> logger)
        : this(capacity, window, null, timeProvider, logger) { }

    /// <summary>Creates a token bucket with a hard bound on retained identities.</summary>
    /// <param name="capacity">The maximum token capacity per identity.</param>
    /// <param name="window">The duration required for an empty bucket to refill.</param>
    /// <param name="maxTrackedKeys">Positive maximum number of retained identity buckets.</param>
    public TokenBucketRateLimiter(int capacity, TimeSpan window, int maxTrackedKeys)
        : this(capacity, window, maxTrackedKeys, TimeProvider.System) { }

    /// <summary>Creates a bounded token bucket using the supplied clock.</summary>
    /// <param name="capacity">The maximum token capacity per identity.</param>
    /// <param name="window">The duration required for an empty bucket to refill.</param>
    /// <param name="maxTrackedKeys">Positive maximum number of retained identity buckets.</param>
    /// <param name="timeProvider">The clock used for refill and reclamation.</param>
    public TokenBucketRateLimiter(int capacity, TimeSpan window, int maxTrackedKeys, TimeProvider timeProvider)
        : this(capacity, window, maxTrackedKeys, timeProvider, NullLogger<TokenBucketRateLimiter>.Instance) { }

    private TokenBucketRateLimiter(int capacity, TimeSpan window, int? maxTrackedKeys, TimeProvider timeProvider,
        ILogger<TokenBucketRateLimiter> logger) {
        Preca.ThrowIfNegativeOrZero(capacity);
        Preca.ThrowIfNegativeOrZero(window);
        Preca.ThrowIfNull(timeProvider);
        Preca.ThrowIfNull(logger);

        this._capacity = capacity;
        this._window = window;
        this._refillPerSecond = capacity / window.TotalSeconds;
        this._timeProvider = timeProvider;
        this._logger = logger;
        if(maxTrackedKeys is int max) {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(max, nameof(maxTrackedKeys));
            this._bounded = new(RateLimitingTracing.DefaultPolicyName, new BucketSettings(capacity, window, max), timeProvider);
        }
    }

    /// <inheritdoc/>
    public ValueTask<RateLimitDecision> TryAcquireAsync(
        string key,
        int cost,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNullOrEmpty(key);
        Preca.ThrowIfNegativeOrZero(cost);

        cancellationToken.ThrowIfCancellationRequested();

        if(this._bounded is { } bounded) {
            RateLimitDecision result = bounded.Charge(key, cost, cancellationToken);
            RateLimitingMetrics.RecordDecision(RateLimitingTracing.DefaultPolicyName, AlgorithmName, result, cost);
            return ValueTask.FromResult(result);
        }

        MonotonicTimestamp now = this._timeProvider.GetMonotonicTimestamp();

        RateLimitDecision decision = this._state.CompareAndSwap(
            key,
            (cost, capacity: this._capacity, refillPerSec: this._refillPerSecond, window: this._window, now),
            static (current, state) => Charge(current, state.cost, state.capacity, state.refillPerSec, state.window, state.now),
            Canceled,
            cancellationToken);

        RateLimitingDiagnostics.RecordDecision(this._logger, AlgorithmName, cost, decision);
        return ValueTask.FromResult(decision);
    }

    internal static (BucketState Next, RateLimitDecision Decision, bool Update) Charge(
        BucketState? current, int cost, int capacity, double refillPerSecond, TimeSpan window, MonotonicTimestamp now) {
        double tokens = AvailableTokens(current, capacity, refillPerSecond, window, now, out var emptyReset);

        // Waiting cannot make a request larger than a full bucket fit.
        if(cost > capacity) {
            return (default, RateLimitDecision.Denied(RateLimitRejectionReason.CostExceedsCapacity, remaining: (long)tokens), false);
        }

        if(tokens < cost) {
            TimeSpan retryAfter = cost == capacity && emptyReset is { } untilFull
                ? untilFull : TimeSpan.FromSeconds((cost - tokens) / refillPerSecond);
            return (default, RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, retryAfter, (long)tokens), false);
        }

        BucketState next = new(tokens - cost, now);
        return (next, RateLimitDecision.Allowed((long)next.Tokens), true);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// ResetAfter projects a full refill with no additional spend. A new identity blocked by the tracking bound
    /// reports no available capacity and the projected time until a slot can be reclaimed, without pruning or allocating.
    /// Use acquisition to distinguish tracking saturation from token exhaustion.
    /// </remarks>
    public ValueTask<RateLimitHeadroom> PeekAsync(string key, CancellationToken cancellationToken = default) {
        Preca.ThrowIfNullOrEmpty(key);
        cancellationToken.ThrowIfCancellationRequested();

        if(this._bounded is { } bounded) return ValueTask.FromResult(bounded.Peek(key, cancellationToken));

        BucketState? current = this._state.TryGetValue(key, out var snapshot) ? snapshot : null;
        MonotonicTimestamp now = this._timeProvider.GetMonotonicTimestamp();
        return ValueTask.FromResult(Inspect(current, this._capacity, this._refillPerSecond, this._window, now));
    }

    internal static RateLimitHeadroom Inspect(BucketState? current, int capacity, double refillPerSecond,
        TimeSpan window, MonotonicTimestamp now) {
        double available = AvailableTokens(current, capacity, refillPerSecond, window, now, out var emptyReset);
        if(emptyReset is { } untilFull) return RateLimitHeadroom.Of(capacity, (long)available, untilFull);
        double fractionToRefill = (capacity - available) / capacity;
        long ticks = long.CreateSaturating(Math.Ceiling(fractionToRefill * window.Ticks));
        return RateLimitHeadroom.Of(capacity, (long)available, TimeSpan.FromTicks(ticks));
    }

    private static double AvailableTokens(BucketState? current, int capacity, double refillPerSecond,
        TimeSpan window, MonotonicTimestamp now, out TimeSpan? emptyReset) {
        emptyReset = null;
        if(current is not { } existing) return capacity;
        TimeSpan elapsed = now - existing.LastRefill;
        if(elapsed >= window) return capacity;
        if(elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
        double available = existing.Tokens + elapsed.TotalSeconds * refillPerSecond;
        if(existing.Tokens == 0) {
            emptyReset = window - elapsed;
            // A long window may round window-minus-one-tick up to full in binary64.
            // From empty we know that it cannot be full before the exact deadline.
            if(available >= capacity) return Math.BitDecrement((double)capacity);
        }
        return Math.Min(capacity, available);
    }

    internal int RetainedEntryCount => this._bounded?.Count ?? this._state.Count;

    /// <summary>Reclaims the idle, fully refilled prefix of the bounded identity index without removing live buckets.</summary>
    /// <remarks>Call from the owning application's maintenance loop if reclamation is needed without traffic.
    /// The legacy unbounded form does not prune and returns zero. No background timer is owned by this type.</remarks>
    /// <returns>The number of bounded identity entries removed.</returns>
    public int PruneIdle() => this._bounded?.PruneIdle() ?? 0;

    /// <summary>
    /// Clears all tracked in-memory bucket state.
    /// </summary>
    public void Reset() {
        if(this._bounded is { } bounded) bounded.Reset();
        else this._state.Clear();
    }

    internal readonly record struct BucketState(double Tokens, MonotonicTimestamp LastRefill);
}