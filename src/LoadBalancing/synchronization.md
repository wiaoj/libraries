# Synchronization design

The benchmark tables below describe the stated historical runs, not measurements of the repository relocation or a regular CI performance gate.

## Active implementation: measured locked baseline

The current source uses the bugfixed, lock-based pool. One short pool gate orders configuration and admission: candidate filtering, policy ranking, reservation, replacement, capacity changes and the start of a drain. Policy callbacks run inside that gate and must be quick, nonblocking and nonreentrant. A same-ID, equal-value refresh reuses its registration accounting. A different backend gets an independent counter and does not inherit old leases or drain waiters.

Lease disposal claims release exactly once with `Interlocked.Exchange`. Only telemetry-enabled leases allocate a separate gate to order an observation against disposal; leases without telemetry do not. Registration accounting coordinates a drain waiter with the final decrement. Cancellation cancels only the wait. Smooth weighted round robin uses the measured synchronized schedule. Power of two choices still uses `Random.Shared` directly; the injectable API and its compatibility monitor were not restored.

If a local pool ceiling is configured, a small aggregate capacity gate also
serializes publication of the pair of counters. The outer pool gate orders all
acquisitions; between eligibility checks and charge, no competing acquisition
can increase either count and releases can only decrease them. Release takes
the capacity gate and then the endpoint accounting gate, never the outer pool
gate; drain takes the outer pool gate and then the endpoint accounting gate
without acquiring the capacity gate. No callbacks or inline drain continuations
run under the capacity gate. If no ceiling is configured, no aggregate gate is created.

Protected async pools reserve a provisional local lease and capture an
admission ticket under their existing selection gate. The provider is awaited
outside all pool locks. A grant revalidates the same endpoint registration,
administrative generation and signal generation before the all-or-none ownership
handoff to the caller. Monitors and drain are not blocked by a provider wait.
They can revoke a provisional selection, while already transferred leases still
follow the ordinary drain contract.

Admission rechecks passive cooldown and captures the observation generation together before reserving the selected endpoint. An older lease can record a health change while ranking runs; the final check prevents that change from admitting a stale-generation request. Cooldown, capacity, routing, HTTP streaming and ownership behavior otherwise stay as documented. The CAS experiment's source and benchmark evidence were archived locally before this restore.

The restored implementation passed **68 Windows Release tests** (39 unit and 29 integration), with zero failures or skips, and built with zero warnings or errors. Separate acquisition and HTTP lifecycle runs passed 20 and 25 tests respectively. The network-free console smoke test passed. CAS-specific tests now verify ordered membership replacement with isolated old-lease accounting and least-in-flight selection after the preceding reservation commits. Drain wakeup, concurrent round-robin distribution and policy schedule coverage were retained.

### Indexed selection for two built-in policies

Round robin and power of two choices now return a bounded index into the eligible buffer for real acquisitions. Their public selection methods use the same ranking code. The pool still scans every registration once for eligibility and decision counts, and still checks passive health and the observation generation before reserving. Other policies and previews still validate returned objects by reference against the eligible buffer. The pool lock, leases, and public types are unchanged. The revised solution passed **71 Windows Release tests** (42 unit and 29 integration), including mixed eligibility and stale health generation cases for both indexed policies, and rejection of a custom policy's valid pool object that was not eligible.

The same BenchmarkDotNet 0.15.8 harness ran on Windows x64 (Ryzen 5 7500F, .NET 11.0.0, SDK 11.0.100) against SHA-verified before/after sources. Both builds used the in-process Throughput strategy, Short job, three warm-ups, eight measured iterations, a 150 ms iteration target, and no discarded outliers. The run order was baseline single-worker, indexed single-worker, indexed six-worker, baseline six-worker. All 24 cases across the two builds completed. The table shows the median and observed min–max in nanoseconds per successful lease; negative changes are faster.

| Policy | Endpoints / workers | Before median [range], ns | Indexed median [range], ns | Change |
| --- | ---: | ---: | ---: | ---: |
| Round robin | 8 / 1 | 96.03 [95.68–97.12] | 90.41 [89.98–92.58] | −5.85% |
| Power of two | 8 / 1 | 107.94 [107.27–108.69] | 104.69 [104.25–105.47] | −3.01% |
| Smooth weighted (reference path) | 8 / 1 | 156.73 [156.16–159.74] | 157.12 [156.45–160.26] | +0.25% |
| Round robin | 64 / 1 | 387.29 [385.51–390.53] | 367.42 [364.38–369.68] | −5.13% |
| Power of two | 64 / 1 | 401.70 [399.71–404.98] | 385.10 [384.17–386.26] | −4.13% |
| Smooth weighted (reference path) | 64 / 1 | 865.20 [855.80–876.79] | 852.76 [840.91–855.57] | −1.44% |
| Round robin | 8 / 6 | 121.51 [110.82–131.38] | 121.72 [119.91–124.43] | +0.17% |
| Power of two | 8 / 6 | 133.75 [122.55–136.92] | 136.95 [128.99–142.07] | +2.39% |
| Smooth weighted (reference path) | 8 / 6 | 200.03 [178.35–208.14] | 204.71 [189.11–217.53] | +2.34% |
| Round robin | 64 / 6 | 418.98 [390.27–438.53] | 431.51 [421.12–463.00] | +2.99% |
| Power of two | 64 / 6 | 414.60 [412.05–419.56] | 421.85 [404.71–466.82] | +1.75% |
| Smooth weighted (reference path) | 64 / 6 | 901.95 [889.69–911.31] | 967.66 [910.52–1010.85] | +7.29% |

The four indexed single-worker cases had lower medians and non-overlapping observed ranges; reported allocation stayed at 104 B/operation. The six-worker indexed ranges all overlapped, and the smooth-weighted reference path also shifted. This run does not establish a six-worker improvement or regression. These are short in-memory measurements, not HTTP performance claims; the eligibility loop itself was not changed or separately benchmarked.

### Restored implementation benchmark

These historical numbers came from a separate console harness. The permanent [BenchmarkDotNet project](../../benchmarks/Wiaoj.Benchmarks.LoadBalancing) exercises the same kind of synthetic lease workload, but timing, batch, and allocation instrumentation differ. Treat new BenchmarkDotNet results as a separate series.

Reran the 64-endpoint scenario with the same Windows .NET 11 SDK, Ryzen 5 7500F, workstation GC, and in-memory harness. Each worker warmed up with 15,000 operations before 100,000 measured acquisitions and releases. The locked baseline and restored source each completed 12.6 million attempts without failures (six samples per scenario; fresh processes interleaved baseline/restored/restored/baseline). Telemetry and HTTP were not enabled.

| Policy / workers | Locked baseline ops/s | Restored ops/s | Baseline B/op | Restored B/op |
| --- | ---: | ---: | ---: | ---: |
| Round robin / 1 | 1,498,045 | 1,722,876 | 144.01 | 104.01 |
| Round robin / 6 | 1,400,970 | 1,827,861 | 144.01 | 104.01 |
| Smooth weighted / 1 | 871,334 | 898,644 | 144.05 | 104.05 |
| Smooth weighted / 6 | 909,768 | 911,532 | 144.02 | 104.02 |
| Power of two choices / 1 | 1,846,531 | 2,010,707 | 144.01 | 104.01 |
| Power of two choices / 6 | 1,941,064 | 1,856,502 | 144.01 | 104.01 |

Values are medians. Throughput ranges overlapped in five of six cases, so this is a return to the locked implementation's throughput class rather than a general speedup claim. Each scenario allocated roughly 40 fewer bytes per successful operation, consistent with omitting the per-lease observation gate when telemetry is off. The earlier six-worker CAS medians at 64 endpoints were about 476k/s, 401k/s and 454k/s respectively; those results are from the separate experiment below, not the restored paired run.

## Archived experiment: whole-pool CAS

The following design and benchmark sections describe the archived experiment, not the active implementation.

### State and linearization

The pool publishes one immutable state by reference with `Interlocked.CompareExchange`. It contains the active ordered endpoint list and a persistent map from registration identity to configuration, active count, drain latch, and optional passive signals. Registration identity survives a same-ID, equal-value refresh; replacement creates an independent registration. The old registration remains addressable until its final lease ends. Admission, release, reconfiguration, enable/disable, starting drain, and health observations linearize at the successful publication. A failed compare-and-exchange never admits or drops work. Capacity is separate from weight. Existing leases are never moved or canceled by configuration.

An observation is allowed once for an active, telemetry-enabled lease. Its identifier is held in that registration's immutable pending set and consumed by an observation or release. The health generation is taken from the same state that admits the lease. A cooldown transition and an admission race on the same reference: an attempt ordered before the cooldown cannot clear the new generation, and an attempt ordered after it cannot admit that backend while it is unavailable. Unobserved or locally canceled work does not imply failure. The normal recovery request can only reserve an idle cooled registration after the configured interval.

Drain installs its flag and waiter with a single publication. If release wins first, drain sees an idle registration and needs no waiter. If drain wins first, the final release signals it. Completion runs continuations asynchronously. Canceling a wait does not transfer or release a lease or reopen a registration. A replacement's counts are independent even if it uses the same ID. `Dispose` marks the lease as claimed for release once; only that caller attempts the decrement publication. A paused caller between publication and notification can delay the asynchronous waiter, not other admissions or state updates.

### Policy and progress boundaries

- Round robin advances its cursor once per selection attempt; retries of the publication reuse its selected candidate. Least in-flight uses one tie-break ticket and reranks after a conflict, so it sees concurrent admissions without consuming another ticket. Weighted least in-flight and Peak EWMA also rerank when publication loses the race.
- Smooth weighted round robin CAS-publishes its whole step. Weak candidate keys retain scheduling history through temporary ineligibility but do not keep retired endpoints alive. Power of two choices uses the platform's `Random.Shared` directly. The unpublished API no longer accepts a custom random generator, so the serialization lock is gone.
- Stateful and user-defined policies are not invoked a second time for a publication conflict. If their selected candidate is no longer eligible, the call returns `SelectionBecameUnavailable` (or `NoBackends` if the replacement pool is empty). A rejected attempt can already have taken a policy step; there is no rollback of policy-owned cursors or random draws.
- Preview never writes pool state or advances a built-in policy. An accepted preview retries if the state reference changes between reading membership and finishing its pure ranking. It is not a prediction about the next request. Filters may run again on a conflict, and custom policies, filters, equality functions, and injected clocks must be safe for their calling context. No user callbacks are serialized by the pool.
- The pool, built-in policies, reservation release and signal publication do not take repo-owned blocking locks. This is system-wide progress for those algorithms, **not** per-caller wait freedom or a latency bound. Global CAS can retry indefinitely under sustained contention. Allocator/GC, platform services such as `ArrayPool` and `Random.Shared`, task scheduling/completion, supplied callbacks and HTTP transport are outside that guarantee. The HTTP adapter and lease scope did not change in this pass.

### Experiment verification and paired benchmark

Windows SDK 11.0.100, .NET 11.0.0 x64, Ryzen 5 7500F, six reported logical processors for the process and workstation GC. Both SHA-256-checked source snapshots were compiled with the same Release harness. Dedicated workers warmed up with 15,000 operations each, then measured 100,000 acquire/dispose operations each. Separate processes ran baseline/current/current/baseline with three repetitions per process, giving six observations of every scenario per edition. The benchmark is entirely in memory and includes the selector and lease, not HTTP, tail latency, or traffic shaping. Every one of 16.8 million measured acquisitions per edition succeeded. Allocations are measured on the caller threads per successful operation.

| Policy | Endpoints / workers | Locked baseline ops/s | CAS ops/s | Baseline B/op | CAS B/op |
| --- | ---: | ---: | ---: | ---: | ---: |
| Round robin | 8 / 1 | 6,054,946 | 717,728 | 144.01 | 840.01 |
| Round robin | 8 / 6 | 5,614,355 | 1,395,350 | 144.01 | 3,433.99 |
| Round robin | 64 / 1 | 1,880,428 | 836,218 | 144.01 | 1,178.00 |
| Round robin | 64 / 6 | 1,864,020 | 471,430 | 144.01 | 3,895.63 |
| Smooth weighted | 8 / 1 | 2,855,869 | 1,385,558 | 144.01 | 981.88 |
| Smooth weighted | 8 / 6 | 4,502,864 | 1,280,364 | 144.01 | 3,540.95 |
| Smooth weighted | 64 / 1 | 1,156,740 | 500,362 | 144.05 | 1,755.30 |
| Smooth weighted | 64 / 6 | 942,272 | 395,716 | 144.02 | 4,555.05 |

Values are medians. For example, the 64-endpoint/six-worker round-robin rates ranged from 1.76M–1.89M for the baseline and 453k–478k for CAS; for smooth weighted they ranged from 904k–974k and 390k–403k, respectively. The compact weighted vector substantially improved the initial CAS policy implementation, but the final design still lost throughput and allocated more in every measured case. **This is a concurrency/progress experiment, not a production performance upgrade.** Keep the known-good locked baseline for throughput-sensitive deployment unless a later design closes the gap and is remeasured separately.

The table above is the original paired measurement, taken before removing the compatibility constructor. The monitor was only on the explicitly injected Power of Two Choices path, which that experiment did not run. The likely sources of extra allocation are the registration record and pool snapshot on each publish, the persistent dictionary path copied for the modified registration, and speculative objects discarded on CAS conflicts. Smooth weighted also clones a score vector for each scheduling attempt. The candidate buffer is rented and returned using `ArrayPool`, so this is not a claim that a fresh candidate array is allocated on each acquisition. These are source-level attributions, not separately measured byte counts. A future measurable optimization is retaining the rented candidate buffer across publication retries when it still fits; it does not remove dictionary publication allocations and is not part of this cleanup.

The targeted confirmation used 64 endpoints and the same 100,000 iterations per worker. It ran six trials per edition (locked, prior CAS, revised, revised, prior CAS, locked; three repetitions per process). All 12.6 million measured operations per edition succeeded. Medians:

| Policy / workers | Locked ops/s | Prior CAS ops/s | Revised CAS ops/s | Locked B/op | Prior CAS B/op | Revised CAS B/op |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Round robin / 1 | 1,559,005 | 800,516 | 821,434 | 144.01 | 1,173.98 | 1,173.99 |
| Round robin / 6 | 1,394,515 | 461,499 | 475,862 | 144.01 | 4,186.03 | 4,033.66 |
| Smooth weighted / 1 | 1,101,917 | 496,258 | 493,368 | 144.05 | 1,750.27 | 1,750.27 |
| Smooth weighted / 6 | 884,964 | 400,500 | 400,704 | 144.02 | 4,617.99 | 4,456.41 |
| Power of two choices / 1 | 2,466,730 | 765,866 | 763,336 | 144.01 | 1,147.84 | 1,147.45 |
| Power of two choices / 6 | 1,877,098 | 448,302 | 454,058 | 144.01 | 4,093.82 | 3,657.21 |

Default Power of Two Choices throughput ranges overlapped: 747k–778k versus 744k–784k (one worker), and 439k–476k versus 444k–467k (six). The prior default already bypassed the monitor; this change removes an unused API branch, not the measured bottleneck. Round robin and smooth weighted have unchanged execution paths. No speedup is attributed to the cleanup.

The complete solution passed **68 Release tests** (39 unit, 29 integration, zero failures/skips) and built with zero warnings/errors, including after the constructor removal. Added tests pause a selection during administrative replacement, force a concurrent CAS conflict against least in-flight, exercise last-release/drain registration, and verify no extra round-robin turns under contention. Power of Two Choices tests assert invariants for the actual platform draws, with no public test override or assumption about their order. Existing tests retain coverage of capacity, health-generation changes, cancellation, and HTTP body/lease behavior. A source scan found no explicit monitor/lock, semaphore, spin lock, reader-writer lock, mutex or conditional weak table in the solution's C# sources; asynchronous waiting and test-only coordination are not claims about platform internals.
