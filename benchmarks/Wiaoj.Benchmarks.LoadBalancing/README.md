# Synchronous capacity-path comparison (#602/#603)

Run the existing BenchmarkDotNet harness on the pinned SDK in Release mode:

```sh
dotnet run --project benchmarks/Wiaoj.Benchmarks.LoadBalancing -c Release -p:GeneratePackageOnBuild=false -- --filter '*SynchronousCapacityPathBenchmarks*' --job Short
```

Each case uses 8 weighted endpoints, one worker, RoundRobin and 256 successful
acquire/dispose operations per invocation. The unconfigured case is the
same-revision baseline. Capacity accounting is local to the application process; the comparison does not require benchmark jobs to share a process. The two comparison cases set an endpoint default, or
that default plus a pool ceiling. Every lease settles before the next
acquisition; this is not a saturation or contention stress test. No HTTP
client, readiness probe or external capacity provider participates.

Read allocated bytes and monitor contentions per operation alongside the runtime
and machine printed by BenchmarkDotNet. Single-worker zero monitor contentions
would not imply lock-free selection or measure how many locks were acquired.
The runtime integration test separately checks that a synchronous lease for
an ordinary key does not call a provider exercised by the protected key.

## Recorded short-run measurement

Environment: Windows 11, AMD Ryzen 5 7500F 3.70 GHz, .NET SDK 11.0.100 with host
.NET 11.0.0, Release, BenchmarkDotNet 0.15.8, `--job Short` (3 warmup and 3
measurement iterations, in-process toolchain), recorded 2026-12-21.

| Method | Mean | Ratio | Allocated | Alloc Ratio |
| --- | ---: | ---: | ---: | ---: |
| Unconfigured | 160.1 ns | 1.00 | 112 B | 1.00 |
| EndpointOnly | 159.5 ns | 1.00 | 112 B | 1.00 |
| EndpointAndPool | 162.6 ns | 1.02 | 112 B | 1.00 |

The unconfigured and capacity-configured paths allocate the same 112 B per
operation in this short run, and neither mode performs a network call because no
HTTP client or capacity provider participates. These are indicative short-run
numbers, not a CI threshold.

`[ThreadingDiagnoser]` is declared on the class, but BenchmarkDotNet 0.15.8
rejects it on .NET 11 under the in-process toolchain (`ThreadingDiagnoser
supports only .NET Core 3.0+`). This run therefore records allocations only; no
lock-contention measurement is available until the diagnoser supports the host
runtime. The attribute stays in place for runs that can collect it.

For a historical comparison, also run the pre-existing
`SingleWorkerLeaseBenchmarks` at the revision before #666 and at the
candidate revision, using the same SDK, CPU, configuration and parameters.
This check compares the original unconfigured scenario across revisions;
`SynchronousCapacityPathBenchmarks` compares modes on one revision.
Do not turn elapsed time into a CI threshold.

## Instrumentation overhead (#611)

`InstrumentationOverheadBenchmarks` compares an unsubscribed meter with a
`MeterListener` enabled for `Wiaoj.LoadBalancing`. The listener drains the
existing counters; it does not add a new instrument or an identifier tag.

```sh
dotnet run --project benchmarks/Wiaoj.Benchmarks.LoadBalancing -c Release -p:GeneratePackageOnBuild=false -- --filter '*InstrumentationOverheadBenchmarks*' --job Short
```

Recorded 2026-12-21 on the same machine and SDK as the capacity run
(`--job Short`, 3 warmup and 3 measurement iterations, in-process toolchain):

| Listen | Mean | Allocated |
| --- | ---: | ---: |
| False (instrumentation disabled) | 164.6 ns | 112 B |
| True (listener enabled) | 217.3 ns | 136 B |

With no listener, the meter path stays at the unconfigured baseline. Enabling
a listener added about 53 ns and 24 B per acquire/dispose operation in this
short run. These are indicative numbers, not a CI threshold; the allocation
column includes the workload's own 112 B.

