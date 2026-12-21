using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Collections.Concurrent;
using Wiaoj.Preconditions;
using Wiaoj.Primitives;
using Wiaoj.RateLimiting.Diagnostics;

#pragma warning disable IDE0130 // Namespace does not match folder structure - Public API is intentionally grouped under the package root namespace; folders only organize the implementation.
namespace Wiaoj.RateLimiting;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// An exact sliding-window log <see cref="IRateLimitAlgorithm"/> that tracks individual request timestamps.
/// Idle logs are removed in bounded batches as their last timestamps expire.
/// </summary>
/// <remarks>
/// The instance owns a maintenance timer and implements <see cref="IDisposable"/>. Dispose it when the
/// limiter is no longer used; the built-in <see cref="IRateLimiter"/> disposes the algorithms it resolves
/// when its service provider is disposed. After disposal the limiter still answers, but idle keys are
/// reclaimed only when touched or on <see cref="Reset"/>.
/// </remarks>
public sealed class SlidingWindowLogRateLimiter : IRateLimitAlgorithm, IRateLimitHeadroom, IDisposable {
    private const string AlgorithmName = "SlidingWindowLog";
    private readonly int _limit;
    private readonly TimeSpan _window;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<SlidingWindowLogRateLimiter> _logger;
    private readonly ConcurrentDictionary<string, KeyLog> _state = new(StringComparer.Ordinal);
    private readonly SweepMaintenance _maintenance;
    private readonly KeyCapacity? _keyCapacity;

    private static readonly TimeSpan MinimumSweepInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaximumSweepInterval = TimeSpan.FromSeconds(30);

    internal int TrackedKeyCount => this._state.Count;
    internal TimeSpan Window => this._window;
    internal TimeProvider TimeProvider => this._timeProvider;
    internal ConcurrentDictionary<string, KeyLog> State => this._state;
    internal KeyCapacity? KeyCapacity => this._keyCapacity;

    /// <summary>
    /// Initializes a new instance of the <see cref="SlidingWindowLogRateLimiter"/> class.
    /// </summary>
    /// <param name="limit">The maximum total cost allowed within any rolling lookback window.</param>
    /// <param name="window">The rolling lookback window duration.</param>
    public SlidingWindowLogRateLimiter(
        int limit,
        TimeSpan window)
        : this(limit, window, TimeProvider.System, NullLogger<SlidingWindowLogRateLimiter>.Instance) { }

    /// <summary>
    /// Initializes a new instance of the <see cref="SlidingWindowLogRateLimiter"/> class with a custom time provider.
    /// </summary>
    /// <param name="limit">The maximum total cost allowed within any rolling lookback window.</param>
    /// <param name="window">The rolling lookback window duration.</param>
    /// <param name="timeProvider">The time provider instance.</param>
    public SlidingWindowLogRateLimiter(
        int limit,
        TimeSpan window,
        TimeProvider timeProvider)
        : this(limit, window, timeProvider, NullLogger<SlidingWindowLogRateLimiter>.Instance) { }

    /// <summary>
    /// Initializes a new instance of the <see cref="SlidingWindowLogRateLimiter"/> class with a custom time provider and diagnostic logging.
    /// </summary>
    /// <param name="limit">The maximum total cost allowed within any rolling lookback window.</param>
    /// <param name="window">The rolling lookback window duration.</param>
    /// <param name="timeProvider">The time provider instance.</param>
    /// <param name="logger">The logger instance.</param>
    public SlidingWindowLogRateLimiter(
        int limit,
        TimeSpan window,
        TimeProvider timeProvider,
        ILogger<SlidingWindowLogRateLimiter> logger)
        : this(limit, window, null, timeProvider, logger, RateLimitingTracing.DefaultPolicyName) { }

    /// <summary>Creates an exact sliding-window log with a hard bound on retained identities.</summary>
    /// <param name="limit">The maximum cost within the rolling window.</param>
    /// <param name="window">The duration of the rolling window.</param>
    /// <param name="maxTrackedKeys">Positive maximum number of retained identity logs.</param>
    public SlidingWindowLogRateLimiter(int limit, TimeSpan window, int maxTrackedKeys)
        : this(limit, window, maxTrackedKeys, TimeProvider.System) { }

    /// <summary>Creates a bounded exact sliding-window log using the supplied clock.</summary>
    /// <param name="limit">The maximum cost within the rolling window.</param>
    /// <param name="window">The duration of the rolling window.</param>
    /// <param name="maxTrackedKeys">Positive maximum number of retained identity logs.</param>
    /// <param name="timeProvider">The clock used for admission and idle reclamation.</param>
    public SlidingWindowLogRateLimiter(int limit, TimeSpan window, int maxTrackedKeys, TimeProvider timeProvider)
        : this(limit, window, maxTrackedKeys, timeProvider, NullLogger<SlidingWindowLogRateLimiter>.Instance,
            RateLimitingTracing.DefaultPolicyName) { }

    internal SlidingWindowLogRateLimiter(int limit, TimeSpan window, int? maxTrackedKeys, TimeProvider timeProvider,
        ILogger<SlidingWindowLogRateLimiter> logger, string policyName) {
        Preca.ThrowIfNegativeOrZero(limit);
        Preca.ThrowIfNegativeOrZero(window);
        Preca.ThrowIfNull(timeProvider);
        Preca.ThrowIfNull(logger);

        this._limit = limit;
        this._window = window;
        this._timeProvider = timeProvider;
        this._logger = logger;
        if(maxTrackedKeys is { } max) {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(max, nameof(maxTrackedKeys));
            this._keyCapacity = new(max, policyName);
        }
        this._maintenance = new SweepMaintenance(this);
        this._maintenance.Start(timeProvider,
            TimeSpan.FromTicks(Math.Clamp(window.Ticks / 4, MinimumSweepInterval.Ticks, MaximumSweepInterval.Ticks)));
    }

    /// <inheritdoc/>
    public ValueTask<RateLimitDecision> TryAcquireAsync(
        string key,
        int cost,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNullOrEmpty(key);
        Preca.ThrowIfNegativeOrZero(cost);
        cancellationToken.ThrowIfCancellationRequested();

        if(cost > this._limit) {
            RateLimitDecision oversized = RateLimitDecision.Denied(RateLimitRejectionReason.CostExceedsCapacity);
            this.RecordDecision(cost, oversized);
            return ValueTask.FromResult(oversized);
        }

        MonotonicTimestamp now;
        (bool allowed, long totalCost, MonotonicTimestamp? oldestExisting) result;
        while(true) {
            cancellationToken.ThrowIfCancellationRequested();
            KeyLog log;
            if(this._keyCapacity is { } capacity) {
                if(capacity.FindOrAllocate(this._state, key, cancellationToken) is not { } tracked) {
                    cancellationToken.ThrowIfCancellationRequested();
                    RateLimitDecision saturated = RateLimitDecision.Denied(RateLimitRejectionReason.PartitionLimitReached);
                    RateLimitingMetrics.RecordPartitions(capacity.PolicyName, removed: 0, saturated: true);
                    this.RecordDecision(cost, saturated);
                    return ValueTask.FromResult(saturated);
                }
                log = tracked;
            }
            else {
                log = this._state.GetOrAdd(key, static _ => new KeyLog());
            }
            now = this._timeProvider.GetMonotonicTimestamp();
            if(log.TryAdd(now, now - this._window, cost, this._limit, out result)) {
                break;
            }
        }

        (bool allowed, long totalCost, MonotonicTimestamp? oldestExisting) = result;

        if(!allowed) {
            TimeSpan retryAfter = oldestExisting is { } oldest ? (oldest + this._window) - now : this._window;
            if(retryAfter < TimeSpan.Zero) {
                retryAfter = TimeSpan.Zero;
            }

            RateLimitDecision deniedDecision = RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, retryAfter, remaining: 0);
            this.RecordDecision(cost, deniedDecision);
            return ValueTask.FromResult(deniedDecision);
        }

        long remaining = Math.Max(0, this._limit - totalCost);
        RateLimitDecision allowedDecision = RateLimitDecision.Allowed(remaining);
        this.RecordDecision(cost, allowedDecision);
        return ValueTask.FromResult(allowedDecision);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// ResetAfter projects when the oldest live debit will stop counting. A new key at the tracking limit
    /// reports zero remaining and no reset estimate (zero); it never triggers idle reclamation.
    /// </remarks>
    public ValueTask<RateLimitHeadroom> PeekAsync(string key, CancellationToken cancellationToken = default) {
        Preca.ThrowIfNullOrEmpty(key);
        while(true) {
            cancellationToken.ThrowIfCancellationRequested();
            if(!this._state.TryGetValue(key, out KeyLog? log)) {
                long remaining = this._keyCapacity?.IsFull(this._state) is true ? 0 : this._limit;
                return ValueTask.FromResult(RateLimitHeadroom.Of(this._limit, remaining, TimeSpan.Zero));
            }

            MonotonicTimestamp windowStart = this._timeProvider.GetMonotonicTimestamp() - this._window;
            cancellationToken.ThrowIfCancellationRequested();
            if(!log.TryInspect(windowStart, out var observation)) continue;

            // Admission retains entries on the exact cutoff, so the oldest still counts for one more tick.
            TimeSpan resetAfter = observation.Oldest is { } oldest
                ? TimeSpan.FromTicks(long.CreateSaturating((Int128)(oldest - windowStart).Ticks + 1))
                : TimeSpan.Zero;
            return ValueTask.FromResult(RateLimitHeadroom.Of(this._limit, this._limit - observation.Cost, resetAfter));
        }
    }

    /// <summary>
    /// Clears all tracked in-memory timestamp log state.
    /// </summary>
    public void Reset() {
        this._maintenance.Reset(this._state);
    }

    /// <summary>Stops and releases the maintenance timer and its sweep cursor.</summary>
    public void Dispose() => this._maintenance.Dispose();

    private void RecordDecision(int cost, RateLimitDecision decision) {
        if(this._keyCapacity is { } capacity)
            RateLimitingMetrics.RecordDecision(capacity.PolicyName, AlgorithmName, decision, cost);
        else
            RateLimitingDiagnostics.RecordDecision(this._logger, AlgorithmName, cost, decision);
    }
}
