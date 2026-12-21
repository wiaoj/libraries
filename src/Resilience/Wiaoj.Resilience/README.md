# Wiaoj.Resilience

Retry, composite pipelines, distributed circuit breakers, and timeouts for the `Wiaoj` library family.

Circuit state is held in `Wiaoj.DistributedCounter`, so a circuit tripped by one node is observed by every node sharing the same storage backend. The package ships the breaker algorithms, policy registration builders, execution helpers with fallback degradation, and OpenTelemetry metrics and tracing.

---

## Installation

```bash
dotnet add package Wiaoj.Resilience
```

---

## Retry and Pipelines

Retry and pipelines ship in Wiaoj.Resilience. For HttpClient integration use Wiaoj.Resilience.Http.

### Backoff Strategies

#### 1. `RetryBackoffType.Constant`
- Waits the exact configured `Delay` before each retry attempt.

#### 2. `RetryBackoffType.Linear`
- Scales the delay linearly with each attempt (`Delay * attempt`), capped at `MaxDelay`.

#### 3. `RetryBackoffType.Exponential` *(Default)*
- Doubles the delay on each retry attempt (`Delay * 2^(attempt - 1)`), overflow-protected and capped at `MaxDelay`.

When `UseJitter` is enabled (the default), equal jitter (`0.5x`–`1.0x` of the computed delay) is applied to prevent synchronized retry storms across callers without collapsing delays to zero.

---

### Dependency Injection Setup

Retry policies plug directly into `AddWiaojResilience`:

```csharp
using Wiaoj.Resilience;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddWiaojResilience(resilience => {
    // Named policy using default RetryOptions (3 retries after the initial attempt, exponential backoff, jitter enabled).
    resilience.AddRetry("default-http");

    // Named policy with custom backoff and transient filter.
    resilience.AddRetry("payments", options => {
        options.MaxRetryAttempts = 4;
        options.Delay = TimeSpan.FromMilliseconds(500);
        options.MaxDelay = TimeSpan.FromSeconds(15);
        options.BackoffType = RetryBackoffType.Exponential;
        options.UseJitter = true;
        options.ShouldRetry = ex => ex is HttpRequestException or TimeoutException;
        options.OnRetry = ctx => {
            Console.WriteLine($"Retrying {ctx.Key} ({ctx.AttemptNumber}/{ctx.MaxRetryAttempts}) in {ctx.Delay}");
            return ValueTask.CompletedTask;
        };
    });

    // Strongly-typed policy, keyed by the marker type's name.
    resilience.AddRetry<ShippingPolicy>(options => {
        options.MaxRetryAttempts = 3;
        options.BackoffType = RetryBackoffType.Linear;
    });

    // Default fallback policy.
    resilience.UseDefaultRetry(options => {
        options.MaxRetryAttempts = 2;
        options.Delay = TimeSpan.FromSeconds(1);
    });
});
```

---

### Executing with Retry

Resolve a named policy through `IRetryStrategyFactory`, or inject `IRetryStrategy<TPolicy>` for a typed one.

```csharp
public sealed class ShippingClient(IRetryStrategy<ShippingPolicy> retry, HttpClient http) {
    public ValueTask<ShipmentQuote> GetQuoteAsync(QuoteRequest request, CancellationToken ct) {
        return retry.ExecuteAsync(
            key: "shipping-quotes",
            operation: token => this.PostQuoteAsync(request, token),
            cancellationToken: ct);
    }
}
```

#### Graceful Degradation

`ExecuteWithFallbackAsync` mirrors the circuit breaker and timeout overloads — swallowing terminal failures after retries are exhausted and returning either a static value or a factory result. Caller cancellation is always rethrown rather than falling back.

```csharp
IReadOnlyList<Product> results = await retry.ExecuteWithFallbackAsync(
    key: "search-cluster",
    operation: token => this._search.QueryAsync(term, token),
    fallbackFactory: (exception, token) => this._cache.LastKnownGoodAsync(term, token),
    cancellationToken: ct);
```

---

### Composing with Circuit Breaker and Timeout

`RetryStrategy` is designed to compose cleanly with `ICircuitBreaker` and `ITimeoutStrategy`:

- **Open circuits fail fast:** By default (`RetryOnCircuitOpen = false`), a `CircuitBreakerOpenException` is not retried so open circuits do not waste attempts.
- **Caller cancellation is never retried:** An `OperationCanceledException` when `cancellationToken.IsCancellationRequested` is `true` immediately aborts without calling `ShouldRetry` or waiting.
- **Inner timeouts are retryable:** An `OperationCanceledException` or `TimeoutException` produced by an inner deadline while the caller's token is not cancelled is treated as a transient failure.
- **Caller bugs propagate:** `ArgumentException` is never retried.

```csharp
return await retry.ExecuteAsync(
    key: "payments-gateway",
    operation: ct => breaker.ExecuteAsync(
        key: "payments-gateway",
        operation: innerCt => timeout.ExecuteAsync("payments-gateway", token => PostAsync(token), innerCt),
        cancellationToken: ct),
    cancellationToken: cancellationToken);
```

---

### Configuration Reference

#### `RetryOptions`

| Property | Default | Description |
| --- | --- | --- |
| `MaxRetryAttempts` | `3` | Maximum retry attempts after the initial failure (`0` disables retries). |
| `Delay` | `1 second` | Base delay between retry attempts. |
| `MaxDelay` | `30 seconds` | Upper bound applied after backoff calculation. |
| `BackoffType` | `Exponential` | Delay progression (`Constant`, `Linear`, `Exponential`). |
| `UseJitter` | `true` | Applies equal jitter (`0.5x`–`1.0x`) to computed delays. |
| `RetryOnCircuitOpen` | `false` | Whether `CircuitBreakerOpenException` is eligible for retry. |
| `ShouldRetry` | `null` | Optional exception predicate; `null` retries all non-argument, non-caller-cancelled exceptions. |
| `OnRetry` | `null` | Optional async hook invoked with `RetryAttemptContext` before waiting. |

`RetryOptions` is validated on registration and implements `IDeepCloneable<RetryOptions>` and `IMergeable<RetryOptions>`.

---

### Observability

Metrics are emitted on the `Wiaoj.Resilience.Retry` meter and spans on the `Wiaoj.Resilience.Retry` activity source.

| Instrument | Kind | Description |
| --- | --- | --- |
| `retry.attempts` | Counter | Admitted retry attempts (after retry-budget admission), tagged by strategy, key, and attempt number. |
| `retry.recoveries` | Counter | Operations that succeeded after one or more retries. |
| `retry.exhausted` | Counter | Operations that failed after exhausting retries or hitting a non-retryable exception. |

Spans are emitted on the `Wiaoj.Resilience.Retry` activity source for `ExecuteAsync` / `ExecuteWithFallbackAsync`:

| Span / Event | Emitted by | Tags |
| --- | --- | --- |
| `retry.execute` | `ExecuteAsync` | `resilience.key`, `resilience.max_retry_attempts`, `resilience.retry_attempts`, `resilience.outcome` |
| `retry.attempt` *(event)* | Each admitted retry | `resilience.attempt`, `resilience.retry_delay_ms`, `exception.type`, `exception.message` |

`resilience.outcome` is one of `success`, `recovered`, `failure`, or `cancelled`; `failure` sets an `Error` status and records the terminal exception. `StartActivity` returns `null` when no listener is subscribed, keeping the hot path zero-overhead.

```csharp
builder.Services.AddOpenTelemetry()
    .WithMetrics(metrics => metrics.AddMeter("Wiaoj.Resilience.Retry"))
    .WithTracing(tracing => tracing.AddSource("Wiaoj.Resilience.Retry"));
```

---

### Retry budgets

A budget limits **extra attempts**, not requests. Share one budget per known dependency or traffic class; unrelated call keys passed to `ExecuteAsync` do not create new scopes.

~~~csharp
IRetryBudget catalogBudget = RetryBudget.Local(
    capacity: 40, window: TimeSpan.FromSeconds(30), timeProvider: TimeProvider.System);

IRetryStrategy retry = RetryPolicy.Create(options => {
    options.MaxRetryAttempts = 2;
    options.UseRetryBudget(catalogBudget);
});
~~~

When layered options are merged, omitting both calls inherits the earlier setting. Call `UseRetryBudget(budget)` to replace it or `DisableRetryBudget()` to explicitly turn off the inherited budget.

For a budget shared by replicas, pass your host's Redis-backed DistributedCounter `ICounterStorage` to `RetryBudget.Distributed(storage, new CounterKey("retry:catalog:v1"), 40, TimeSpan.FromSeconds(30))`. Give every replica the same dedicated key, capacity, and window. Use a bounded set of stable, app-owned scope keys, not untrusted request values; this is not a tenant identity policy. It calls atomic storage directly, never a buffered increment. An uncertain or failed admission denies only the extra attempt; it does not block the initial request or switch to a local budget.

The fixed window starts when the first retry is admitted. After backoff and cancellation checks, admission spends one allowance immediately before the retry strategy invokes its supplied operation. A retry cancelled during backoff consumes nothing. The `OnRetry` hook describes a scheduled candidate before the wait and may still be called for a later denial. Denial returns or rethrows the outcome that triggered the candidate. There are no refunds for races after admission or for downstream gates hidden inside the operation. Budget configuration does not make a side-effecting operation safe to retry.

#### Composed retry layers

A composite pipeline may contain more than one retry layer. Without a budget each layer retries the whole inner chain, so two layers with two retries each can make up to nine physical attempts. Pass one `IRetryBudget` instance to every layer protecting the same dependency: each admitted extra attempt debits the shared allowance exactly once, so physical attempts are bounded by the initial attempt plus the remaining allowance, not by the product of the layers' maxima. A denial keeps the failure that triggered the candidate and starts no extra attempt. `TryDescribeSteps` reports every configured retry layer, so a double registration is visible; the core builder does not reject it automatically. The HTTP adapter's opt-in `RequireSingleWiaojRetryOwner` validates its handler chain instead. Retry loops in the application, inside a transport or in a redirect handler run outside the pipeline and cannot be observed or bounded here; give them their own budget or remove them. When a hedge and a retry are explicitly composed, give both the same budget instance: `Hedging.Start` does not join a retry pipeline automatically.

### Opt-in hedging trial

Hedging is **off by default**. `Hedging.Start` is an explicit alternative to an automatic
retry pipeline for an operation that is safe to replay **concurrently** against two known,
distinct endpoints. It doesn't choose a backend, enable middleware, or add a retry strategy.
Use it with read-only operations whose semantics permit the same request to be in flight
twice. An idempotency key by itself isn't an assurance that concurrent replay is safe.

```csharp
// Configure a shared budget once per app-owned dependency scope.
IRetryBudget readBudget = RetryBudget.Local(10, TimeSpan.FromSeconds(30), TimeProvider.System);
HedgeOptions options = new(TimeSpan.FromMilliseconds(75), TimeSpan.FromSeconds(1),
    TimeProvider.System, readBudget);

HedgeExecution<ReadReply> execution = Hedging.Start<ReadReply>(
    HedgeReplaySafety.ReplaySafe,
    new("catalog-primary", ct => ReadOnceAsync(client, primaryOrigin, ct)),
    new("catalog-replica", ct => ReadOnceAsync(client, replicaOrigin, ct)),
    options,
    static reply => reply.StatusCode switch {
        429 => HedgeOutcome.QuotaRejected,
        200 => HedgeOutcome.Accept,
        _ => HedgeOutcome.Reject,
    },
    cancellationToken);

ReadReply selected = await execution.Result;
// Await execution.Drained separately when shutting down or disposing resources shared by the attempts.
```

- Start one primary immediately. The secondary may start only after the configured delay and
  only while there is total time remaining. The budget doesn't spend on the primary; admission
  is requested immediately before the extra attempt. Denial keeps the primary outcome.
  A budget callback failure stops selection and doesn't start the secondary. If admission
  races with cancellation, deadline, or a conclusive outcome, an already-spent allowance
  isn't refunded, and a now-unneeded secondary doesn't start.
- First observed acceptable outcome wins. If both are available at the same arbitration,
  a confirmed quota rejection wins; otherwise the primary breaks an acceptable tie. Return
  a confirmed quota rejection rather than routing around it. A quota rejection observed
  before dispatch stops any further attempt; an already-dispatched or racing attempt can
  only be asked to cancel. A late outcome never overrides the published result. If both
  attempts fail or return rejected outcomes, preserve the primary result or exception.
- Caller cancellation takes precedence when observed with the deadline. On either, the
  coordinator stops waiting and requests cancellation of outstanding work. It doesn't
  force an attempt, its remote server, or a budget callback to stop. `execution.Drained`
  settles after started callbacks actually stop, including late faults the coordinator
  observes. A callback that ignores cancellation can leave it pending indefinitely.
- Each attempt owns a different request and its own lease until its callback really ends.
  Acquire, release, and dispose them inside that callback. Return a materialized value, not
  a stream, an undisposed response, or a lease. Keep shared clients and other resources
  alive across both attempts; `Result` completion alone isn't a disposal boundary.
- The endpoint keys are compared ordinally; the caller must ensure they identify different
  actual destinations. Don't compose an automatic retry or redirect policy inside these
  callbacks.

For HTTP, `ResponseHeadersRead` exposes a confirmed `429` before the response body.
Return it with `Retry-After` immediately, without reading or draining the body in your
callback. The core classifier can't see HTTP headers until your callback returns. A slow
or unbounded quota body must not delay that return. Disposing the response is still required:

```csharp
static async ValueTask<ReadReply> ReadOnceAsync(HttpClient client, Uri origin, CancellationToken ct) {
    using HttpRequestMessage request = new(HttpMethod.Get, origin);
    using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    int status = (int)response.StatusCode;
    var retryAfter = response.Headers.RetryAfter;
    if (status == 429)
        return new(status, null, retryAfter);

    return new(status, await response.Content.ReadAsStringAsync(ct), retryAfter);
}

sealed record ReadReply(int StatusCode, string? Body, System.Net.Http.Headers.RetryConditionHeaderValue? RetryAfter);
```

Pass the same long-lived client to both callbacks and keep it alive until draining.
Disposing a response doesn't guarantee that an upstream server has stopped work.

The core helper has no dependency on HTTP or load balancing. The loopback tests call two
owned HTTP origins through these callbacks, including one test that holds a 429 body
while confirming no budget spend or secondary dispatch. This is a bounded experiment,
not a recommendation to hedge arbitrary traffic or a throughput/latency claim.

### Fallback and cancellation

Retry, timeout, circuit breaker, and composite pipeline all support a static
fallback value or an asynchronous fallback factory, with or without explicit
operation state. Pass state alongside a static delegate to avoid a caller-side
closure. Caller cancellation is propagated rather than triggering fallback.

Retry can also classify operation results. In that overload the fallback
factory receives the exception on failure or null when the last result is
still retryable. The predicate should be side-effect free: it is also used
to classify the final result. HTTP status handling, response disposal, and
Retry-After are handled by the separate HTTP adapter.

## Circuit Breaker Strategies

### 1. `ConsecutiveFailuresCircuitBreaker` (Distributed / Storage-Backed)
- Trips once `FailureThreshold` consecutive failures are recorded; a success resets the failure counter.
- Half-open recovery admits exactly one trial probe, claimed atomically via `IDistributedCounter.TryIncrementAsync` so that only one caller across the cluster tests the target.

### 2. `SamplingWindowCircuitBreaker` (Distributed / Storage-Backed)
- Trips on the failure *rate* over a rolling window, evaluated only once `MinimumThroughput` requests have been observed within that window — a handful of failures during a quiet period will not trip it.
- Half-open recovery admits up to `PermittedNumberOfCallsInHalfOpenState` concurrent probes.

### 3. `CompositeCircuitBreaker`


A composite evaluates tiers in registration order. If a later tier denies, throws,
or is cancelled before admission completes, unused half-open reservations from the
built-in tiers are released in reverse order without recording an operation outcome.
The built-in fail-open decorator, typed resolution, and nested composites preserve
this behavior. A custom ICircuitBreaker can still participate with its existing
contract; a custom half-open tier does not supply a reservation for the composite
to release and continues to own its own cleanup.

In distributed use, built-in circuit state must be backed by immediate counters
(the resilience registration configures these). Probe slots are stable per circuit,
bounded by configured probe capacity, and released by exact owner comparison. The
half-open and trip paths can use up to that many slot operations; use a small probe
capacity. The closed fast path does not scan slots. When storage is unavailable a
neutral release is best effort and an unreleased slot expires.

Upgrade note: half-open probes now use versioned internal lease keys instead of the
legacy probe count. Old and new nodes must not concurrently claim probes with the
same policy prefix. For a rolling upgrade use distinct policy prefixes (independent
circuit state), or drain/stop the old workers before enabling the new ones. Do not
delete shared state to mix generations.
- Evaluates an ordered sequence of breaker tiers. Execution is permitted only if every tier allows it; the first denying tier short-circuits the rest and its `RetryAfter` is surfaced.
- Useful for pairing a fast consecutive-failure trip with a slower percentage-based trip over a longer window.

All three implement `ICircuitBreaker`, which is transport-agnostic: the `key` identifies whatever you are protecting — an HTTP host, a tenant, a queue, a database shard.

---

## The Three States

| State | Meaning |
| --- | --- |
| `Closed` | Operational. Requests proceed normally. |
| `Open` | Tripped. Requests are fast-failed until `BreakDuration` elapses. |
| `HalfOpen` | The break elapsed. A bounded number of trial probes are admitted to test recovery; their outcome closes or re-opens the circuit. |

---

## Dependency Injection Setup

```csharp
using Wiaoj.DistributedCounter;
using Wiaoj.Resilience;

var builder = WebApplication.CreateBuilder(args);

// 1. Configure the underlying counter backend that holds circuit state.
builder.Services.AddDistributedCounter(dc => dc.UseInMemory());

// 2. Configure resilience policies.
builder.Services.AddWiaojResilience(resilience => {
    // Named policy: trip after 5 consecutive failures.
    resilience.AddConsecutiveBreaker("payments", options => {
        options.FailureThreshold = 5;
        options.BreakDuration = TimeSpan.FromMinutes(1);
    });

    // Named policy: trip when 50% of at least 20 requests fail within 30s.
    resilience.AddSamplingBreaker("search", options => {
        options.FailureRateThreshold = 0.5;
        options.MinimumThroughput = 20;
        options.SamplingWindow = TimeSpan.FromSeconds(30);
        options.BreakDuration = TimeSpan.FromMinutes(1);
        options.PermittedNumberOfCallsInHalfOpenState = 3;
    });

    // Multi-tier: both tiers must allow execution.
    resilience.AddCompositeBreaker("gateway", "payments", "search");

    // Strongly-typed policy, keyed by the marker type's name.
    resilience.AddConsecutiveBreaker<ShippingPolicy>(options => {
        options.FailureThreshold = 3;
    });

    // Default fallback policy.
    resilience.UseDefaultConsecutiveBreaker(options => {
        options.FailureThreshold = 5;
        options.BreakDuration = TimeSpan.FromSeconds(30);
    });

    // Timeout policies.
    resilience.AddFixedTimeout("payments", TimeSpan.FromSeconds(3));
    resilience.UseDefaultFixedTimeout(TimeSpan.FromSeconds(10));
});
```

---

## Executing Through a Circuit

Resolve a named policy through `ICircuitBreakerFactory`, or inject `ICircuitBreaker<TPolicy>` for a typed one.

Within the default factory, concurrent first use of the same named registration shares one construction per
service provider. A failed named construction can be retried by a later resolution, including through the
same typed wrapper. Factory dependencies must be acyclic. Successful construction is cached; this does not
reload or replace a policy while operations are in progress.

```csharp
public sealed class PaymentClient(ICircuitBreakerFactory factory, HttpClient http) {
    private readonly ICircuitBreaker _breaker = factory.Create("payments");

    public ValueTask<Receipt> ChargeAsync(Order order, CancellationToken ct) {
        // Records success or failure automatically.
        // Throws CircuitBreakerOpenException (carrying Key and RetryAfter) when blocked.
        return this._breaker.ExecuteAsync(
            key: "payments-gateway",
            operation: token => this.PostChargeAsync(order, token),
            cancellationToken: ct);
    }
}
```

### Graceful Degradation

`ExecuteWithFallbackAsync` swallows the failure — including the open-circuit rejection — and returns a substitute instead, either a static value or a factory that receives the triggering exception. Caller cancellation is always rethrown rather than falling back.

```csharp
IReadOnlyList<Product> results = await breaker.ExecuteWithFallbackAsync(
    key: "search-cluster",
    operation: token => this._search.QueryAsync(term, token),
    fallbackFactory: (exception, token) => this._cache.LastKnownGoodAsync(term, token),
    cancellationToken: ct);
```

### Manual Outcome Reporting

When the operation is not a single delegate, drive the breaker directly. Keep **only the operation** inside the `try`, and record its outcome outside it:

```csharp
CircuitExecutionDecision decision = await breaker.TryAcquireAsync(key, ct);

if(!decision.IsAllowed) {
    return TooManyRequests(retryAfter: decision.RetryAfter);
}

try {
    await DispatchAsync(ct);
}
catch(Exception) {
    await breaker.OnFailureAsync(key, ct);   // or use a ResilientCircuitBreaker, which never throws here
    throw;
}

await breaker.OnSuccessAsync(key, ct);
```

> **Do not record success inside the `try`.** If `OnSuccessAsync` throws (because the store is down), the `catch` records a failure and rethrows, and the caller receives an exception for an operation that already completed. A caller that retries on exception then runs the operation twice. `ExecuteAsync` is built this way.

---

## When the Circuit's Store Is Unavailable

The built-in breakers keep their state in `Wiaoj.DistributedCounter`. When that store is unreachable, for example when Redis is down, the defaults behave as follows.

- **`ExecuteAsync` never runs an operation twice and never misreports one.** Once the operation has run, the caller receives its result or its own exception. A failure to record the outcome is added as a `circuit_breaker.record_failed` event on the span, and the span keeps the operation's outcome.
- **Acquiring throws.** The operation has not run yet at that point, so nothing is repeated. However, every protected call is refused.

Refusing every call turns a store outage into an outage of everything the breakers protect. To let calls through instead, opt in to fail-open:

```csharp
services.AddWiaojResilience(resilience => resilience
    .AddConsecutiveBreaker("payments", o => o.FailureThreshold = 5)
    .FailOpenOnStorageFailure());
```

Every breaker the factory hands out is then wrapped in `ResilientCircuitBreaker`: named, typed, default, and each child of a composite. This is the counterpart of `ResilientRateLimiter`.

| Member | When the store throws |
| --- | --- |
| `TryAcquireAsync` | Allows the call (`Closed`), and logs event 2006 |
| `GetStateAsync` | Reports `Closed` (event 2007), so routing does not drop a candidate whose state could not be read. With `o.StateOnStorageFailure = StorageFailureState.Throw` it rethrows instead, for a health page that must show "unknown", not "healthy". |
| `OnSuccessAsync` / `OnFailureAsync` | Logs event 2008 and returns, since this is bookkeeping about a call that already happened |

Some exceptions are never absorbed:

- **Cancellation the caller requested** always propagates.
- **An `OperationCanceledException` the caller did not request**, such as the store client's own timeout, is treated as a store failure.
- **An `ArgumentException`** (a caller bug such as an invalid key) propagates.

You can also wrap a breaker yourself: `new ResilientCircuitBreaker(inner, options, logger)`.

---

## Reading State Without Acquiring

`TryAcquireAsync` is not a way to *look* at a circuit: in the half-open state it hands out the probe that decides whether the target has recovered. `GetStateAsync` makes no state transition and consumes no probe, which is what pre-emptive routing needs.

```csharp
// Prefer a provider whose circuit is closed.
foreach(GatewayDescriptor candidate in candidates) {
    if(await breaker.GetStateAsync(candidate.Key, ct) is CircuitState.Closed) {
        return candidate;
    }
}
```

The result is **advisory and may be stale** — state lives in a distributed counter and can change between the read and a subsequent acquire. A `Closed` result is not a guarantee that the next `TryAcquireAsync` will be permitted, so callers must still handle a denial at acquire time.

---

## Timeouts

`ITimeoutStrategy` bounds an operation within a deadline, throwing `TimeoutException` when it is exceeded while leaving caller cancellation distinguishable as `OperationCanceledException`.

```csharp
public sealed class ReportService(ITimeoutStrategy<ReportPolicy> timeout) {
    public ValueTask<Report> BuildAsync(CancellationToken ct) {
        return timeout.ExecuteAsync("report-build", token => this._builder.RunAsync(token), ct);
    }
}
```

Named strategies are resolved through `ITimeoutStrategyFactory`, and `ExecuteWithFallbackAsync` overloads mirror the circuit breaker ones.

### End-to-end deadline and explicit fallback

The existing timeout strategy requests cooperative cancellation for a single stage. To bound the caller's wait around the entire pipeline, use `ExecuteWithinAsync`. A read fallback is opt-in and outside all retry/circuit stages:

~~~csharp
var fallback = ResilienceFallback<Catalog>.WhenException(
    error => error is TimeoutException,
    (_, ct) => catalogCache.ReadAsync(ct));

Catalog data = await pipeline.ExecuteWithinAsync(
    "catalog", ct => source.LoadAsync(ct), totalTimeout: TimeSpan.FromSeconds(5),
    fallbackReserve: TimeSpan.FromSeconds(1), fallback, TimeProvider.System, requestAborted);
~~~

Here the primary pipeline, including backoff and retries, has at most four seconds. An eligible fallback uses the time still left under the original five-second deadline. Without the optional fallback overload the primary can use the entire budget. `WhenResult` can instead select eligible terminal return values. The typed `ExecuteWithFallbackAsync` overload uses the same explicit policy without adding a timer. No fallback runs after caller cancellation, no fallback outcome re-enters the pipeline, and an unselected failure remains observable.

The deadline signals cancellation and stops awaiting incomplete asynchronous work. It cannot abort synchronous work or a dependency that ignores cancellation. Only configure timeout fallback for operations where a possibly still-running primary is safe; cancellation or a lost response does not prove a write had no effect.

The caller may stop waiting before a result exists. The deadline helper does not own late results and does not dispose them. Keep disposable resources inside the producer when using a deadline, and return a detached value instead. Checking cancellation just before returning a resource is not sufficient because the deadline can win between that check and delivery.

~~~csharp
byte[] contents = await pipeline.ExecuteWithinAsync("catalog-export", async ct => {
    await using Stream stream = await exports.OpenReadAsync(ct);
    using var buffer = new MemoryStream();
    await stream.CopyToAsync(buffer, ct);
    return buffer.ToArray();
}, TimeSpan.FromSeconds(5), TimeProvider.System, requestAborted);
~~~

Here both streams are disposed by their producer even if the caller stopped waiting and the source ignored cancellation. Do not return an owned stream, response, or context from a producer that can be detached unless its lifetime is managed independently of the return value.



---

## Configuration Reference

### `CircuitBreakerOptions` (consecutive failures)

| Property | Default | Description |
| --- | --- | --- |
| `FailureThreshold` | `5` | Consecutive failures required to trip the circuit. |
| `BreakDuration` | `1 minute` | How long the circuit stays open before half-open probing. |
| `KeyPrefix` | `wiaoj:resilience:cb:` | Storage key prefix for isolation. |

### `SamplingWindowCircuitBreakerOptions` (failure rate)

| Property | Default | Description |
| --- | --- | --- |
| `FailureRateThreshold` | `0.5` | Failure ratio (0.0–1.0) required to trip. |
| `MinimumThroughput` | `10` | Minimum requests in the window before the rate is evaluated. |
| `SamplingWindow` | `30 seconds` | Rolling window across which the rate is calculated. |
| `BreakDuration` | `1 minute` | How long the circuit stays open before half-open probing. |
| `PermittedNumberOfCallsInHalfOpenState` | `5` | Concurrent trial probes admitted during recovery. |
| `KeyPrefix` | `wiaoj:resilience:cb:` | Storage key prefix for isolation. |

Both option types are validated on registration and implement `IDeepCloneable<T>` and `IMergeable<T>`.

---

## Observability

Metrics are emitted on the `Wiaoj.Resilience` meter and spans on the `Wiaoj.Resilience` activity source.

| Instrument | Kind | Description |
| --- | --- | --- |
| `circuit_breaker.decisions` | Counter | Acquire decisions, tagged by outcome and state. |
| `circuit_breaker.trips` | Counter | Transitions into the open state, tagged by reason. |
| `circuit_breaker.successes` | Counter | Recorded successes, flagging recoveries. |
| `circuit_breaker.failures` | Counter | Recorded failures. |

The circuit counters keep their existing names, but they and the circuit execution span no longer emit the
resilience key. Before upgrading, remove per-key grouping and filters from circuit dashboards. The former
process-local circuit state gauge retained every observed key and did not read the authoritative store, so
it was removed without a gauge replacement. Use the decision counter for admission outcomes by state and
the trip counter for transitions; neither lists current circuit states. Use GetStateAsync with a known key
for advisory application queries. This change does not alter logs or exception payloads.

Spans are emitted on the `Wiaoj.Resilience` activity source for the delegate-wrapper execution model:

| Span | Emitted by | Tags |
| --- | --- | --- |
| `circuit_breaker.execute` | `ExecuteAsync` / `ExecuteWithFallbackAsync` | `resilience.circuit_state`, `resilience.outcome`, `resilience.probe` (half-open only), `resilience.retry_after_ms` (denied only) |
| `timeout.execute` | `ITimeoutStrategy.ExecuteAsync` | `resilience.key`, `resilience.timeout_ms`, `resilience.outcome` |

`resilience.outcome` is one of `success`, `failure`, `denied`, `timeout` or `cancelled`; the span carries an `Error` status (and the recorded exception) for the first four. The zero-allocation `TryAcquireAsync` path emits metrics but no span, and `StartActivity` returns `null` when nothing is subscribed, and counters do not build their tags unless enabled.

```csharp
builder.Services.AddOpenTelemetry()
    .WithMetrics(metrics => metrics.AddMeter("Wiaoj.Resilience"))
    .WithTracing(tracing => tracing.AddSource("Wiaoj.Resilience"));
```

### Inspect already-built pipeline steps

Use `pipeline.TryDescribeSteps(out var steps)` on an already-resolved core
pipeline to obtain an immutable snapshot of its configured outer-to-inner
layers. Each entry has a layer kind and a binding: configured, supplied
instance, default, named, or typed. The snapshot intentionally contains no
operation keys, policy names, type names, or strategy state. It does not
acquire circuit probes, spend retry quota, resolve dependency injection, or
invoke callbacks. Empty built-in pipelines return true with no entries;
opaque custom pipelines return false without executing them.

This view describes the supported core pipeline only, not an external
fallback/deadline wrapper, an HTTP handler chain, or the internals of a
custom strategy. A snapshot is allocated only on inspection; inspecting
configuration is a diagnostic operation, not part of request execution.

### Pipeline registration is a startup boundary

Configure composite pipelines during service registration. Named and typed
pipelines have separate scopes and publish one initialized instance per scope
per service provider, even when callers resolve a policy concurrently for the
first time. A failed named/typed initialization is not cached: a future lookup
can try again. Callbacks are synchronous; do not create cyclic policy
dependencies or block on a separate task resolving a policy that depends on
the currently building policy. A direct recursive lookup is rejected
without removing an otherwise successful registration.

The singleton pipeline factory does not monitor option changes. Treat provider
choice, policy names/types and shared keys as startup/host-lifecycle decisions;
do not edit the option dictionaries after the provider is built. Restart or
replace the provider through the host when configuration changes. Existing
pipeline instances, including in-flight operations and their strategy/budget
identities, are not updated in place. This does not implement a hot-reload
contract, last-known-good activation, or a change to default-policy resolution.

### Observe deadline and terminal fallback decisions

The existing `Wiaoj.Resilience` source emits a
`resilience.pipeline.boundary` span when a caller uses the overall deadline
or terminal fallback helpers. It joins the current trace, without attaching
the operation key or application exception. The sampled flags
`resilience.deadline.primary_expired` and `resilience.deadline.total_expired`
describe actual library cutoffs, not arbitrary exceptions of type
`TimeoutException`. The primary flag can be true even when fallback succeeds.
The `resilience.fallback.started` event records actual invocation, with
`resilience.fallback.trigger` set to `result` or `exception`; a candidate
selected then cancelled before invocation does not emit the event.
Propagation-only sampling carries context but no new decision attributes.
Older circuit and timeout diagnostics retain their existing fields.

---

## License

MIT
