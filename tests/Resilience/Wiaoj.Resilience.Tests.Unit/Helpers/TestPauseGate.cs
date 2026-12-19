namespace Wiaoj.Resilience.Tests.Unit.Helpers;

// Coordinates an explicitly paused operation without scheduling workers or advancing
// application time. Tests still own and must drain the operation after releasing the gate.
internal sealed class TestPauseGate(TimeSpan safetyTimeout) {
    internal const string CleanupFailureDataKey = nameof(TestPauseGate) + ".CleanupFailure";
    private readonly TaskCompletionSource _paused = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _resume = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task WaitUntilPausedAsync(CancellationToken cancellationToken) =>
        this._paused.Task.WaitAsync(safetyTimeout, cancellationToken);

    public Task PauseAsync(CancellationToken cancellationToken) {
        if(!this._paused.TrySetResult()) {
            throw new InvalidOperationException("A test pause gate may be entered only once.");
        }

        return this._resume.Task.WaitAsync(cancellationToken);
    }

    public async Task ResumeAndDrainAsync(Task operation, Exception? originalFailure) {
        this._resume.TrySetResult();
        try {
            // Cleanup gets a fresh watchdog, independent of the test/caller token.
            await operation.WaitAsync(safetyTimeout);
        } catch(Exception cleanupFailure) when(originalFailure is not null) {
            originalFailure.Data[CleanupFailureDataKey] = cleanupFailure;
        }
    }
}
