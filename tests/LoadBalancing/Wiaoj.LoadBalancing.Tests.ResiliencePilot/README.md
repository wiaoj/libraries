# Opt-in Load Balancing + Resilience GET pilot

[OptInGetPilot.cs](OptInGetPilot.cs) composes a bounded GET for one application-owned route. It is not a generic proxy or an adapter package. The test project is outside the main solution and fast CI.

## Ownership and outcomes

- **One logical deadline:** `ExecuteWithinAsync` covers logical quota admission, routing, initial or extra transport work, backoff, and bounded body reading. The underlying client's independent timeout is disabled. A timeout or cancellation can stop waiting while an uncooperative transport still owns its lease; the pilot never releases that lease from the outer waiter. Closing local HTTP work does not prove a remote worker stopped.
- **One optional retry:** Core `RetryStrategy` can admit one extra GET with a reusable `RetryBudget.Local`, after backoff. The first attempt does not spend the budget. Every extra attempt re-enters the current selector and acquires a fresh lease; repicking might still find no route or pick the same backend. The budget admits an extra selection attempt, not a guarantee of physical sends and not a refund mechanism. Do not stack an HTTP retry handler on this transport.
- **One logical quota:** The application uses one trusted, stable quota scope before any selection, once per logical GET. It does not charge the extra attempt again and never chooses a different scope/backend to recover from a refusal. The separate endpoint-quota pilot continues to cover per-backend admission.
- **Transport and body:** Wiaoj.Net is restricted to the two owned loopback destinations in the fixture. No proxy, redirect, cookies or background response draining. Requests and responses are disposed within each leased attempt. The caller gets status/advice and at most 8 KiB of buffered successful body, never a live stream. Wiaoj.Http parses `Retry-After` without scheduling it.
- **Readiness and circuits:** Existing readiness is a selection signal. This example does not report readiness as an operation result, add an operation circuit, or change existing readiness/chaos coverage.

| Result | This pilot does |
| --- | --- |
| Real backend 503 without `Retry-After` | Optionally allow one budgeted extra GET under the same deadline. |
| Backend 429, or 503 with `Retry-After` | Return origin status and any usable advice, without waiting or rerouting. |
| Logical quota denial | Return distinct local 429 and any quota advice; no selection, transport or retry. |
| No eligible endpoint | Return a distinct no-route result with no upstream HTTP status. |
| Oversized body, other transport failure, caller cancellation or deadline | Propagate failure without another attempt. |

## Capacity-backed write companion

[OwnedHttpWriteOutcomeTests.cs](../Wiaoj.LoadBalancing.Tests.Integration/Lifecycle/OwnedHttpWriteOutcomeTests.cs) uses the existing public load-balanced HTTP
handler with one real write seat, a real Wiaoj HTTP retry handler, a local Kestrel origin, and the core
pipeline deadline. The test application flushes one record and publishes it by rename before it returns
headers. If the caller cancels or the virtual deadline expires while the attempt is still running, the
waiter stops but the actual HTTP attempt keeps its seat. A separate status request reads the same stable
operation ID directly from that application's committed record. Only after the original response settles
does the seat become reusable.

A safe GET is a positive retry control. A committed POST publishes one record and is sent once, including
when its late response is 503. The write uses no fallback or hedge. A late 503 therefore does not prove
that the write failed, and a timeout does not justify replay. The fixture explicitly leaves the transport
running; neither public resilience nor HTTP can make cancellation proof of remote disposition.

This is a runnable consumer composition using the current public HTTP handler, not the future optional
LoadBalancing Resilience adapter. The owned file proves fixture IO/reconciliation, not crash-recovery,
remote exactly-once, or an application database's transaction guarantees. The real application must
atomically associate its operation identity with its effect and choose its own retention and safe replay
rules. Tests use ephemeral loopback and disposable local files; no external endpoint is contacted.

The write companion is in the ordinary LoadBalancing integration suite, which runs in the Library regression
matrix. The opt-in commands below run the GET pilot only.

## Run

From repository root with the pinned .NET SDK:

```sh
dotnet test --project tests/LoadBalancing/Wiaoj.LoadBalancing.Tests.ResiliencePilot/Wiaoj.LoadBalancing.Tests.ResiliencePilot.csproj -c Release -p:GeneratePackageOnBuild=false
```

If the CLI's IPC transport is unavailable, build and run the same test executable directly:

```sh
dotnet build tests/LoadBalancing/Wiaoj.LoadBalancing.Tests.ResiliencePilot/Wiaoj.LoadBalancing.Tests.ResiliencePilot.csproj -c Release -p:GeneratePackageOnBuild=false
dotnet tests/LoadBalancing/Wiaoj.LoadBalancing.Tests.ResiliencePilot/bin/Release/net11.0/Wiaoj.LoadBalancing.Tests.ResiliencePilot.dll --progress off
```

Two Kestrel fixtures use ephemeral loopback ports. Explicit fake-clock phases control backoff and deadlines; barriers hold streamed bytes and test-only uncooperative transport. A real safety deadline bounds a stuck test. No external endpoints are contacted by the tests.
