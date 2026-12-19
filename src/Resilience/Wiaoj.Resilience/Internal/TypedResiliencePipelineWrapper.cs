namespace Wiaoj.Resilience.Internal;

internal sealed class TypedResiliencePipelineWrapper<TPolicy>(IResiliencePipelineFactory factory)
    : IResiliencePipeline<TPolicy>, IInspectableResiliencePipeline where TPolicy : notnull {
    private readonly IResiliencePipeline _inner = factory.Create<TPolicy>();

    bool IInspectableResiliencePipeline.TryDescribeSteps(out IReadOnlyList<ResiliencePipelineStepDescription> steps) =>
        this._inner.TryDescribeSteps(out steps);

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