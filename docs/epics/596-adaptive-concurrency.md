# #596: adaptive concurrency remains an experiment

**Decision: no runtime controller or public API yet.** In a deterministic
counter-model the candidate trades less rejection for slow recovery. The
outcomes depend on an assumed service curve and do not establish production
throughput, fairness, or an appropriate control policy.

## Ownership to preserve

As inspected on Builders feature commit
[`4469887`](https://github.com/wiaoj/libraries/commit/446988734974fe033f7ebf4d0f14f583ca4f9abc),
LoadBalancing owns pool and endpoint leases; `EndpointPoolOptions.MaxInFlight`
is the pool hard cap, and `EndpointDefinition<T>.MaxInFlight` constrains a
single registration. Lowering a retained endpoint cap can refuse new
admissions without preempting live leases. An experiment must not install
a second admission authority or change hard caps. Resilience may provide
bounded, settled attempt latency and failure signals, excluding capacity or
quota rejection and caller departure. If observed after admission, a
non-cooperative operation's permit is still held until its actual settlement,
not just until the wait ends. Do not treat rate-per-window feedback as this
concurrency controller or require a new package dependency.

## Executable model

`AdaptiveCapacityModelTests.Fixed_and_adaptive_caps_have_measurable_tradeoffs_in_the_same_virtual_workload`
replays a steady period, step overload, failures, slower work, sparse arrivals
with one stale telemetry report, then recovery. Both policies observe the
same 402 offered operations split 201/201 between two synthetic callers,
with no queue and a hard cap of eight. The model does not call LoadBalancing
or run an HTTP server. Its service duration is a deterministic function of
occupancy, plus a slow period; this is an assumption, not calibration.

The candidate starts at eight, halves on bad p95 or high error ratio, and
adds one only after two healthy windows. It freezes below six fresh samples;
a delayed report older than one control window cannot influence the next
decision. The soft floor is two. It never cancels an admitted operation; all
admitted operations settle before the drain horizon.

| Exact model outcome (virtual ticks or operation counts) | Fixed | Adaptive |
| --- | ---: | ---: |
| Completed / successful | 226 / 220 | 239 / 232 |
| Successful per 260 arrival ticks (including outcomes settled in drain) | 0.846 | 0.892 |
| p95 completion duration, failed completions included | 10 | 10 |
| Rejected before admission | 176 / 402 | 163 / 402 |
| Accepted by caller A / B | 121 / 105 | 118 / 121 |
| Cap changes / direction reversals | 0 / 0 | 4 / 1 |
| Maximum held leases / final soft cap | 8 / 8 | 8 / 4 |

An admission-count difference is not a fairness guarantee, and offered
operations that were rejected have no completion latency in this metric.
The candidate still ends well below the limit after recovery; the counts
above are an executable model expectation, not a service benchmark.

## Gate for a real recommendation

Once the Builders admission APIs are available to the adapter, compare fixed
and bounded candidate policies against identical replayed two-endpoint loads
and an alternate arrival order. Collect admitted/settled latency and
end-to-end rejection, throughput and fairness per scoped caller, track cap
changes and observation age, and repeat across failure/slow/recovery profiles.
Confirm provider and endpoint generations are unchanged while a soft cap
varies, stale samples cannot reopen a newer generation, and no active lease
is revoked. Establish workload/threshold targets before tuning. Keep the
decision **no-go** without controlled real transport evidence and a
clear owner for any eventual feedback path.
