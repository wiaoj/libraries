namespace Wiaoj.Resilience;

/// <summary>A caller-selected asynchronous fallback for a particular terminal exception or result.</summary>
public sealed class ResilienceFallback<TResult> {
    private Func<Exception, bool>? ShouldHandleException { get; init; }
    private Func<Exception, CancellationToken, ValueTask<TResult>>? HandleException { get; init; }
    private Func<TResult, bool>? ShouldHandleResult { get; init; }
    private Func<TResult, CancellationToken, ValueTask<TResult>>? HandleResult { get; init; }

    private ResilienceFallback() { }

    /// <summary>Selects terminal exceptions that may use the supplied asynchronous fallback.</summary>
    /// <param name="shouldHandle">The explicit eligibility predicate. Caller cancellation is never eligible.</param>
    /// <param name="fallback">The application operation to run once for an eligible exception.</param>
    /// <returns>A fallback policy not applied unless explicitly passed to execution.</returns>
    public static ResilienceFallback<TResult> WhenException(
        Func<Exception, bool> shouldHandle, Func<Exception, CancellationToken, ValueTask<TResult>> fallback) {
        Preca.ThrowIfNull(shouldHandle);
        Preca.ThrowIfNull(fallback);
        return new ResilienceFallback<TResult> { ShouldHandleException = shouldHandle, HandleException = fallback };
    }

    /// <summary>Selects terminal results that may use the supplied asynchronous fallback.</summary>
    /// <param name="shouldHandle">The explicit eligibility predicate.</param>
    /// <param name="fallback">The application operation to run once for an eligible result.</param>
    /// <returns>A fallback policy not applied unless explicitly passed to execution.</returns>
    public static ResilienceFallback<TResult> WhenResult(
        Func<TResult, bool> shouldHandle, Func<TResult, CancellationToken, ValueTask<TResult>> fallback) {
        Preca.ThrowIfNull(shouldHandle);
        Preca.ThrowIfNull(fallback);
        return new ResilienceFallback<TResult> { ShouldHandleResult = shouldHandle, HandleResult = fallback };
    }

    internal Func<CancellationToken, ValueTask<TResult>>? Select(Exception exception) =>
        this.HandleException is { } handle && this.ShouldHandleException?.Invoke(exception) is true
            ? ct => handle(exception, ct)
            : null;

    internal Func<CancellationToken, ValueTask<TResult>>? Select(TResult result) =>
        this.HandleResult is { } handle && this.ShouldHandleResult?.Invoke(result) is true
            ? ct => handle(result, ct)
            : null;
}
