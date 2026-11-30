namespace Wiaoj.Resilience.Internal;

internal sealed class TypedRetryStrategyWrapper<TPolicy>(IRetryStrategyFactory factory) : IRetryStrategy<TPolicy> where TPolicy : notnull {
    private readonly IRetryStrategy _inner = factory.Create<TPolicy>();

    public ValueTask<TResult> ExecuteAsync<TResult>(
        string key,
        Func<CancellationToken, ValueTask<TResult>> operation,
        CancellationToken cancellationToken = default) {
        return this._inner.ExecuteAsync(key, operation, cancellationToken);
    }

    public ValueTask<TResult> ExecuteAsync<TState, TResult>(
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask<TResult>> operation,
        CancellationToken cancellationToken = default) {
        return this._inner.ExecuteAsync(key, state, operation, cancellationToken);
    }

    public ValueTask<TResult> ExecuteAsync<TResult>(
        string key,
        Func<CancellationToken, ValueTask<TResult>> operation,
        Func<TResult, bool> shouldRetryResult,
        CancellationToken cancellationToken = default) {
        return this._inner.ExecuteAsync(key, operation, shouldRetryResult, cancellationToken);
    }

    public ValueTask<TResult> ExecuteAsync<TState, TResult>(
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask<TResult>> operation,
        Func<TResult, bool> shouldRetryResult,
        CancellationToken cancellationToken = default) {
        return this._inner.ExecuteAsync(key, state, operation, shouldRetryResult, cancellationToken);
    }

    public ValueTask ExecuteAsync(
        string key,
        Func<CancellationToken, ValueTask> operation,
        CancellationToken cancellationToken = default) {
        return this._inner.ExecuteAsync(key, operation, cancellationToken);
    }

    public ValueTask ExecuteAsync<TState>(
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask> operation,
        CancellationToken cancellationToken = default) {
        return this._inner.ExecuteAsync(key, state, operation, cancellationToken);
    }
}