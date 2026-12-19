# Deterministic pauses in Resilience tests

Use the assembly-local `TestPauseGate` when a fixture needs to stop at an
observable boundary, let the test act, and then resume once. The operation calls
`PauseAsync`; the test calls `WaitUntilPausedAsync` before any clock/state
change. Call `ResumeAndDrainAsync` in `finally` with the actual operation or
producer cleanup task. The producer pauses until the test resumes it (or its
own cancellation), never until the observer's wall-clock timeout. Observation
and cleanup have independent watchdogs. Cleanup propagates its own failure
unless the test already failed, in which case it annotates the original error.
Only the test advances its own `FakeTimeProvider`.

The composite circuit fixture pauses the later tier while the old reservation
is displaced; the HTTP deadline fixture pauses delivery after recording a
write and observes both caller departure and subsequent response disposal.
The gate does not create a worker, advance business time or own the result.

Continue to use real HTTP for physical transport behavior, Redis Testcontainers
for provider atomicity/outage semantics, and independent child processes for
cross-process ownership. This fixture does not simulate those guarantees.

## Ordered fault scripts

`ScriptedOperation<T>` replays an explicit, ordered list of outcomes for one
operation delegate: a value, a thrown exception, a pause on a `TestPauseGate`, or a
wait that only ends by cancellation. It records how many times it was invoked and how
many steps remain, and it throws rather than hanging when the script is exhausted.
It schedules no workers and advances no time, so the test still owns the gate, the
token and the clock.
