# Deterministic pauses in Resilience tests

Use the assembly-local `TestPauseGate` when a fixture needs to stop at an
observable boundary, let the test act, and then resume once. The operation calls
`PauseAsync`; the test calls `WaitUntilPausedAsync` before any clock/state
change. Resume in `finally` and await the actual operation or producer cleanup.
The real-time timeout is a safety deadline, never evidence that the expected
state was reached. Only the test advances its own `FakeTimeProvider`.

The composite circuit fixture pauses the later tier while the old reservation
is displaced; the HTTP deadline fixture pauses delivery after recording a
write and observes both caller departure and subsequent response disposal.
The gate does not create a worker, advance business time or own the result.

Continue to use real HTTP for physical transport behavior, Redis Testcontainers
for provider atomicity/outage semantics, and independent child processes for
cross-process ownership. This fixture does not simulate those guarantees.
