# #597: circuit administration is not automatic cooldown

**Decision: defer the runtime API.** Keep existing read-only state inspection.
Do not encode an operator hold in the automatic trip counter, expose a reset
button over the current breaker, or ship a management endpoint. A host that
needs an isolation control now must apply it as separate authoritative
admission before the breaker; circuit state alone does not establish a hold.

## Existing source and its limits

- [Consecutive failures](../../src/Resilience/Wiaoj.Resilience/CircuitBreaker/ConsecutiveFailuresCircuitBreaker.cs)
  and [sampling window](../../src/Resilience/Wiaoj.Resilience/CircuitBreaker/SamplingWindowCircuitBreaker.cs)
  put the absolute UTC cooldown deadline in an ordinary counter whose TTL is
  twice the configured break duration. They reread the deadline after claiming
  a half-open lease. An absolute deadline is not a distinct operator decision
  version: two writes can put the same deadline into that counter. Expiry can
  also remove the entire record.
- [Probe ownership](../../src/Resilience/Wiaoj.Resilience/CircuitBreaker/CircuitProbeAdmission.cs)
  uses conditional exchange of an opaque owner token. Late rollback cannot
  free a replacement slot bearing a different token. This protects **the
  slot**, not the automatic trip record or a later operator decision.
- The public success/failure callbacks take a key, not the acquisition
  generation. A success can read an expired trip and unconditionally delete
  it after a concurrent newer trip; a late failure can set a cooldown based
  on current state. Reusing those writes for isolate/resume would not fence
  older callbacks. The existing code is not being changed in this decision.
- [Composition](../../src/Resilience/Wiaoj.Resilience/CircuitBreaker/CompositeCircuitBreaker.cs)
  sequences child acquisitions and can roll back owned reservations. It has
  no transaction spanning child policies. The optional
  [fail-open decorator](../../src/Resilience/Wiaoj.Resilience/CircuitBreaker/ResilientCircuitBreaker.cs)
  can allow a request when automatic bookkeeping cannot read storage. That
  behavior is appropriate only for automatic circuit state, not an
  unconfirmed hard operator hold.

## Contract to require before implementation

1. Separate manual intent from cooldown. Define either a node-local hold
   (process-scoped, not advertised as durable) or a shared hold (all named
   participants consult one authoritative state). Key the operation to an
   explicit policy/target scope. An indefinite hold survives normal
   expiration; a timed hold has a backend-authoritative expiry. Deleting or
   expiring an isolation marker must not rewind the decision version.
2. Make isolate and release conditional on an observed version and a stable
   command identity. A duplicate returns its original recorded outcome, not
   a second mutation or extended expiry. A stale reset must not clear a
   newer isolate even on retry after a lost reply. Bound and document duplicate
   history and retention. Releasing an operator hold reveals the underlying
   automatic state; it does not manufacture a closed circuit or erase
   history. A separate **automatic reset** may be considered only if it
   starts a new epoch and old successes/failures cannot mutate it.
3. Treat an acknowledged isolate as a fence on **new admission**, not as
   cancellation of transmitted writes. Work admitted before that fence may
   finish. Condition any generation-sensitive outcome/cleanup on the
   acquisition's identity or ensure old callbacks cannot touch the protected
   record by construction. Checking a version and then issuing an independent
   write is not equivalent to a fenced write. A single-counter CAS does not
   prove atomicity for a multi-record design.
4. For a composite, an explicitly named top-level hold should deny before
   child admission; a child hold applies only to its own scope. Do not reset
   all children implicitly. An unavailable or ambiguous shared authority is
   **unknown**, not closed; an enforced shared hold must be before and outside
   fail-open automatic bookkeeping. On reconnect, re-read authoritative
   state. Distinguish a Redis-client restart from restart with persisted
   records, and both from data loss or restoration from an older snapshot.
   A missing record after authority loss does not prove that permission was
   granted. Do not promise shared hard isolation unless the provider can
   distinguish a fresh initialized authority from lost or regressed state.
5. Leave authentication, target-scoped operator authorization, caller
   identity, approval policy and durable audit to the hosting application.
   Audit attempted and confirmed transitions separately; include scope,
   command identity, old/new version and outcome, but not secrets or request
   contents. The library should not expose a public administration endpoint.

## Acceptance gate for a future implementation

| Run | Evidence that must hold |
| --- | --- |
| Two hosts, one target and one unrelated target | After confirmed isolate, neither host admits a new operation for the target; unrelated operations remain available. After release, the original automatic cooldown still applies. |
| Overlap isolate/release, duplicate delivery and lost replies | At least 50 gated cases for overlap; one committed version per fresh command, stale compare rejection, no expiry refresh on duplicate, and no unproven admission when commit outcome is unknown. |
| Old lease and late success/failure | An older probe cannot clear or reopen a manually isolated scope, affect a new automatic epoch, or free a replacement lease. Already sent work is not reported as cancelled. |
| Timed hold, restart and authority loss | Use separate processes and real Redis Testcontainers; verify actual store expiry, persisted restart retention, and unknown after untrusted restore/loss. A single Redis instance does not prove Cluster failover. |
| Composite and store outage | Hold denies before child probes are acquired; fail-open automatic behavior cannot override a required manual decision. Authoritative absence and unavailable authority are distinct. |

This records acceptance criteria, not runtime evidence. The existing
two-process Redis probe tests do not exercise administrative commands,
persisted server restart, or manual expiry.

## Implemented minimal slice

A node-local vertical slice now exists in `Wiaoj.Resilience`:

- `CircuitBreakerManualControl` keeps a per-scope decision version, a manual hold, a
  bounded command-outcome history keyed by command identity, and a bounded audit
  history. Isolate and resume are conditional on the observed version; a duplicate
  returns the original command's payload marked `Duplicate`, and a stale command
  changes nothing.
- `ManuallyControlledCircuitBreaker` checks the hold before admission, places a hold
  outside fail-open automatic bookkeeping, and records operation outcomes only
  while the scope version still matches the one observed at admission. A child
  hold applies to its own scope; a top-level hold denies before child admission.
- Evidence: `CircuitBreakerManualControlTests` covers isolate blocking admission, reset
  restoring it, a stale callback after isolate/resume, duplicate and stale
  commands, composite child/top-level scopes, and fail-open interaction.

Still deferred: a shared or durable authority (Redis), timed holds with a
backend-authoritative expiry, persisted restart retention, cross-process
fencing, a public administration endpoint, authentication or approval policy,
and the real-provider acceptance runs above. The bare `TryAcquireAsync` plus
`OnSuccessAsync`/`OnFailureAsync` pair remains unfenced because it carries no
acquisition identity; use the execution overloads when fencing matters.
