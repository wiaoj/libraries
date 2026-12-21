# Wiaoj.Resilience.Http

Add retry, timeout, and circuit breaker layers to an `HttpClient` registered with
`IHttpClientFactory`. The transport-neutral policies live in `Wiaoj.Resilience`;
this adapter adds HTTP status classification, `Retry-After` handling, and
request-content replay controls.

## Installation

```bash
dotnet add package Wiaoj.Resilience.Http
```

## Quick start

```csharp
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Resilience.Http;

services.AddHttpClient("catalog", client => {
    client.BaseAddress = new Uri("https://catalog.example/");
})
.AddWiaojRetryHandler(options => {
    options.MaxRetryAttempts = 2;
    options.DisableForUnsafeHttpMethods();
});
```

Resolve `IHttpClientFactory` and call `CreateClient("catalog")`. The same
extensions work on `AddHttpClient<CatalogClient>()` for a typed client.

## Compose a pipeline

Layers wrap one another in registration order: the first is outermost. In the
following configuration the 12-second deadline covers all attempts and retry
delays; the 3-second deadline applies separately to each attempt.

```csharp
services.AddHttpClient("catalog")
    .AddWiaojResilienceHandler("catalog-read", pipeline => pipeline
        .AddTimeout(TimeSpan.FromSeconds(12))
        .AddRetry(options => {
            options.MaxRetryAttempts = 2;
            options.DisableForUnsafeHttpMethods();
        })
        .AddTimeout(TimeSpan.FromSeconds(3)));
```

`HttpClient.Timeout` still applies to the entire call. Keep it larger than the
pipeline deadline if you want the outer pipeline timeout to fire first. An
explicit caller cancellation stops retries rather than counting as an attempt
failure. Service-provider lookups happen when the factory builds the handler.

## Retry rules

| Setting | Default behavior |
| --- | --- |
| Retry count | 3 retries after the initial attempt |
| Delay | Exponential backoff from 1 second with jitter, capped at 30 seconds |
| HTTP response | Retry 408, 429, and 5xx |
| Exception | Retry HTTP request errors, timeouts, and cancellation not caused by the caller; do not retry argument errors or an open circuit by default |
| `Retry-After` | Honor the server minimum; return the response without retrying if it exceeds `MaxDelay` |
| Request content | Do not buffer streaming request bodies unless explicitly enabled |

A repeatable request body does **not** make the server operation idempotent.
By default only GET, HEAD, and OPTIONS are eligible. Explicitly opt in to other requests with a narrowly scoped `ShouldRetryRequest` predicate. If you opt in
to streaming-body replay with `BufferRequestContent`, use `MaxBufferSize` to
bound memory use. For writes, only retry when the server can deduplicate requests
or you otherwise know the operation is safe to repeat.

`OnRetry` receives the failed response or exception and the chosen delay before
backoff. A configured budget can still deny this candidate retry. The handler
owns intermediate failed responses and disposes them before sending an extra
request or upon cancellation. A final response is returned as-is for the caller
to dispose.

### Optional retry budgets

Choose and reuse a budget for the application scope you intend to share. For
example, both named clients below draw from the same local allowance:

```csharp
IRetryBudget catalogBudget = RetryBudget.Local(8, TimeSpan.FromSeconds(30), TimeProvider.System);
services.AddHttpClient("catalog-read")
    .AddWiaojRetryHandler(options => options.UseRetryBudget(catalogBudget));
services.AddHttpClient("catalog-refresh")
    .AddWiaojRetryHandler(options => options.UseRetryBudget(catalogBudget));
```

For cross-process sharing use the core `RetryBudget.Distributed` with immediate
atomic counter storage and an explicit scope key. The first request is free.
Each eligible extra attempt asks once after backoff; rejection or unknown
admission returns the existing response or rethrows the existing exception.
A cancelled request is not retried. The client name and request URL do not
automatically create or select a budget. Use `DisableRetryBudget()` to explicitly
override an inherited option.

## Circuit breakers

Register the policies with `AddWiaojResilience` and choose a
`Wiaoj.DistributedCounter` backend to hold the breaker state. For example:

```csharp
using Wiaoj.DistributedCounter;
using Wiaoj.Resilience;

services.AddDistributedCounter(counter => counter.UseInMemory());
services.AddWiaojResilience(resilience =>
    resilience.AddConsecutiveBreaker("catalog-breaker", options => {
        options.FailureThreshold = 5;
        options.BreakDuration = TimeSpan.FromSeconds(30);
    }));

services.AddHttpClient("catalog")
    .AddWiaojResilienceHandler("catalog-read", pipeline => pipeline
        .AddRetry(options => options.DisableForUnsafeHttpMethods())
        .AddCircuitBreaker("catalog-breaker"));
```

Here each retry attempt goes through the breaker. Put the breaker outside retry
if it should see only the overall operation outcome. For multiple instances,
use a shared counter backend instead of the in-memory backend shown here.
The breaker treats 408, 429, and 5xx as failures by default. Use
`HttpCircuitBreakerOptions.IsFailureResponse` to classify statuses differently.
An open circuit rejects the attempt with `CircuitBreakerOpenException`; retry
does not retry that exception by default. Use the overload with an explicit
resilience key when different clients should not share breaker state.

## Observability

Enable the `Wiaoj.Resilience.Http` meter and activity source in OpenTelemetry.
HTTP retry diagnostics include the attempt count, delay, HTTP status or exception
type, and the final outcome. Keep credentials out of paths and resilience keys.

See the [core package documentation](https://github.com/wiaoj/libraries/tree/main/src/Resilience/Wiaoj.Resilience)
for timeout strategies, distributed circuit breakers, and non-HTTP retry pipelines.

`Wiaoj.Http` interprets `Retry-After`. This package still owns retry eligibility,
backoff and the maximum delay: a usable server hint is a minimum wait, and a
hint beyond the configured maximum prevents the retry.

### A write deadline can have an unknown outcome

Use the core `ExecuteWithinAsync` for a deadline around the entire asynchronous
operation. A deadline or caller cancellation can end the wait without proving
that the server stopped. For POST, keep automatic retries disabled unless the
server makes repeating the operation safe. Do not hedge or run a fallback write
when the first write may already have committed.

Assign a stable operation identity before sending. To reconcile an unknown
outcome, use a separate bounded read of the application's operation-status
endpoint with that same identity. No write is needed if the operation is already
committed. A missing record does not by itself prove safety: the original
request may still be running. A safe repeat requires an application transaction
that deduplicates the same operation identity together with its effect or another
authoritative guarantee that the first operation cannot commit.

If your deadline wrapper may detach non-cooperative work, keep the
`HttpResponseMessage` scoped to its producer and return only the needed value,
so that a late response is released even after the caller stops waiting. The
executable `HttpUnknownWriteOutcomeTests` illustrate this boundary with an
in-memory commitment model and an intentionally non-cooperative HTTP producer.
They do not prove durable storage, cross-process deduplication, or release of a
LoadBalancing capacity lease.

### Choose one HTTP retry owner

For a named client, opt in to validation with
`RequireSingleWiaojRetryOwner()`:

```csharp
services.AddHttpClient("catalog-read")
    .AddWiaojRetryHandler(options => options.MaxRetryAttempts = 1)
    .RequireSingleWiaojRetryOwner();
```

Before the first request reaches the transport, the validator checks the
assembled factory handler list. It rejects two active Wiaoj retry layers
regardless of whether they come from a single pipeline or multiple listed
Wiaoj handlers, including handlers added by standard factory filters. Client
creation itself is not rejected so the factory can own and dispose the full
chain. A layer with zero allowed retries is not an owner.
With one owner and no other retry mechanism, a single call can send one initial
request plus at most `MaxRetryAttempts` extra requests through its transport.
Two unguarded owners configured for one retry each can make four sends.

The opt-in validator does not observe application retry loops, another package's
handlers, retry layers hidden inside opaque wrappers, redirects or retries
inside a primary transport, or multiple independent clients called by the
application. One exception is the LoadBalancing HTTP handler: when it declares
a retry owner, the guard discovers that contract by full name without taking a
package dependency on LoadBalancing. It assumes the standard factory builds and owns its handler list. Pick one owner across such
compositions yourself and share an overall deadline. This guard does not
coordinate hedges and does not create a shared admission budget by itself; when
composing a hedge with HTTP retry, pass one budget instance explicitly as
described below.

### Observe suppressed HTTP retries

The existing `Wiaoj.Resilience.Http` activity source emits
`http.retry.suppressed` if a configured budget prevents a candidate retry.
Its only event dimension, `resilience.suppression_reason`, has two fixed
values: `budget_not_admitted` for a false budget result (which may already
include a provider uncertainty) and `budget_admission_error` when a custom
budget throws and the caller has not cancelled. A suppressed retry is not an
`http.retry.attempt`; the original failure or response is preserved. The
suppression event is emitted only for activities requesting data, and does not
include the URI, key, headers, payload, or budget error message. This event does
not change the data included by pre-existing trace events.

### Share an allowance when explicitly composing hedging with HTTP retry

For replay-safe reads, run one outer `Hedging.Start` operation with one overall
deadline. Hand the same explicitly scoped `IRetryBudget` instance to its
`HedgeOptions` and the HTTP retry handler, and do not add an independent retry
outside that operation. The primary request is free, every HTTP retry requires
admission, and a hedge's initial send requires one hedge admission (not another
HTTP retry debit). One available allowance therefore bounds this composition
to two physical sends when no other layer replays requests. A grant after the
outer deadline is not permission to dispatch. The core hedge can surface a
throwing custom admission callback; no secondary is sent on that outcome.

The tested composition disables automatic redirects and uses two owned
loopback origins. External retry loops, third-party handlers, redirects,
transport reconnect behavior, or a LoadBalancing adapter can add physical work
outside this bound and must be evaluated separately.
