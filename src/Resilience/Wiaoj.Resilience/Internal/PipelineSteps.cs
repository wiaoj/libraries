namespace Wiaoj.Resilience.Internal;

internal sealed class TimeoutPipelineStep(ITimeoutStrategy strategy, ResiliencePipelineStepBinding binding) : IResiliencePipelineStep {
    public ResiliencePipelineStepDescription Description => new(ResiliencePipelineStepKind.Timeout, binding);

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

internal sealed class RetryPipelineStep(IRetryStrategy strategy, ResiliencePipelineStepBinding binding = ResiliencePipelineStepBinding.Instance) : IResiliencePipelineStep {
    public ResiliencePipelineStepDescription Description => new(ResiliencePipelineStepKind.Retry, binding);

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

internal sealed class CircuitBreakerPipelineStep(ICircuitBreaker circuitBreaker, ResiliencePipelineStepBinding binding) : IResiliencePipelineStep {
    public ResiliencePipelineStepDescription Description => new(ResiliencePipelineStepKind.CircuitBreaker, binding);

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
