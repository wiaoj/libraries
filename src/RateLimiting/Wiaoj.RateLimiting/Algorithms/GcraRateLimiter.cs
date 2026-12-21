using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Wiaoj.DistributedCounter;
using Wiaoj.Preconditions;
using Wiaoj.RateLimiting.Diagnostics;
using Wiaoj.RateLimiting.Internal;

#pragma warning disable IDE0130 // Namespace does not match folder structure - Public API is intentionally grouped under the package root namespace; folders only organize the implementation.
namespace Wiaoj.RateLimiting;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// A Generic Cell Rate Algorithm (GCRA) <see cref="IRateLimitAlgorithm"/> implemented on top of
/// <see cref="IDistributedCounterFactory"/> using optimistic concurrency (Compare-And-Swap).
/// </summary>
/// <remarks>
/// Counter identity lives in <c>_counterName</c> like the other distributed algorithms. It defaults
/// to the policy name, so existing stored values keep working; a typed request path can supply
/// <c>rq1_...</c> through the internal constructor without changing the algorithm.
/// </remarks>
public sealed class GcraRateLimiter : IStoreBackedRateLimitAlgorithm, IRateLimitHeadroom {
    private const string AlgorithmName = "Gcra";
    private readonly IDistributedCounterFactory _counterFactory;
    private readonly string _policyName;
    private readonly string _counterName;
    private readonly int _limit;
    private readonly TimeSpan _period;
    private readonly long _emissionIntervalTicks;
    private readonly long _burstToleranceTicks;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<GcraRateLimiter> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="GcraRateLimiter"/> class with default policy name.
    /// </summary>
    /// <param name="counterFactory">The counter factory used to resolve backing storage counters.</param>
    /// <param name="limit">The burst capacity limit.</param>
    /// <param name="period">The period required to drain full burst capacity.</param>
    public GcraRateLimiter(
        IDistributedCounterFactory counterFactory,
        int limit,
        TimeSpan period)
        : this(counterFactory, "Gcra", limit, period, TimeProvider.System, NullLogger<GcraRateLimiter>.Instance) { }

    /// <summary>
    /// Initializes a new instance of the <see cref="GcraRateLimiter"/> class with a specific policy name.
    /// </summary>
    /// <param name="counterFactory">The counter factory used to resolve backing storage counters.</param>
    /// <param name="policyName">The name of the rate limiting policy.</param>
    /// <param name="limit">The burst capacity limit.</param>
    /// <param name="period">The period required to drain full burst capacity.</param>
    public GcraRateLimiter(
        IDistributedCounterFactory counterFactory,
        string policyName,
        int limit,
        TimeSpan period)
        : this(counterFactory, policyName, limit, period, TimeProvider.System, NullLogger<GcraRateLimiter>.Instance) { }

    /// <summary>
    /// Initializes a new instance of the <see cref="GcraRateLimiter"/> class with custom time provider.
    /// </summary>
    /// <param name="counterFactory">The counter factory used to resolve backing storage counters.</param>
    /// <param name="policyName">The name of the rate limiting policy.</param>
    /// <param name="limit">The burst capacity limit.</param>
    /// <param name="period">The period required to drain full burst capacity.</param>
    /// <param name="timeProvider">The time provider instance.</param>
    public GcraRateLimiter(
        IDistributedCounterFactory counterFactory,
        string policyName,
        int limit,
        TimeSpan period,
        TimeProvider timeProvider)
        : this(counterFactory, policyName, limit, period, timeProvider, NullLogger<GcraRateLimiter>.Instance) { }

    /// <summary>
    /// Initializes a new instance of the <see cref="GcraRateLimiter"/> class with custom time provider and diagnostic logging.
    /// </summary>
    /// <param name="counterFactory">The counter factory used to resolve backing storage counters.</param>
    /// <param name="policyName">The name of the rate limiting policy.</param>
    /// <param name="limit">The burst capacity limit.</param>
    /// <param name="period">The period required to drain full burst capacity.</param>
    /// <param name="timeProvider">The time provider instance.</param>
    /// <param name="logger">The logger instance.</param>
    public GcraRateLimiter(
        IDistributedCounterFactory counterFactory,
        string policyName,
        int limit,
        TimeSpan period,
        TimeProvider timeProvider,
        ILogger<GcraRateLimiter> logger)
        : this(counterFactory, policyName, policyName, limit, period, timeProvider, logger) { }

    /// <summary>
    /// Initializes a new instance with a counter identity separate from the policy name.
    /// </summary>
    /// <param name="counterFactory">The counter factory used to resolve backing storage counters.</param>
    /// <param name="policyName">The name of the rate limiting policy.</param>
    /// <param name="counterName">The counter identity, for example <c>rq1_...</c> on a typed request path.</param>
    /// <param name="limit">The burst capacity limit.</param>
    /// <param name="period">The period required to drain full burst capacity.</param>
    /// <param name="timeProvider">The time provider instance.</param>
    /// <param name="logger">The logger instance.</param>
    internal GcraRateLimiter(
        IDistributedCounterFactory counterFactory,
        string policyName,
        string counterName,
        int limit,
        TimeSpan period,
        TimeProvider timeProvider,
        ILogger<GcraRateLimiter> logger) {
        Preca.ThrowIfNull(counterFactory);
        Preca.ThrowIfNullOrWhiteSpace(policyName);
        Preca.ThrowIfNullOrWhiteSpace(counterName);
        Preca.ThrowIfNegativeOrZero(limit);
        Preca.ThrowIfNegativeOrZero(period);
        Preca.ThrowIfNull(timeProvider);
        Preca.ThrowIfNull(logger);

        this._counterFactory = counterFactory;
        this._policyName = policyName;
        this._counterName = counterName;
        this._limit = limit;
        this._period = period;
        this._emissionIntervalTicks = period.Ticks / limit;
        this._burstToleranceTicks = this._emissionIntervalTicks * limit;
        this._timeProvider = timeProvider;
        this._logger = logger;
    }

    /// <inheritdoc/>
    public ValueTask<RateLimitDecision> TryAcquireAsync(string key, int cost, CancellationToken cancellationToken = default) =>
        TryAcquireCoreAsync(key, cost, null, cancellationToken);

    ValueTask<RateLimitDecision> IStoreBackedRateLimitAlgorithm.TryAcquireWithStoreFallbackAsync(
        string key, int cost, Func<Exception, RateLimitDecision?>? onStoreFailure, CancellationToken cancellationToken) =>
        TryAcquireCoreAsync(key, cost, onStoreFailure, cancellationToken);

    private async ValueTask<RateLimitDecision> TryAcquireCoreAsync(string key, int cost,
        Func<Exception, RateLimitDecision?>? onStoreFailure, CancellationToken cancellationToken) {
        Preca.ThrowIfNullOrEmpty(key);
        Preca.ThrowIfNegativeOrZero(cost);

        cancellationToken.ThrowIfCancellationRequested();

        if(cost > this._limit) {
            RateLimitDecision overLimitDecision = RateLimitDecision.Denied(RateLimitRejectionReason.CostExceedsCapacity);
            RateLimitingDiagnostics.RecordDecision(this._logger, AlgorithmName, cost, overLimitDecision, this._policyName);
            return overLimitDecision;
        }

        long incrementTicks = this._emissionIntervalTicks * cost;
        IDistributedCounter counter = this._counterFactory.Create(this._counterName, key);
        CounterExpiry expiry = CounterExpiry.From(this._period * 2);

        while(!cancellationToken.IsCancellationRequested) {
            DateTimeOffset now = this._timeProvider.GetUtcNow();
            long nowTicks = now.UtcTicks;

            CounterValue currentCounterVal;
            try {
                currentCounterVal = await counter.GetValueAsync(cancellationToken).ConfigureAwait(false);
            }
            catch(Exception error) when(onStoreFailure is not null && error is not (OperationCanceledException or OutOfMemoryException)) {
                cancellationToken.ThrowIfCancellationRequested();
                if(onStoreFailure(error) is { } fallback) return fallback;
                throw;
            }

            long existingTatTicks = currentCounterVal.Value;

            long baseline = Math.Max(existingTatTicks, nowTicks);
            long newTatTicks = baseline + incrementTicks;
            long allowAtTicks = newTatTicks - this._burstToleranceTicks;

            if(nowTicks < allowAtTicks) {
                TimeSpan retryAfter = TimeSpan.FromTicks(Math.Max(0, allowAtTicks - nowTicks));
                RateLimitDecision deniedDecision = RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, retryAfter, remaining: 0);
                RateLimitingDiagnostics.RecordDecision(this._logger, AlgorithmName, cost, deniedDecision, this._policyName);
                return deniedDecision;
            }

            bool success;
            try {
                success = await counter.TryCompareExchangeAsync(
                    expectedValue: currentCounterVal,
                    newValue: new CounterValue(newTatTicks),
                    expiry: expiry,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch(Exception error) when(onStoreFailure is not null && error is not (OperationCanceledException or OutOfMemoryException)) {
                cancellationToken.ThrowIfCancellationRequested();
                if(onStoreFailure(error) is { } fallback) return fallback;
                throw;
            }

            if(success) {
                DateTimeOffset newTat = new(newTatTicks, TimeSpan.Zero);
                long remaining = GcraMath.ComputeRemaining(newTat, now, this._burstToleranceTicks, this._emissionIntervalTicks);
                RateLimitDecision allowedDecision = RateLimitDecision.Allowed(remaining);
                RateLimitingDiagnostics.RecordDecision(this._logger, AlgorithmName, cost, allowedDecision, this._policyName);
                return allowedDecision;
            }
        }

        return RateLimitDecision.Denied(RateLimitRejectionReason.AcquisitionCanceled);
    }

    /// <inheritdoc/>
    /// <remarks>Reads the stored theoretical arrival time without mutating it.</remarks>
    public async ValueTask<RateLimitHeadroom> PeekAsync(string key, CancellationToken cancellationToken = default) {
        Preca.ThrowIfNullOrEmpty(key);
        cancellationToken.ThrowIfCancellationRequested();

        IDistributedCounter counter = this._counterFactory.Create(this._counterName, key);
        CounterValue current = await counter.GetValueAsync(cancellationToken).ConfigureAwait(false);
        DateTimeOffset now = this._timeProvider.GetUtcNow();
        DateTimeOffset tat = new(current.Value, TimeSpan.Zero);
        long remaining = GcraMath.ComputeRemaining(tat, now, this._burstToleranceTicks, this._emissionIntervalTicks);
        long untilFull = Math.Max(0, tat.UtcTicks - now.UtcTicks);
        return RateLimitHeadroom.Of(this._limit, remaining, TimeSpan.FromTicks(untilFull));
    }
}
