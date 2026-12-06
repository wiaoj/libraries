# Load Balancing chaos helpers

This non-packable project is for test projects only. It is not referenced by a production package, not part of the release train, and does not create listeners or inject faults into other processes.

## Advance a readiness round by hand

Reference `Wiaoj.LoadBalancing.Testing.Chaos.csproj` from a test project. Use one clock per readiness monitor and pass the same interval to both; the probe timeout must be different so it remains a real time limit.

```csharp
using Wiaoj.LoadBalancing.Testing.Chaos;

TimeSpan interval = TimeSpan.FromMinutes(1);
var clock = new ReadinessRoundClock(interval);
// Supply clock to EndpointPoolOptions.TimeProvider and start the readiness monitor.
// Use the test's bounded cancellation token for all waits.
var current = await clock.WaitForRoundAsync(cancellationToken);
// Change only the state of a test-owned probe or fixture.
current.Advance();
var afterNextProbe = await clock.WaitForRoundAsync(cancellationToken);
// The monitor has completed and published its next round.
```

The clock intercepts the configured one-shot round delay, advances its virtual time once when released, and leaves other timers and safety deadlines real. It does not change the machine clock.

See the [runnable readiness traffic scenario](../../../tests/LoadBalancing/Wiaoj.LoadBalancing.Tests.Chaos/README.md#readiness-downup-under-a-fixed-request-schedule) for an executable example including assertions, cleanup, and the exact `dotnet test` invocation.
