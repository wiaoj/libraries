# Serial readiness timing experiment

This opt-in executable runs the existing `EndpointReadinessMonitor<T>` with
synthetic integer endpoints. It opens no sockets, does not exercise HTTP or
DNS, and adds no dependency, package, product change, or CI performance gate.
It is separate from the adjacent throughput benchmark and is not run by the regular test suite.
Run from the repository root with the repository's pinned .NET SDK:

```sh
dotnet run --project benchmarks/Wiaoj.Benchmarks.LoadBalancing.Readiness -c Release
dotnet run --project benchmarks/Wiaoj.Benchmarks.LoadBalancing.Readiness -c Release -- --wall
dotnet run --project benchmarks/Wiaoj.Benchmarks.LoadBalancing.Readiness -c Release -- --details
```

The default mode advances a controlled monotonic clock at explicit probe
gates and asserts the exact expected durations. `--wall` replaces that clock
with the actual monotonic clock and runs the same gated probes with local
timer delays. There are no timing pass/fail thresholds in wall mode. It does
still check ordering, non-overlap, expected cooperative cancellation,
routing eligibility, and cleanup. Combine `--wall --details` to print each
endpoint's observed gaps and result age at the end of the final active round.

## What the fixture measures

- 8 or 64 endpoints, three completed rounds, 25 ms delay **after** each
  round, 80 ms per-probe timeout, normal probes taking 2 ms of simulated
  work. Slow profiles have one 40 ms probe; timeout profiles have one probe
  that waits for the monitor's cancellation. The outlier appears first or
  last. There is no random workload.
- Active round duration is the first start to the last probe completion;
  **it excludes the inter-round delay**. The observation gap is completion
  to completion for each endpoint. The largest recorded gap estimates the
  oldest result just before its next update, not time since last *success*.
  A timeout publishes an unready observation, not proof of service health.
- The middle endpoint fails in round one and recovers when the first
  round's post-round wait begins. Recovery latency is from that moment to
  its next successful probe completion. The fixture then checks actual
  selection eligibility after the monitor has published the result.
- The synthetic callbacks themselves honor cancellation. Each scenario has
  a real safety deadline; the harness cancels and awaits the monitor. A
  production callback that ignores cancellation can stall **every probe in
  that pool** and prevent timely shutdown. The monitor deliberately does
  not detach it, and these timings do not bound that failure mode.

## Results

Verified with .NET SDK 11.0.100 / runtime .NET 11.0.0 on Debian 13 x64,
9 logical CPUs visible to the process. Three virtual repetitions produced
identical output. All numbers below are milliseconds.

| Endpoints | Profile | Active round | Max observation gap | Middle first sample | Middle recovery |
|---:|---|---:|---:|---:|---:|
| 8 | Fast | 16 | 41 | 10 | 35 |
| 8 | Slow head / tail | 54 | 79 | 48 / 10 | 73 / 35 |
| 8 | Timeout head / tail | 94 | 119 | 88 / 10 | 113 / 35 |
| 64 | Fast | 128 | 153 | 66 | 91 |
| 64 | Slow head / tail | 166 | 191 | 104 / 66 | 129 / 91 |
| 64 | Timeout head / tail | 206 | 231 | 144 / 66 | 169 / 91 |

For example, the 64-endpoint timeout-head detail verified a 231 ms
completion gap for indexes 0, 32 and 63. At the end of the final active
round their respective result ages were 126, 62 and 0 ms. Head/tail
placement changes when individual endpoints observe recovery, but not the
serial round sum or steady-state observation gap in this controlled case.

One representative real-clock run (same synthetic inputs, not HTTP) showed:

| Endpoints | Profile | Active round range | Max observation gap | Middle recovery |
|---:|---|---:|---:|---:|
| 8 | Fast | 31.99–41.38 | 62.43 | 47.89 |
| 8 | Timeout head | 106.68–110.50 | 137.68 | 124.34 |
| 8 | Timeout tail | 107.29–108.37 | 137.96 | 48.65 |
| 64 | Fast | 256.07–260.39 | 289.81 | 158.73 |
| 64 | Slow head | 290.82–293.39 | 321.92 | 197.40 |
| 64 | Slow tail | 290.01–300.27 | 329.95 | 161.14 |
| 64 | Timeout head | 330.83–332.29 | 364.05 | 237.55 |
| 64 | Timeout tail | 331.05–340.77 | 370.03 | 160.95 |

Wall time includes the host timer granularity, gates, continuations and
runtime scheduling. It is not a production latency prediction, capacity
benchmark, or agreement that any consumer needs a particular threshold.

## Decision

Keep the serial default. It is easy to reason about and useful when pool
size and probe durations are small relative to the application's freshness
budget. Do not treat the configured interval as the maximum age: a large
pool or frequent timeouts can dominate the actual observation gap, and
early slow probes can delay first routing and recovery for later endpoints.

There is no measured consumer requirement in this experiment. Compare
real deployment observation ages with a specified freshness/recovery target
before opening implementation work. If a real target cannot be met with
smaller pools or cheaper probes, consider **opt-in bounded probe
concurrency** as a separate design, with per-pool concurrency limits,
generation-safe publication, no detached work, and explicit shutdown
ownership. Jitter and inter-process coordination remain separate topics.
