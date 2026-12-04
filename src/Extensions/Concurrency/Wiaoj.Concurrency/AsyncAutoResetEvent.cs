namespace Wiaoj.Concurrency;

/// <summary>
/// Provides an asynchronous auto-reset event, releasing a single waiting task upon being set.
/// </summary>
/// <remarks>
/// This class is a thread-safe, asynchronous equivalent of <see cref="System.Threading.AutoResetEvent"/>.
/// When it is set, only one waiting task is released, and the event automatically resets to a non-signaled state.
/// </remarks>
public class AsyncAutoResetEvent {
    private readonly LinkedList<Waiter> _waiters = new();

    // A flag indicating whether the event is currently in a set (signaled) state.
    private bool _isSet;

    internal int PendingWaiterCount {
        get {
            lock(this._waiters) {
                return this._waiters.Count;
            }
        }
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="AsyncAutoResetEvent"/> class.
    /// </summary>
    /// <param name="initialState">
    /// If true, the event is initially in a set state; otherwise, it is in an unset state.
    /// </param>
    public AsyncAutoResetEvent(bool initialState = false) {
        this._isSet = initialState;
    }

    /// <summary>
    /// Asynchronously waits for the event to be set.
    /// </summary>
    /// <param name="cancellationToken">Cancels this wait without consuming the signal if cancellation wins.</param>
    /// <returns>A task that completes when the event is set.</returns>
    public Task WaitAsync(CancellationToken cancellationToken = default) {
        lock(this._waiters) {
            if(cancellationToken.IsCancellationRequested) {
                return Task.FromCanceled(cancellationToken);
            }

            if(this._isSet) {
                this._isSet = false;
                return Task.CompletedTask;
            }

            Waiter waiter = new(this);
            this._waiters.AddLast(waiter.Node);
            if(cancellationToken.CanBeCanceled) {
                // The callback can run synchronously during registration. In that case
                // the lock is reentrant and the linked node has already been published.
                waiter.Registration = cancellationToken.UnsafeRegister(static (state, token) => {
                    Waiter cancelled = (Waiter)state!;
                    cancelled.Owner.Cancel(cancelled, token);
                }, waiter);
            }

            return waiter.Completion.Task;
        }
    }

    /// <summary>
    /// Sets the state of the event to signaled, allowing one waiting task to proceed.
    /// </summary>
    /// <remarks>
    /// If any tasks are waiting, the first one in the queue is released, and the event remains non-signaled.
    /// If no tasks are waiting, the event becomes signaled and will release the next task that waits.
    /// </remarks>
    public void Set() {
        Waiter waiter;
        lock(this._waiters) {
            if(this._waiters.First is not { } first) {
                this._isSet = true;
                return;
            }

            waiter = first.Value;
            this._waiters.RemoveFirst();
            waiter.Completion.SetResult(true);
        }

        // Cancellation and Set arbitrate under the same lock. Never wait for
        // a concurrent cancellation callback while holding that lock.
        waiter.Registration.Unregister();
    }

    private void Cancel(Waiter waiter, CancellationToken cancellationToken) {
        lock(this._waiters) {
            if(waiter.Node.List is null) {
                return;
            }

            this._waiters.Remove(waiter.Node);
            waiter.Completion.SetCanceled(cancellationToken);
        }
    }

    private sealed class Waiter {
        public Waiter(AsyncAutoResetEvent owner) {
            this.Owner = owner;
            this.Node = new(this);
        }

        public AsyncAutoResetEvent Owner { get; }
        public LinkedListNode<Waiter> Node { get; }
        public TaskCompletionSource<bool> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationTokenRegistration Registration { get; set; }
    }
}
