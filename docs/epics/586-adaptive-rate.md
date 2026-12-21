# #586: adaptive request-rate policies remain a no-go

**Decision: no adaptive request-rate controller in this round.** A fixed,
operator-configured policy stays the supported shape. Adaptation is opt-in only
if a future host supplies the signals and a workload that proves a benefit.

## Consumer and baseline

The candidate consumer is one HTTP API whose tenant partition uses a fixed
token bucket or fixed window. The baseline is the same policy with a static
limit and window. The package owns only the admission decision. It does not own
latency or request outcomes, it does not expose queue depth as a controller
signal even though it implements a leaky-bucket queue, and it has no runtime
policy update surface.

Signals available without inventing a new transport contract:

| Signal | Source | Bounded use |
| --- | --- | --- |
| Admitted and denied decisions | RateLimiting metrics and decisions | Denial ratio per bounded policy scope, never per raw key |
| Retry advice | `RateLimitRejection.RetryAdvice` | Non-negative delay; absence means unknown |
| Partition saturation / cleanup | `rate_limit.partition.events` | Indicates tracking pressure, not service load |
| Store availability | `StoreUnavailable` rejection | Freeze adaptation; never raise the rate on a storage fault |
| Service latency and errors | Host-owned HTTP/telemetry | Must be supplied by the consumer; the package cannot infer them |

## Bounded controller model

A future controller would need all of these bounds before it could be tested:

- **Hard ceiling.** The configured policy limit is a maximum. Adaptation may
  only lower or restore up to it; it can never exceed it.
- **Minimum rate.** A positive floor, for example ten percent of the ceiling,
  so a bad sample cannot stop all traffic.
- **Smoothing.** An EWMA over at least one full window (for example
  `alpha = 0.2`) and a minimum sample count before any change.
- **Cooldown and step limit.** At most one multiplicative decrease or additive
  increase per cooldown, with a maximum step per change.
- **Missing data.** No latency or error sample freezes the current rate. A
  store failure also freezes it; it never becomes evidence for more capacity.
- **Recovery.** Additive increase after consecutive healthy windows, never an
  immediate jump back to the ceiling.
- **Isolation.** One controller per bounded scope; a noisy tenant cannot spend
  another tenant's rate or starve the controller.

## Replayed scenarios and assumptions

The model would replay three bounded traces: a short burst, sustained
saturation, and recovery. The assumptions are a stationary service curve during
each phase, one rate-limited scope, no queueing outside the limiter, and
host-supplied latency that is attributable to admitted work.

| Scenario | Fixed policy | Adaptive candidate | Reasoned result |
| --- | --- | --- | --- |
| Burst below capacity | Admits the burst, then refills | Should not react to a short burst | Adaptation adds oscillation risk with no gain |
| Sustained overload | Admits at the configured rate, rejects the excess | Raising the rate cannot create service capacity | More admissions raise latency and queue pressure; denial ratio alone is not evidence to raise |
| Under-utilized but denials from a tight limit | Rejects work the service could handle | Could raise goodput | Only distinguishable with latency/queue evidence, which the package does not own |
| Recovery after overload | Refills on the fixed schedule | Additive recovery | Multiplicative jumps would re-enter overload |

The key ambiguity is that a denial means either "the caller is abusive" or
"the limit is too low." The package cannot tell those apart. Optimizing on
denials alone rewards raising the rate until the service collapses, and
optimizing on latency alone rewards lowering it until throughput is wasted.
Without a calibrated service curve, an adaptive policy is an unverified
feedback loop.

## Result

No measurement is claimed. There is no adaptive controller, no consumer
workload, and no latency signal in this package, so an executable model would
only reproduce its own assumed service curve. The reasoned result is that the
current evidence does not support a controller, and that fixed policies remain
predictable and auditable.

## Gate for a future go

Revisit only when a real consumer provides admitted-work latency and error
signals, a replayable production-like trace, and a target that distinguishes
goodput from raw admissions. The comparison must include throughput, p95
latency, denials, oscillation, and per-tenant starvation against the fixed
policy, across burst, saturation, failure, and recovery. The hard ceiling and
opt-in registration must be preserved.
