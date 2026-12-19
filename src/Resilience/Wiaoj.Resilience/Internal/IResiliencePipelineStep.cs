namespace Wiaoj.Resilience.Internal;

internal interface IResiliencePipelineStep {
    ResiliencePipelineStepDescription Description { get; }

    ValueTask<TResult> ExecuteAsync<TResult>(
        string key,
        Func<CancellationToken, ValueTask<TResult>> next,
        CancellationToken cancellationToken) =>
        this.ExecuteAsync(key, next, static (operation, ct) => operation(ct), cancellationToken);

    ValueTask ExecuteAsync(
        string key,
        Func<CancellationToken, ValueTask> next,
        CancellationToken cancellationToken) =>
        this.ExecuteAsync(key, next, static (operation, ct) => operation(ct), cancellationToken);

    ValueTask<TResult> ExecuteAsync<TState, TResult>(
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask<TResult>> next,
        CancellationToken cancellationToken);

    ValueTask ExecuteAsync<TState>(
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask> next,
        CancellationToken cancellationToken);
}
