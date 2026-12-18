using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Collections.Concurrent;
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
    private readonly record struct CachedDenial(long StartedAt, int Cost, RateLimitRejection Rejection);
    private readonly ConcurrentDictionary<string, CachedDenial> _denialCache = new(StringComparer.Ordinal);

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
        ILogger<NegativeCacheRateLimiter> logger) {
        Preca.ThrowIfNull(inner);
        Preca.ThrowIfNull(timeProvider);
        Preca.ThrowIfNull(logger);

        this._inner = inner;
        this._algorithmName = inner.GetType().Name;
        this._timeProvider = timeProvider;
        this._logger = logger;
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

        if(this._denialCache.TryGetValue(key, out CachedDenial cached)) {
            TimeSpan elapsed = this._timeProvider.GetElapsedTime(cached.StartedAt, now);
            TimeSpan delay = cached.Rejection.RetryAfter!.Value;
            if(elapsed < delay && cost == cached.Cost) {
                TimeSpan retryAfter = elapsed > TimeSpan.Zero ? delay - elapsed : delay;
                this._logger.LogNegativeCacheHit(key, this._algorithmName, retryAfter.TotalSeconds);
                return RateLimitDecision.Denied(cached.Rejection.Reason, retryAfter, cached.Rejection.Remaining);
            }

            if(elapsed >= delay) {
                this._denialCache.TryRemove(new KeyValuePair<string, CachedDenial>(key, cached));
            }
        }

        RateLimitDecision decision = await this._inner.TryAcquireAsync(key, cost, cancellationToken).ConfigureAwait(false);

        if(decision is RateLimitRejection { RetryAfter: { } estimate } rejection && estimate > TimeSpan.Zero) {
            // A retry delay can exceed the range of any calendar deadline.
            this._denialCache[key] = new(now, cost, rejection);
        }

        return decision;
    }

    /// <summary>
    /// Clears all tracked in-memory denial cache state.
    /// </summary>
    public void Reset() {
        this._denialCache.Clear();
    }
}