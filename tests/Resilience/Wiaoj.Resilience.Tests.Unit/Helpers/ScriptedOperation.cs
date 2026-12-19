namespace Wiaoj.Resilience.Tests.Unit.Helpers;

// A replayable, ordered outcome script for one operation delegate. It schedules no
// workers and advances no time; a step may pause on a TestPauseGate or await a token.
internal sealed class ScriptedOperation<T> {
    private readonly Queue<Func<CancellationToken, ValueTask<T>>> _steps = new();
    private int _invocations;

    public int Invocations => Volatile.Read(ref this._invocations);
    public int Remaining => this._steps.Count;

    public ScriptedOperation<T> Then(T value) {
        this._steps.Enqueue(_ => ValueTask.FromResult(value));
        return this;
    }

    public ScriptedOperation<T> ThenThrow(Exception error) {
        this._steps.Enqueue(_ => ValueTask.FromException<T>(error));
        return this;
    }

    public ScriptedOperation<T> ThenPause(TestPauseGate gate, T value) {
        this._steps.Enqueue(async token => {
            await gate.PauseAsync(token);
            return value;
        });
        return this;
    }

    public ScriptedOperation<T> ThenWaitForCancellation() {
        this._steps.Enqueue(async token => {
            await Task.Delay(System.Threading.Timeout.Infinite, token);
            return default!;
        });
        return this;
    }

    public ValueTask<T> InvokeAsync(CancellationToken cancellationToken = default) {
        Interlocked.Increment(ref this._invocations);
        if(!this._steps.TryDequeue(out Func<CancellationToken, ValueTask<T>>? step))
            throw new InvalidOperationException("The scripted operation has no remaining step.");
        return step(cancellationToken);
    }
}
