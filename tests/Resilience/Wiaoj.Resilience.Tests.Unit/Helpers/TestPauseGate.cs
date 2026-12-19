namespace Wiaoj.Resilience.Tests.Unit.Helpers;

// Coordinates an explicitly paused operation without scheduling workers or advancing
// application time. Tests still own and must await the operation after calling Resume.
internal sealed class TestPauseGate(TimeSpan safetyTimeout) {
    private readonly TaskCompletionSource _paused = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _resume = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task WaitUntilPausedAsync(CancellationToken cancellationToken) =>
        this._paused.Task.WaitAsync(safetyTimeout, cancellationToken);

    public Task PauseAsync(CancellationToken cancellationToken) {
        if(!this._paused.TrySetResult()) {
            throw new InvalidOperationException("A test pause gate may be entered only once.");
        }

        return this._resume.Task.WaitAsync(safetyTimeout, cancellationToken);
    }

    public void Resume() => this._resume.TrySetResult();
}
