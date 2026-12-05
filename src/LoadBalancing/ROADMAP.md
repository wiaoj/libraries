# Wiaoj.LoadBalancing: roadmap and evidence gates

[#423](https://github.com/wiaoj/libraries/issues/423) tracks the Load Balancing work. This file summarizes decisions; it is not another backlog or a release announcement.

## Implemented on the current branch

- Local backend pools with generation-aware leases, capacity, administrative drain, passive cooldown, weighted/stateless and stateful policies, and opt-in request coalescing where the application defines equivalent work.
- Opt-in readiness and slow start; a readiness update does not undo administrative disable, drain, passive cooldown or an operation's circuit.
- Existing HTTP, readiness and RateLimiting adapters, keyed diagnostics/preview where the policy supports it, and a two-local-backend integration recipe. The separate Resilience pilot validates the shape of a bounded retry integration; retry decisions remain outside the selector.
- Local package consumption tests and unit/integration checks; moving to the regular repository layout does not publish packages or imply production readiness.

## What measurements established

[Serial readiness measurements](../../benchmarks/Wiaoj.Benchmarks.LoadBalancing.Readiness/README.md) use synthetic endpoints, fixed delays and cooperative cancellation. The polling interval is a wait between rounds, not a freshness promise: a long round or an early slow probe increases when other endpoints are observed. Code that ignores cancellation can stall the pool's monitor; no timeout claim covers that condition.

[Concurrency measurements](synchronization.md) are historically scoped. The whole-pool CAS experiment reduced lock dependencies but underperformed the locked baseline and allocated more in that harness. It is not the current design or a reason to promise throughput, latency, or cross-process capacity.

## First real-consumer pilot

Use two backend instances the application owns, retain fail-fast routing, and use a side-effect-free readiness endpoint. Agree on maximum acceptable observation age and recovery time before changing the monitor. Record probe work separately from request quota; exercise readiness loss/recovery, passive cooldown, drain, cancellation and shutdown. Keep readiness and operational circuit state separate. Measure p95/p99, admitted and completed work, and whether slow start helps rather than assuming it does.

If freshness is unacceptable and reducing probe duration or pool size cannot fix it, investigate **opt-in bounded probe concurrency** with a per-pool cap, generation-safe result publication, no detached work and explicit shutdown tests. Do not silently change the serial default.

## Future options, only with evidence

| Option | Trigger and owner |
| --- | --- |
| Retry budget or hedging | A real consumer needs extra attempts; Resilience/transport owns total deadline, retry safety and shared amplification budget. Each physical attempt takes a separate backend lease. Hedge only if a measured tail issue and spare capacity justify it. |
| Coalescing | Existing opt-in process-local behavior. The application owns equivalence; coalesce before retry policy, then acquire a lease per actual attempt. Do not treat it as a result cache or distributed lock. |
| Probe quota | Add a separate host/RateLimiting policy only if probe traffic needs a quota; it is not charged to request traffic or considered a circuit recovery signal. |
| Outlier ejection, adaptive capacity or bounded queue | Require a concrete overload trace; preserve a hard capacity cap, drain and cancellation. Avoid a default that ignores health or creates an unbounded wait. |
| Zone priority and deterministic subsets | Require a real multi-zone fleet or connection/probe cost data. Shared membership is not shared readiness, in-flight accounting or global quota. |
| Shadow traffic | Not a selector feature; use isolated edge/experiment tooling and explicit authorization if ever needed. |

Avoid extra public abstractions, package dependencies or selection algorithms until there is a consumer and a testable need.
