namespace Wiaoj.Resilience.Internal;

internal sealed class CompositeResiliencePipeline : IResiliencePipeline, IInspectableResiliencePipeline {
    private readonly IResiliencePipelineStep[] _steps;

    public CompositeResiliencePipeline(IResiliencePipelineStep[] steps) {
        Preca.ThrowIfNull(steps);
        this._steps = steps;
    }

    bool IInspectableResiliencePipeline.TryDescribeSteps(out IReadOnlyList<ResiliencePipelineStepDescription> steps) {
        if(this._steps.Length == 0) {
            steps = [];
            return true;
        }

        ResiliencePipelineStepDescription[] descriptions = new ResiliencePipelineStepDescription[this._steps.Length];
        for(int i = 0; i < descriptions.Length; i++) {
            descriptions[i] = this._steps[i].Description;
        }

        steps = Array.AsReadOnly(descriptions);
        return true;
    }

    public ValueTask<TResult> ExecuteAsync<TResult>(
        string key,
        Func<CancellationToken, ValueTask<TResult>> operation,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNullOrWhiteSpace(key);
        Preca.ThrowIfNull(operation);

        return this.ExecuteAsync(
            key,
            operation,
            DirectInvoker<TResult>.Invoke,
            cancellationToken);
    }

    public ValueTask<TResult> ExecuteAsync<TState, TResult>(
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask<TResult>> operation,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNullOrWhiteSpace(key);
        Preca.ThrowIfNull(operation);
        cancellationToken.ThrowIfCancellationRequested();

        if(this._steps.Length == 0) {
            return operation(state, cancellationToken);
        }

        if(this._steps.Length == 1) {
            return this._steps[0].ExecuteAsync(key, state, operation, cancellationToken);
        }

        PipelineFrame<TState, TResult> frame = new(this._steps, 1, key, state, operation);
        return this._steps[0].ExecuteAsync(key, frame, PipelineInvoker<TState, TResult>.Invoke, cancellationToken);
    }

    public ValueTask ExecuteAsync(
        string key,
        Func<CancellationToken, ValueTask> operation,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNullOrWhiteSpace(key);
        Preca.ThrowIfNull(operation);

        return this.ExecuteAsync(
            key,
            operation,
            DirectVoidInvoker.Invoke,
            cancellationToken);
    }

    public ValueTask ExecuteAsync<TState>(
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask> operation,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNullOrWhiteSpace(key);
        Preca.ThrowIfNull(operation);
        cancellationToken.ThrowIfCancellationRequested();

        if(this._steps.Length == 0) {
            return operation(state, cancellationToken);
        }

        if(this._steps.Length == 1) {
            return this._steps[0].ExecuteAsync(key, state, operation, cancellationToken);
        }

        PipelineVoidFrame<TState> frame = new(this._steps, 1, key, state, operation);
        return this._steps[0].ExecuteAsync(key, frame, PipelineVoidInvoker<TState>.Invoke, cancellationToken);
    }

    private static class DirectInvoker<TResult> {
        public static readonly Func<Func<CancellationToken, ValueTask<TResult>>, CancellationToken, ValueTask<TResult>> Invoke =
            static (op, ct) => op(ct);
    }

    private static class DirectVoidInvoker {
        public static readonly Func<Func<CancellationToken, ValueTask>, CancellationToken, ValueTask> Invoke =
            static (op, ct) => op(ct);
    }

    private readonly struct PipelineFrame<TState, TResult>(
        IResiliencePipelineStep[] steps,
        int nextIndex,
        string key,
        TState userState,
        Func<TState, CancellationToken, ValueTask<TResult>> userOperation) {
        public readonly IResiliencePipelineStep[] Steps = steps;
        public readonly int NextIndex = nextIndex;
        public readonly string Key = key;
        public readonly TState UserState = userState;
        public readonly Func<TState, CancellationToken, ValueTask<TResult>> UserOperation = userOperation;
    }

    private static class PipelineInvoker<TState, TResult> {
        public static readonly Func<PipelineFrame<TState, TResult>, CancellationToken, ValueTask<TResult>> Invoke = InvokeCore;

        private static ValueTask<TResult> InvokeCore(PipelineFrame<TState, TResult> frame, CancellationToken ct) {
            if(frame.NextIndex >= frame.Steps.Length) {
                return frame.UserOperation(frame.UserState, ct);
            }

            if(frame.NextIndex == frame.Steps.Length - 1) {
                return frame.Steps[frame.NextIndex].ExecuteAsync(frame.Key, frame.UserState, frame.UserOperation, ct);
            }

            PipelineFrame<TState, TResult> nextFrame = new(
                frame.Steps,
                frame.NextIndex + 1,
                frame.Key,
                frame.UserState,
                frame.UserOperation);

            return frame.Steps[frame.NextIndex].ExecuteAsync(frame.Key, nextFrame, Invoke, ct);
        }
    }

    private readonly struct PipelineVoidFrame<TState>(
        IResiliencePipelineStep[] steps,
        int nextIndex,
        string key,
        TState userState,
        Func<TState, CancellationToken, ValueTask> userOperation) {
        public readonly IResiliencePipelineStep[] Steps = steps;
        public readonly int NextIndex = nextIndex;
        public readonly string Key = key;
        public readonly TState UserState = userState;
        public readonly Func<TState, CancellationToken, ValueTask> UserOperation = userOperation;
    }

    private static class PipelineVoidInvoker<TState> {
        public static readonly Func<PipelineVoidFrame<TState>, CancellationToken, ValueTask> Invoke = InvokeCore;

        private static ValueTask InvokeCore(PipelineVoidFrame<TState> frame, CancellationToken ct) {
            if(frame.NextIndex >= frame.Steps.Length) {
                return frame.UserOperation(frame.UserState, ct);
            }

            if(frame.NextIndex == frame.Steps.Length - 1) {
                return frame.Steps[frame.NextIndex].ExecuteAsync(frame.Key, frame.UserState, frame.UserOperation, ct);
            }

            PipelineVoidFrame<TState> nextFrame = new(
                frame.Steps,
                frame.NextIndex + 1,
                frame.Key,
                frame.UserState,
                frame.UserOperation);

            return frame.Steps[frame.NextIndex].ExecuteAsync(frame.Key, nextFrame, Invoke, ct);
        }
    }
}