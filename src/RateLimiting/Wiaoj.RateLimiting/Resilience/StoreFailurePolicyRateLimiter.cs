#pragma warning disable IDE0130 // Namespace does not match folder structure - Public API is intentionally grouped under the package root namespace; folders only organize the implementation.
namespace Wiaoj.RateLimiting;
#pragma warning restore IDE0130 // Namespace does not match folder structure

internal class StoreFailurePolicyRateLimiter(
    IStoreBackedRateLimitAlgorithm algorithm, Func<Exception, RateLimitDecision?> resolveFailure) : IRateLimitAlgorithm, IDisposable {
    internal static IRateLimitAlgorithm Create(IRateLimitAlgorithm algorithm, string policyName,
        Func<Exception, RateLimitDecision?> resolveFailure) {
        if(algorithm is not IStoreBackedRateLimitAlgorithm store)
            throw new InvalidOperationException($"Policy '{policyName}': OnStoreFailure must directly wrap a store-backed algorithm.");

        return algorithm is IRateLimitHeadroom headroom
            ? new WithHeadroom(store, resolveFailure, headroom)
            : new StoreFailurePolicyRateLimiter(store, resolveFailure);
    }

    public async ValueTask<RateLimitDecision> TryAcquireAsync(string key, int cost, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        RateLimitDecision decision = await algorithm.TryAcquireWithStoreFallbackAsync(key, cost, resolveFailure, cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return decision;
    }

    /// <summary>Disposes the wrapped algorithm once.</summary>
    public void Dispose() {
        if(Interlocked.Exchange(ref this._disposed, 1) != 0) return;
        if(algorithm is IDisposable disposable) disposable.Dispose();
    }
    private int _disposed;

    private sealed class WithHeadroom(IStoreBackedRateLimitAlgorithm algorithm,
        Func<Exception, RateLimitDecision?> resolveFailure, IRateLimitHeadroom headroom)
        : StoreFailurePolicyRateLimiter(algorithm, resolveFailure), IRateLimitHeadroom {
        public ValueTask<RateLimitHeadroom> PeekAsync(string key, CancellationToken cancellationToken = default) =>
            headroom.PeekAsync(key, cancellationToken);
    }
}
