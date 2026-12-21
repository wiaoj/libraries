using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Wiaoj.DistributedCounter;
using Wiaoj.Preconditions;
using Wiaoj.RateLimiting.Diagnostics;

#pragma warning disable IDE0130 // Namespace does not match folder structure - Public API is intentionally grouped under the package root namespace; folders only organize the implementation.
namespace Wiaoj.RateLimiting;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// A distributed fixed-window <see cref="IRateLimitAlgorithm"/> backed by <see cref="IDistributedCounterFactory"/>.
/// </summary>
public sealed class FixedWindowRateLimiter : IStoreBackedRateLimitAlgorithm {
    private const string AlgorithmName = "FixedWindow";
    private readonly IDistributedCounterFactory _counterFactory;
    private readonly string _policyName;
    private readonly string _counterName;
    private readonly string? _requestType;
    private readonly int _limit;
    private readonly TimeSpan _window;
    private readonly ILogger<FixedWindowRateLimiter> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="FixedWindowRateLimiter"/> class with default policy name.
    /// </summary>
    /// <param name="counterFactory">The counter factory used to resolve backing storage counters.</param>
    /// <param name="limit">The maximum cost allowed per window.</param>
    /// <param name="window">The window duration.</param>
    public FixedWindowRateLimiter(
        IDistributedCounterFactory counterFactory,
        int limit,
        TimeSpan window)
        : this(counterFactory, "FixedWindow", limit, window, NullLogger<FixedWindowRateLimiter>.Instance) { }

    /// <summary>
    /// Initializes a new instance of the <see cref="FixedWindowRateLimiter"/> class with a specific policy name.
    /// </summary>
    /// <param name="counterFactory">The counter factory used to resolve backing storage counters.</param>
    /// <param name="policyName">The name of the rate limiting policy.</param>
    /// <param name="limit">The maximum cost allowed per window.</param>
    /// <param name="window">The window duration.</param>
    public FixedWindowRateLimiter(
        IDistributedCounterFactory counterFactory,
        string policyName,
        int limit,
        TimeSpan window)
        : this(counterFactory, policyName, limit, window, NullLogger<FixedWindowRateLimiter>.Instance) { }

    /// <summary>
    /// Initializes a new instance of the <see cref="FixedWindowRateLimiter"/> class with policy name and diagnostic logging.
    /// </summary>
    /// <param name="counterFactory">The counter factory used to resolve backing storage counters.</param>
    /// <param name="policyName">The name of the rate limiting policy.</param>
    /// <param name="limit">The maximum cost allowed per window.</param>
    /// <param name="window">The window duration.</param>
    /// <param name="logger">The logger instance.</param>
    public FixedWindowRateLimiter(
        IDistributedCounterFactory counterFactory,
        string policyName,
        int limit,
        TimeSpan window,
        ILogger<FixedWindowRateLimiter> logger)
        : this(counterFactory, policyName, policyName, null, limit, window, logger) { }

    internal FixedWindowRateLimiter(
        IDistributedCounterFactory counterFactory,
        string policyName,
        string counterName,
        string? requestType,
        int limit,
        TimeSpan window,
        ILogger<FixedWindowRateLimiter> logger) {
        Preca.ThrowIfNull(counterFactory);
        Preca.ThrowIfNullOrWhiteSpace(policyName);
        Preca.ThrowIfNegativeOrZero(limit);
        Preca.ThrowIfNegativeOrZero(window);
        Preca.ThrowIfNull(logger);

        this._counterFactory = counterFactory;
        this._policyName = policyName;
        this._counterName = counterName;
        this._requestType = requestType;
        this._limit = limit;
        this._window = window;
        this._logger = logger;
    }

    internal int Limit => this._limit;

    internal CounterLimitTarget DescribeAtomicCharge(string key, int cost) =>
        new(this._counterFactory, this._counterName, key, cost, this._limit, CounterExpiry.From(this._window));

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
            RateLimitDecision oversized = RateLimitDecision.Denied(RateLimitRejectionReason.CostExceedsCapacity);
            RateLimitingDiagnostics.RecordDecision(this._logger, AlgorithmName, cost, oversized, this._policyName, this._requestType);
            return oversized;
        }

        IDistributedCounter counter = this._counterFactory.Create(this._counterName, key);

        CounterLimitResult result;
        try {
            result = await counter
                .TryIncrementAsync(cost, this._limit, CounterExpiry.From(this._window), cancellationToken)
                .ConfigureAwait(false);
        }
        catch(Exception error) when(onStoreFailure is not null && error is not (OperationCanceledException or OutOfMemoryException)) {
            cancellationToken.ThrowIfCancellationRequested();
            if(onStoreFailure(error) is { } fallback) return fallback;
            throw;
        }

        if(result.IsAllowed) {
            RateLimitDecision allowedDecision = RateLimitDecision.Allowed(result.Remaining);
            RateLimitingDiagnostics.RecordDecision(this._logger, AlgorithmName, cost, allowedDecision, this._policyName, this._requestType);
            return allowedDecision;
        }

        TimeSpan retryAfter = result.Ttl is { } ttl && ttl > TimeSpan.Zero ? ttl : this._window;
        RateLimitDecision deniedDecision = RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, retryAfter, result.Remaining);
        RateLimitingDiagnostics.RecordDecision(this._logger, AlgorithmName, cost, deniedDecision, this._policyName, this._requestType);

        return deniedDecision;
    }
}