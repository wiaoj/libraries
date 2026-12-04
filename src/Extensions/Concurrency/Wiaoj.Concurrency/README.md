# Wiaoj.Concurrency

In-process synchronization helpers for asynchronous .NET code. Use AsyncLock for
mutual exclusion, AsyncAutoResetEvent or AsyncBarrier to coordinate tasks, and
RefCountedAsyncKeyedLock when unrelated keys should proceed independently.

With AsyncLock, dispose the scope returned by LockAsync to release it. These
primitives coordinate tasks in one process; they are not distributed locks.

`AsyncAutoResetEvent.Set()` releases the first live queued waiter, or keeps one
signal for the next waiter if nobody remains. An already-cancelled wait does not
consume a stored signal; an enqueued wait is removed when cancellation wins.
Repeated calls to `Set()` with no waiters do not accumulate signal credits.
