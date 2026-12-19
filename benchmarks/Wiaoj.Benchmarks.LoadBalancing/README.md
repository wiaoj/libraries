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

For a historical comparison, also run the pre-existing
`SingleWorkerLeaseBenchmarks` at the revision before #666 and at the
candidate revision, using the same SDK, CPU, configuration and parameters.
This check compares the original unconfigured scenario across revisions;
`SynchronousCapacityPathBenchmarks` compares modes on one revision.
Do not turn elapsed time into a CI threshold.
