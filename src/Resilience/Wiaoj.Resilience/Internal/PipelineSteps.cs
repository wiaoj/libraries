namespace Wiaoj.Resilience.Internal;

internal sealed class TimeoutPipelineStep(ITimeoutStrategy strategy) : IResiliencePipelineStep {
    public ValueTask<TResult> ExecuteAsync<TState, TResult>(
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask<TResult>> next,
        CancellationToken cancellationToken) {
        return strategy.ExecuteAsync(key, state, next, cancellationToken);
    }

    public ValueTask ExecuteAsync<TState>(
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask> next,
        CancellationToken cancellationToken) {
        return strategy.ExecuteAsync(key, state, next, cancellationToken);
    }
}

internal sealed class RetryPipelineStep(IRetryStrategy strategy) : IResiliencePipelineStep {
    public ValueTask<TResult> ExecuteAsync<TState, TResult>(
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask<TResult>> next,
        CancellationToken cancellationToken) {
        return strategy.ExecuteAsync(key, state, next, cancellationToken);
    }

    public ValueTask ExecuteAsync<TState>(
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask> next,
        CancellationToken cancellationToken) {
        return strategy.ExecuteAsync(key, state, next, cancellationToken);
    }
}

internal sealed class CircuitBreakerPipelineStep(ICircuitBreaker circuitBreaker) : IResiliencePipelineStep {
    public ValueTask<TResult> ExecuteAsync<TState, TResult>(
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask<TResult>> next,
        CancellationToken cancellationToken) {
        return circuitBreaker.ExecuteAsync(key, state, next, cancellationToken);
    }

    public ValueTask ExecuteAsync<TState>(
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask> next,
        CancellationToken cancellationToken) {
        return circuitBreaker.ExecuteAsync(key, state, next, cancellationToken);
    }
}
