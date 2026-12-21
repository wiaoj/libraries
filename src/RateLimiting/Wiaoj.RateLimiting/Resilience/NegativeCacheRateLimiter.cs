using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Wiaoj.Preconditions;
using Wiaoj.RateLimiting.Diagnostics;

#pragma warning disable IDE0130 // Namespace does not match folder structure - Public API is intentionally grouped under the package root namespace; folders only organize the implementation.
namespace Wiaoj.RateLimiting;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// An in-memory L1 negative-cache decorator that short-circuits rate-limited keys directly in RAM,
/// deflecting repeated spam without querying remote storage.
/// </summary>
public sealed class NegativeCacheRateLimiter : IRateLimitAlgorithm, IDisposable {
    private readonly IRateLimitAlgorithm _inner;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<NegativeCacheRateLimiter> _logger;
    private readonly string _algorithmName;
    internal const int DefaultMaxEntries = 4096;
    private readonly int _maxEntries;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, LinkedListNode<CachedDenial>> _denialCache = new(StringComparer.Ordinal);
    private readonly LinkedList<CachedDenial> _insertionOrder = new();
    private LinkedListNode<CachedDenial>? _sweepCursor;
    private long _generation;
    private int _disposed;

    internal const int MaxPruneExaminations = 256;
    // A full live cache must not pay a 256-entry scan on every insertion.
    private static readonly TimeSpan CapacitySweepInterval = TimeSpan.FromSeconds(1);
    private long _lastCapacitySweepTimestamp;

    private readonly record struct CachedDenial(string Key, long StartedAt, int Cost, RateLimitRejection Rejection, RetryAdvice Advice);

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
            && this.Remember(new(key, now, cost, rejection, advice), generation)) {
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
                TimeSpan delay = cached.Advice.Delay;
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
        bool evicted;
        int swept = 0;
        lock(this._gate) {
            if(generation != this._generation) return false;
            if(this._denialCache.TryGetValue(denial.Key, out var old)) {
                if(old.Value.StartedAt > denial.StartedAt) return false;
                this.Remove(old);
            }

            long now = this._timeProvider.GetTimestamp();
            if(this._denialCache.Count == this._maxEntries
                && this._timeProvider.GetElapsedTime(this._lastCapacitySweepTimestamp, now) >= CapacitySweepInterval) {
                // A full live cache would otherwise pay a 256-entry scan on every insertion.
                this._lastCapacitySweepTimestamp = now;
                // Expired denials are dead weight: reclaim them before displacing a live one.
                swept = this.PruneExpiredUnderLock(now, MaxPruneExaminations);
                // The cursor may not have visited an already-expired head; reclaim it instead
                // of counting it as an eviction of live state.
                while(this._denialCache.Count == this._maxEntries && this._insertionOrder.First is { } head
                    && this._timeProvider.GetElapsedTime(head.Value.StartedAt, now) >= head.Value.Advice.Delay) {
                    this.Remove(head);
                    swept++;
                }
            }
            evicted = this._denialCache.Count == this._maxEntries;
            if(evicted) this.Remove(this._insertionOrder.First!);
            this._denialCache.Add(denial.Key, this._insertionOrder.AddLast(denial));
        }
        if(swept > 0) RateLimitingMetrics.RecordNegativeCacheCleanup(swept);
        return evicted;
    }

    /// <summary>Reclaims expired denials in bounded batches without touching authoritative quota.</summary>
    /// <remarks>Call periodically when the cache is idle. The oldest unexamined entry is revisited on the next call.
    /// Eviction never restores quota because every miss consults the wrapped algorithm.</remarks>
    /// <returns>The number of expired entries removed by this pass.</returns>
    public int PruneIdle() {
        int removed;
        lock(this._gate) {
            removed = this.PruneExpiredUnderLock(this._timeProvider.GetTimestamp(), MaxPruneExaminations);
        }
        if(removed > 0) RateLimitingMetrics.RecordNegativeCacheCleanup(removed);
        return removed;
    }

    // Insertion order is not expiry order: each denial carries its own retry delay.
    private int PruneExpiredUnderLock(long now, int budget) {
        if(this._insertionOrder.Count == 0) {
            this._sweepCursor = null;
            return 0;
        }

        this._sweepCursor ??= this._insertionOrder.First;
        int removed = 0;
        int limit = Math.Min(budget, this._insertionOrder.Count);
        for(int examined = 0; examined < limit && this._sweepCursor is { } node; examined++) {
            LinkedListNode<CachedDenial>? next = node.Next ?? this._insertionOrder.First;
            CachedDenial cached = node.Value;
            TimeSpan elapsed = this._timeProvider.GetElapsedTime(cached.StartedAt, now);
            if(elapsed >= cached.Advice.Delay) {
                this.Remove(node);
                removed++;
            }
            this._sweepCursor = this._insertionOrder.Count == 0 ? null : next;
        }
        return removed;
    }

    private void Remove(LinkedListNode<CachedDenial> node) {
        if(ReferenceEquals(this._sweepCursor, node)) this._sweepCursor = null;
        this._denialCache.Remove(node.Value.Key);
        this._insertionOrder.Remove(node);
    }

    /// <summary>Clears cached denials without modifying the authoritative limiter or its balances.</summary>
    public void Reset() {
        lock(this._gate) {
            this._generation++;
            this._denialCache.Clear();
            this._insertionOrder.Clear();
            this._sweepCursor = null;
        }
    }

    /// <summary>Disposes the wrapped algorithm once.</summary>
    public void Dispose() {
        if(Interlocked.Exchange(ref this._disposed, 1) != 0) return;
        if(this._inner is IDisposable disposable) disposable.Dispose();
    }
}
