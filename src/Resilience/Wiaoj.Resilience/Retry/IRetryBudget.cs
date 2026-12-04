namespace Wiaoj.Resilience;

/// <summary>Controls admission of extra attempts for a caller-selected, reusable scope.</summary>
public interface IRetryBudget {
    /// <summary>Atomically spends one allowance if available. The initial attempt never calls this method.</summary>
    /// <param name="cancellationToken">The caller's cancellation token.</param>
    /// <returns><see langword="false"/> when no extra attempt may be admitted.</returns>
    ValueTask<bool> TrySpendAsync(CancellationToken cancellationToken);
}
