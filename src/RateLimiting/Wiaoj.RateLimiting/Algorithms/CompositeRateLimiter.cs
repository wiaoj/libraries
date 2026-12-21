using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Wiaoj.Preconditions;
using Wiaoj.RateLimiting.Diagnostics;

#pragma warning disable IDE0130 // Namespace does not match folder structure - Public API is intentionally grouped under the package root namespace; folders only organize the implementation.
namespace Wiaoj.RateLimiting;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// A composite <see cref="IRateLimitAlgorithm"/> that evaluates a sequence of rate limiting tiers.
/// All tiers must allow the acquisition for the request to proceed.
/// </summary>
/// <remarks>
/// The composite takes ownership of the tier instances passed to it: <see cref="Dispose"/> disposes
/// each distinct tier once. Callers must not reuse a tier after handing it to a composite.
/// </remarks>
public sealed class CompositeRateLimiter : IRateLimitAlgorithm, IDisposable {
    private const string AlgorithmName = "Composite";
    private readonly IReadOnlyList<IRateLimitAlgorithm> _algorithms;
    private readonly ILogger<CompositeRateLimiter> _logger;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="CompositeRateLimiter"/> class.
    /// </summary>
    /// <param name="algorithms">The sequence of rate limiting algorithms to evaluate in order.</param>
    public CompositeRateLimiter(params IReadOnlyList<IRateLimitAlgorithm> algorithms) : this(algorithms, NullLogger<CompositeRateLimiter>.Instance) { }

    /// <summary>
    /// Initializes a new instance of the <see cref="CompositeRateLimiter"/> class with diagnostic logging.
    /// </summary>
    /// <param name="algorithms">The sequence of rate limiting algorithms to evaluate in order.</param>
    /// <param name="logger">The logger instance.</param>
    public CompositeRateLimiter(IReadOnlyList<IRateLimitAlgorithm> algorithms, ILogger<CompositeRateLimiter> logger) {
        Preca.ThrowIfNull(algorithms);
        Preca.ThrowIfNull(logger);

        if(algorithms.Count == 0) {
            throw new ArgumentException("Composite rate limiter requires at least one algorithm tier.", nameof(algorithms));
        }

        this._algorithms = algorithms;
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

        long minRemaining = long.MaxValue;

        for(int i = 0; i < this._algorithms.Count; i++) {
            IRateLimitAlgorithm algorithm = this._algorithms[i];
            RateLimitDecision decision = await algorithm.TryAcquireAsync(key, cost, cancellationToken).ConfigureAwait(false);

            if(!decision.IsAllowed) {
                RateLimitingDiagnostics.RecordDecision(this._logger, AlgorithmName, cost, decision);
                return decision;
            }

            if(decision.Remaining.HasValue && decision.Remaining.Value < minRemaining) {
                minRemaining = decision.Remaining.Value;
            }
        }

        long? effectiveRemaining = minRemaining == long.MaxValue ? null : minRemaining;
        RateLimitDecision allowedDecision = effectiveRemaining.HasValue
            ? RateLimitDecision.Allowed(effectiveRemaining.Value)
            : RateLimitDecision.Allowed();

        RateLimitingDiagnostics.RecordDecision(this._logger, AlgorithmName, cost, allowedDecision);
        return allowedDecision;
    }

    /// <summary>Disposes each distinct tier that owns resources. Repeated calls do nothing.</summary>
    public void Dispose() {
        if(this._disposed) return;
        this._disposed = true;

        HashSet<IRateLimitAlgorithm> seen = new(ReferenceEqualityComparer.Instance);
        foreach(IRateLimitAlgorithm algorithm in this._algorithms) {
            if(algorithm is IDisposable disposable && seen.Add(algorithm)) {
                disposable.Dispose();
            }
        }
    }
}