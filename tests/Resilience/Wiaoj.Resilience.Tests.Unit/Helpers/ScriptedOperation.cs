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

    // A storage outage is still a thrown outcome, but naming it keeps a replayable
    // circuit/retry script readable and lets the README list it as a supported case.
    public ScriptedOperation<T> ThenStorageError(Exception error) => this.ThenThrow(error);

    // A slow response that waits on the caller's clock, so a FakeTimeProvider controls it.
    public ScriptedOperation<T> ThenSlow(TimeSpan delay, TimeProvider timeProvider, T value) {
        this._steps.Enqueue(async token => {
            await Task.Delay(delay, timeProvider, token);
            return value;
        });
        return this;
    }

    // A completion that ignores the token: the caller can stop waiting before it arrives.
    public ScriptedOperation<T> ThenLateCompletion(Task<T> completion) {
        this._steps.Enqueue(_ => new ValueTask<T>(completion));
        return this;
    }

    public ScriptedOperation<T> ThenAwait(Func<CancellationToken, ValueTask<T>> step) {
        this._steps.Enqueue(step);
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
