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
operation delegate: a value, a thrown exception (`ThenThrow`, or the named
`ThenStorageError` for a store outage), a pause on a `TestPauseGate`, a slow response
(`ThenSlow`, which waits on a supplied `TimeProvider`), a late completion that ignores
the caller's token (`ThenLateCompletion`), a wait that only ends by cancellation
(`ThenWaitForCancellation`), or a custom `ThenAwait` step. It records how many times
it was invoked and how many steps remain, and it throws rather than hanging when the
script is exhausted. It schedules no workers and advances no time, so the test still
owns the gate, the token and the clock.

Probe contention is a `ThenPause` step behind a tier: the first probe enters the gate,
the test observes it, and a second admission is attempted while the first is held.
Late completion is a step over a task the test completes after cancellation; the
script's invocation returns that task without observing the token.

## Leak assertions

`LeakAssertions` checks the three things a paused or cancelled operation commonly
leaves behind. `TrackingTimeProvider` forwards to the real clock while remembering
every timer created through it, so `AssertNoPendingTimers` fails while a backoff or
deadline timer is alive and passes after cleanup disposes it. `AssertCompleted` checks
tracked background tasks, and `DisposalProbe` makes disposal of a test-owned resource
observable for `AssertDisposed`. A cleanup failure observed while an earlier failure is
already in flight is attached to that failure's `Data` instead of replacing it.

These assertions only see what the test routes through them: a detached task nobody
holds, a timer created from another `TimeProvider`, or a resource disposed by a
finalizer is out of reach. They prove the fixture's own cleanup, not provider-level
resource accounting.

## What still needs a real provider

| Scenario | Why the helpers are not enough |
| --- | --- |
| Physical HTTP transport, redirects, connection reuse | Requires a loopback origin (`HedgingLoopbackTests`, the HTTP handler suite). |
| Redis atomicity, outage, reconnect, cross-process circuit/budget state | Requires a disposable Redis instance and independent child processes (`Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration`). |
| Process ownership and shutdown | Requires separately started .NET processes; an in-process fake cannot prove it. |

The helpers stay in this test project; they are not a published package.
