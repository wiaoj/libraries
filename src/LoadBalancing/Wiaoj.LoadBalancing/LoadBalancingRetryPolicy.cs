using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing;

/// <summary>Opt-in retry budget for one replay-safe executor operation.</summary>
/// <remarks>
/// A configured policy never retries a result whose <see cref="LoadBalancingWorkResult{TResult}.ReplaySafety"/>
/// is not <see cref="LoadBalancingReplaySafety.ReplaySafe"/>, even when the optional predicate accepts it.
/// Work exceptions and admission denials are not retried. The delay holds no endpoint or pool capacity.
/// </remarks>
public sealed class LoadBalancingRetryPolicy<TResult> {
    private readonly Func<LoadBalancingWorkResult<TResult>, int, bool>? _shouldRetry;

    /// <summary>Creates a policy with a total attempt limit, a fixed backoff and an optional result filter.</summary>
    /// <param name="maxAttempts">Total attempts including the first. One attempt disables retrying.</param>
    /// <param name="delay">Wait between a released attempt and the next selection.</param>
    /// <param name="shouldRetry">Additional filter over a replay-safe result and the completed attempt count.</param>
    public LoadBalancingRetryPolicy(int maxAttempts, TimeSpan delay,
        Func<LoadBalancingWorkResult<TResult>, int, bool>? shouldRetry = null) {
        Preca.ThrowIf(maxAttempts < 1, static () => new ArgumentOutOfRangeException(nameof(maxAttempts)));
        Preca.ThrowIf(delay < TimeSpan.Zero, static () => new ArgumentOutOfRangeException(nameof(delay)));
        MaxAttempts = maxAttempts;
        Delay = delay;
        _shouldRetry = shouldRetry;
    }

    /// <summary>Total attempts including the first.</summary>
    public int MaxAttempts { get; }

    /// <summary>Fixed wait between attempts.</summary>
    public TimeSpan Delay { get; }

    internal bool ShouldRetry(LoadBalancingWorkResult<TResult> result, int completedAttempts) =>
        completedAttempts < MaxAttempts &&
        result.ReplaySafety == LoadBalancingReplaySafety.ReplaySafe &&
        (_shouldRetry?.Invoke(result, completedAttempts) ?? true);
}
