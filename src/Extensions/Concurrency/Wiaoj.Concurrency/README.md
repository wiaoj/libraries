# Wiaoj.Concurrency

In-process synchronization helpers for asynchronous .NET code. Use AsyncLock for
mutual exclusion, AsyncAutoResetEvent or AsyncBarrier to coordinate tasks, and
RefCountedAsyncKeyedLock when unrelated keys should proceed independently.

With AsyncLock, dispose the scope returned by LockAsync to release it. These
primitives coordinate tasks in one process; they are not distributed locks.
