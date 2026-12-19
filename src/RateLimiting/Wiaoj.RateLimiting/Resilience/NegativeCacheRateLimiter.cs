using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Wiaoj.Preconditions;
using Wiaoj.RateLimiting.Diagnostics;

namespace Wiaoj.RateLimiting;

/// <summary>
/// An in-memory L1 negative-cache decorator that short-circuits rate-limited keys directly in RAM,
/// deflecting repeated spam without querying remote storage.
/// </summary>
public sealed class NegativeCacheRateLimiter : IRateLimitAlgorithm {
    private readonly IRateLimitAlgorithm _inner;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<NegativeCacheRateLimiter> _logger;
    private readonly string _algorithmName;
    internal const int DefaultMaxEntries = 4096;
    private readonly int _maxEntries;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, LinkedListNode<CachedDenial>> _denialCache = new(StringComparer.Ordinal);
    private readonly LinkedList<CachedDenial> _insertionOrder = new();
    private long _generation;

    private readonly record struct CachedDenial(string Key, long StartedAt, int Cost, RateLimitRejection Rejection);

    internal int RetainedEntryCount {
        get { lock(this._gate) return this._denialCache.Count; }
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="NegativeCacheRateLimiter"/> class.
    /// </summary>
    /// <param name="inner">The underlying rate limiting algorithm to guard.</param>
    public NegativeCacheRateLimiter(IRateLimitAlgorithm inner)
        : this(inner, TimeProvider.System, NullLogger<NegativeCacheRateLimiter>.Instance) { }

    /// <summary>
    /// Initializes a new instance of the <see cref="NegativeCacheRateLimiter"/> class with a custom time provider.
    /// </summary>
    /// <param name="inner">The underlying rate limiting algorithm to guard.</param>
    /// <param name="timeProvider">The time provider instance.</param>
    public NegativeCacheRateLimiter(
        IRateLimitAlgorithm inner,
        TimeProvider timeProvider)
        : this(inner, timeProvider, NullLogger<NegativeCacheRateLimiter>.Instance) { }

    /// <summary>
    /// Initializes a new instance of the <see cref="NegativeCacheRateLimiter"/> class with a custom time provider and diagnostic logging.
    /// </summary>
    /// <param name="inner">The underlying rate limiting algorithm to guard.</param>
    /// <param name="timeProvider">The time provider instance.</param>
    /// <param name="logger">The logger instance.</param>
    public NegativeCacheRateLimiter(
        IRateLimitAlgorithm inner,
        TimeProvider timeProvider,
        ILogger<NegativeCacheRateLimiter> logger)
        : this(inner, timeProvider, logger, DefaultMaxEntries) { }

    /// <summary>Creates a denial cache with a fixed entry limit. At capacity the oldest entry is evicted.</summary>
    /// <param name="inner">The authoritative limiting algorithm.</param>
    /// <param name="timeProvider">The monotonic time source for cached retry deadlines.</param>
    /// <param name="logger">The logger for cache hits.</param>
    /// <param name="maxEntries">Maximum number of retained denied keys per cache.</param>
    public NegativeCacheRateLimiter(IRateLimitAlgorithm inner, TimeProvider timeProvider,
        ILogger<NegativeCacheRateLimiter> logger, int maxEntries) {
        Preca.ThrowIfNull(inner);
        Preca.ThrowIfNull(timeProvider);
        Preca.ThrowIfNull(logger);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxEntries);

        this._inner = inner;
        this._algorithmName = inner.GetType().Name;
        this._timeProvider = timeProvider;
        this._logger = logger;
        this._maxEntries = maxEntries;
    }

    /// <inheritdoc/>
    public async ValueTask<RateLimitDecision> TryAcquireAsync(
        string key,
        int cost,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNullOrEmpty(key);
        Preca.ThrowIfNegativeOrZero(cost);

        cancellationToken.ThrowIfCancellationRequested();
        long now = this._timeProvider.GetTimestamp();

        if(this.TryRead(key, cost, now, out var hit, out long generation)) {
            cancellationToken.ThrowIfCancellationRequested();
            this._logger.LogNegativeCacheHit(this._algorithmName, hit.RetryAfter!.Value.TotalSeconds);
            return hit;
        }

        RateLimitDecision decision = await this._inner.TryAcquireAsync(key, cost, cancellationToken).ConfigureAwait(false);

        if(decision is RateLimitRejection { Reason: RateLimitRejectionReason.QuotaExceeded, RetryAdvice: { } advice } rejection
            && advice.Delay > TimeSpan.Zero && !cancellationToken.IsCancellationRequested
            && this._timeProvider.GetElapsedTime(now) < advice.Delay
            && this.Remember(new(key, now, cost, rejection), generation)) {
            RateLimitingMetrics.RecordNegativeCacheEviction();
        }

        return decision;
    }

    private bool TryRead(string key, int cost, long now, out RateLimitDecision decision, out long generation) {
        lock(this._gate) {
            generation = this._generation;
            if(this._denialCache.TryGetValue(key, out var node)) {
                CachedDenial cached = node.Value;
                TimeSpan elapsed = this._timeProvider.GetElapsedTime(cached.StartedAt, now);
                TimeSpan delay = cached.Rejection.RetryAdvice!.Value.Delay;
                if(elapsed >= delay) this.Remove(node);
                else if(cost == cached.Cost) {
                    TimeSpan retryAfter = elapsed > TimeSpan.Zero ? delay - elapsed : delay;
                    decision = RateLimitDecision.Denied(cached.Rejection.Reason, retryAfter, cached.Rejection.RemainingQuota?.Value);
                    return true;
                }
            }
            decision = default;
            return false;
        }
    }

    private bool Remember(CachedDenial denial, long generation) {
        lock(this._gate) {
            if(generation != this._generation) return false;
            if(this._denialCache.TryGetValue(denial.Key, out var old)) {
                if(old.Value.StartedAt > denial.StartedAt) return false;
                this.Remove(old);
            }

            bool evicted = this._denialCache.Count == this._maxEntries;
            if(evicted) this.Remove(this._insertionOrder.First!);
            this._denialCache.Add(denial.Key, this._insertionOrder.AddLast(denial));
            return evicted;
        }
    }

    private void Remove(LinkedListNode<CachedDenial> node) {
        this._denialCache.Remove(node.Value.Key);
        this._insertionOrder.Remove(node);
    }

    /// <summary>Clears cached denials without modifying the authoritative limiter or its balances.</summary>
    public void Reset() {
        lock(this._gate) {
            this._generation++;
            this._denialCache.Clear();
            this._insertionOrder.Clear();
        }
    }
}
