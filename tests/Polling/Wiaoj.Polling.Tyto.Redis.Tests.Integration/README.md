# Distributed Polling/Tyto acceptance

The existing all-tests solution runs both scenarios with the normal Linux Redis/Testcontainers suites, three repetitions each. The existing Windows pattern excludes all `*.Redis.Tests.Integration.csproj` suites where the hosted runner cannot start these containers. There is no extra workflow/job or a runtime skip.

[The sibling worker fixture](../Wiaoj.Polling.Tyto.Redis.Worker) is a non-packable executable, not a test suite. The integration project builds and copies it to its own output directory; do not add it to the test filter or run it directly.

A disposable Redis 7 Testcontainer and two independent .NET worker processes are created per repetition. Each worker uses the real hosted PollRunner and production Tyto elector/provider. Only the old worker's loopback connection is disrupted. Assertions cover initial exclusive ownership, separately graceful release before first possible expiry, old-worker loss notification and active tick cancellation, real successor work, stale original-handle disposal, continued contention, and no further old-worker work during the scenario. The supervisor uses Python 3.11+ standard library only. IPC signals order the checks; deadlines only fail a stuck run.

No production Redis endpoint or state can be injected. Results do not establish fencing of in-flight side effects, cross-host guarantees or production Redis failover. Safe stale disposal may be a no-op; this test does not assert it emits a Redis command.
