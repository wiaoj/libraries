# #587: shadow evaluation stays an internal harness

**Decision: internal test harness, no public shadow policy in this round.**
Operators do need to estimate a candidate policy before enforcing it, but a
runtime shadow policy is a new admission-path surface with its own isolation,
boundedness and failure contract. The repository has no evidence yet that the
candidate state can be isolated cheaply, that its failures can be bounded on the
request path, or that the observed difference predicts production impact. Until
that evidence exists, the executable harness lives in the RateLimiting unit
tests and the public API is unchanged.

## What the harness does

`ShadowRateLimitHarness` in
`tests/RateLimiting/Wiaoj.RateLimiting.Tests.Unit/Support` takes an already
resolved candidate and an already made live decision:

- **Isolated candidate state.** The candidate is a separate limiter instance
  with its own counters and clock. The harness never shares a counter key with
  the live policy.
- **Peek then simulated consumption.** When the candidate supports
  `IRateLimitHeadroom`, one read-only `PeekAsync` is recorded first. The
  candidate then makes one normal `TryAcquireAsync`, which is simulated
  consumption of the candidate's quota, not a read of live quota.
- **Live state is untouched.** The live decision is passed by value. The
  harness never calls the live algorithm, so it cannot spend, delay or rewrite
  live state, headers or counters.
- **Bounded work and failure.** One observation is at most one peek and one
  acquire, with no retry. A candidate exception becomes
  `ShadowVerdict.CandidateUnavailable`; cancellation becomes
  `ShadowVerdict.CandidateCanceled`. It is not put on the request path, and a
  queue candidate must never be awaited behind live traffic.
- **No raw identifiers.** `ShadowObservation` keeps only the verdict, the
  optional headroom snapshot and the candidate decision. The partition key is
  not retained.
- **Promotion.** `Promote()` returns the candidate for enforcement. The
  candidate's accumulated state carries over on promotion; constructing a new
  candidate is what resets it.

## Sampling bias

This harness sees only the traffic a test (or a future caller) chooses to feed
it, and it sees that traffic after the live decision is already known. It is
therefore biased: bursts, retries, rejected requests and requests that would
have queued are under- or over-represented depending on the feed point. A peek
is a snapshot and can be stale as soon as a concurrent acquire runs. Agreement
or disagreement counts are not a forecast of production impact, and a stricter
candidate is not automatically a safer one.

## What is tested

`ShadowRateLimitHarnessTests` covers a stricter candidate, an unavailable
candidate store, cancellation, promotion to enforcement, and the difference
between a read-only peek and a simulated candidate spend.

## Gate for a public policy

A public shadow policy needs evidence that candidate work and failure are
bounded on the request path, that no live traffic can be delayed behind a
candidate queue, that candidate state can be reset without touching live
state, and that the reported difference is useful under realistic sampling.
Until then, this document and the harness are the deliverable.
