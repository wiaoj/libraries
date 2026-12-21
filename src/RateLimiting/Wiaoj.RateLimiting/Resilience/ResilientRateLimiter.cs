using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Wiaoj.Preconditions;
using Wiaoj.RateLimiting.Diagnostics;

#pragma warning disable IDE0130 // Namespace does not match folder structure - Public API is intentionally grouped under the package root namespace; folders only organize the implementation.
namespace Wiaoj.RateLimiting;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// A resilient decorator for <see cref="IRateLimitAlgorithm"/> that provides Fail-Open semantics.
/// If the underlying distributed store fails or throws an exception, requests are allowed through.
/// </summary>
public sealed class ResilientRateLimiter : IRateLimitAlgorithm, IDisposable {
    private readonly IRateLimitAlgorithm _inner;
    private readonly ILogger<ResilientRateLimiter> _logger;
    private readonly string _algorithmName;
    private int _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="ResilientRateLimiter"/> class.
    /// </summary>
    /// <param name="inner">The underlying rate limiting algorithm to guard.</param>
    public ResilientRateLimiter(IRateLimitAlgorithm inner)
        : this(inner, NullLogger<ResilientRateLimiter>.Instance) { }

    /// <summary>
    /// Initializes a new instance of the <see cref="ResilientRateLimiter"/> class with diagnostic logging.
    /// </summary>
    /// <param name="inner">The underlying rate limiting algorithm to guard.</param>
    /// <param name="logger">The logger instance.</param>
    public ResilientRateLimiter(
        IRateLimitAlgorithm inner,
        ILogger<ResilientRateLimiter> logger) {
        Preca.ThrowIfNull(inner);
        Preca.ThrowIfNull(logger);

        this._inner = inner;
        this._algorithmName = inner.GetType().Name;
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

        RateLimitDecision decision;
        try {
            decision = await this._inner.TryAcquireAsync(key, cost, cancellationToken).ConfigureAwait(false);
        }
        catch(OperationCanceledException) {
            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
        catch(Exception) {
            cancellationToken.ThrowIfCancellationRequested();
            this._logger.LogStorageFailureFallback(this._algorithmName);
            decision = RateLimitDecision.Allowed();
        }

        cancellationToken.ThrowIfCancellationRequested();
        return decision;
    }

    /// <summary>Disposes the wrapped algorithm once.</summary>
    public void Dispose() {
        if(Interlocked.Exchange(ref this._disposed, 1) != 0) return;
        if(this._inner is IDisposable disposable) disposable.Dispose();
    }
}