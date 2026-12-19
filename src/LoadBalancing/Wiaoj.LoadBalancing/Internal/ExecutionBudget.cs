namespace Wiaoj.LoadBalancing.Internal;

// The caller's stop signal is independent of user cancellation callbacks. A slow callback
// can delay disposal of the token source, but cannot hold the waiter or the lease owner.
internal sealed class ExecutionBudget {
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _work = new();
    private readonly CancellationTokenSource _deadline;
    private readonly CancellationToken _caller;
    private readonly CancellationTokenRegistration _deadlineRegistration;
    private readonly CancellationTokenRegistration _callerRegistration;
    private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task? _cancellationCallbacks;

    public ExecutionBudget(TimeSpan timeout, TimeProvider clock, CancellationToken caller) {
        _caller = caller;
        _deadline = new(timeout, clock);
        _deadlineRegistration = _deadline.Token.UnsafeRegister(static state => ((ExecutionBudget)state!).Stop(), this);
        _callerRegistration = caller.UnsafeRegister(static state => ((ExecutionBudget)state!).Stop(), this);
    }

    public CancellationToken WorkToken => _work.Token;
    public Task Stopped => _stopped.Task;
    public bool IsStopped => _caller.IsCancellationRequested || _deadline.IsCancellationRequested;

    public void ThrowIfStopped() {
        _caller.ThrowIfCancellationRequested();
        if(_deadline.IsCancellationRequested)
            throw new OperationCanceledException(WorkToken);
    }

    private void Stop() {
        using(_gate.EnterScope())
            _cancellationCallbacks ??= _work.CancelAsync();
        _stopped.TrySetResult();
    }

    // Called exactly once, only after the owner has settled. The caller does not await
    // provider or user cancellation hooks; their asynchronous failures are observed here.
    public async Task FinishAsync() {
        try {
            await _callerRegistration.DisposeAsync().ConfigureAwait(false);
            await _deadlineRegistration.DisposeAsync().ConfigureAwait(false);
            _deadline.Dispose();
            Task? callbacks;
            using(_gate.EnterScope())
                callbacks = _cancellationCallbacks;
            if(callbacks is not null)
                await callbacks.ConfigureAwait(false);
        } catch(Exception) {
            LoadBalancingInstrumentation.ExecutionFault(ExecutionFaultPhase.CancellationCallbacks);
        } finally {
            _work.Dispose();
        }
    }
}
