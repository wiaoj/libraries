# Wiaoj.LoadBalancing

An in-process backend selector for .NET 11. It ranks eligible backends, reserves one with a disposable lease, and tracks activity across selectors that share a pool. Use it to route work to backends you configure. It does not discover backends, retry application requests, coordinate across processes, or act as a network trust boundary.

| Project | Responsibility |
| --- | --- |
| [`Wiaoj.LoadBalancing.Abstractions`](Wiaoj.LoadBalancing.Abstractions/README.md) | Endpoint definitions, IDs, and contracts for policies, selectors, leases, and observations. |
| [`Wiaoj.LoadBalancing`](Wiaoj.LoadBalancing/README.md) | The pool, selectors, built-in policies, optional coalescing, and opt-in DI registration. |
| [`Wiaoj.LoadBalancing.Http`](Wiaoj.LoadBalancing.Http/README.md) | An asynchronous HTTP adapter for configured application backends. |
| [`Wiaoj.LoadBalancing.HealthChecks`](Wiaoj.LoadBalancing.HealthChecks/README.md) | Optional manual or explicitly host-managed readiness and a fixed-path HTTP probe. |
| [`Wiaoj.LoadBalancing.RateLimiting`](Wiaoj.LoadBalancing.RateLimiting/README.md) | Optional per-registration token quotas and named or typed RateLimiting policy binding. Independent of the HTTP adapter. |
| [`Wiaoj.LoadBalancing.Testing`](Wiaoj.LoadBalancing.Testing/README.md) | Non-packable synthetic backend fixture for local tests and demos. |

## Architecture and defaults

```mermaid
flowchart LR
    Host["Host: configuration, cancellation and optional resilience"] --> Entry["Application or opt-in HTTP adapter"]
    Entry --> Selector["ILoadBalancer: select and acquire"]
    Selector --> Pool["Shared EndpointPool: eligibility, accounting and registration"]
    Policy["Policy: rank eligible candidates"] --> Selector
    Admin["IEndpointPool: refresh, enable and drain"] --> Pool
    Monitor["Optional active monitor: completed readiness probes"] --> Pool
    Selector --> Owner["Lease owner: run work and release"]
    Owner --> Transport["Optional application-owned HTTP transport and egress policy"]
```

**Text equivalent:** The host chooses the entry point and configures the pool. The selector asks a policy to rank eligible registrations and reserves one through that pool. The work owner releases the lease. Management and optional readiness update the same pool. The caller or configured transport, not the pool, performs the actual operation.

| Start with | Default unless explicitly configured |
| --- | --- |
| `EndpointDefinition<T>` | Weight 1, enabled, no per-registration `MaxInFlight`. A weight is not a concurrency limit. |
| `EndpointPoolOptions` | No active readiness, passive cooldown, slow start, or latency collection; pool clock is `TimeProvider.System`. |
| Opt in to `new PassiveHealthOptions()` | Threshold 3, failure window 30 seconds, cooldown 30 seconds. Latency tracking is separate; its default half-life when enabled is 10 seconds. |
| `LoadBalancedHttpOptions` | No custom context factory; the lease ends at headers. This does not configure the primary handler, TLS, redirects, cookies, proxy, or an overall deadline. |
| DI | No implicit HTTP transport, active monitor, quotas, coalescing, exporter, retries or cross-process coordination; adapters require explicit registration. |

This family is under development and explicitly excluded from the repository release filter. From this working tree use project references or the local candidate-package smoke below; the standard repository layout does not imply a NuGet release. Selectors and pool state are local to a process. Do not use this package as a load balancer for public inbound requests, a service registry, a global fair scheduler, or a network isolation boundary.


### API and package boundaries

Start with the pool for membership and capacity, a selector for decisions and leases, and an optional adapter for transport or readiness. Custom policies see read-only candidates and cannot bypass the pool's final eligibility check. Preview is supported only by policies that can rank without consuming a cursor or random draw. Keep publication, epochs, accounting, signal machinery and probe tickets internal; they are not application extension points.

Package projects use the current repository's first-party source projects; they do not compile against older published Wiaoj copies. HTTP stays dependent on the Load Balancing abstractions rather than Core. HealthChecks and RateLimiting are opt-in and do not become dependencies of the core selector. Keep existing consumer contracts and ownership unchanged when cleaning up project layout; a public API removal needs its own compatibility review.

See the [concurrency invariants and historical measurements](synchronization.md) and the [evidence-gated roadmap](ROADMAP.md). [#423](https://github.com/wiaoj/libraries/issues/423) tracks the incubation and readiness work.

## Run and debug the examples

From the repository root, with the SDK pinned by `global.json`:

```powershell
dotnet restore .github/test-filters/load-balancing.slnf
dotnet build .github/test-filters/load-balancing.slnf -c Release --no-restore -p:GeneratePackageOnBuild=false
dotnet build samples/Wiaoj.Samples.LoadBalancing -c Release -p:GeneratePackageOnBuild=false
dotnet test --solution .github/test-filters/load-balancing.slnf -c Release --no-build --no-restore
dotnet run --project samples/Wiaoj.Samples.LoadBalancing -c Release --no-build --no-restore -- manual
```

With no scenario, the console runs the local demos (`manual`, `http`, `di`, `coalescing`, `readiness`, `slow-start`, and `telemetry`) without live backend or collector calls. Only explicitly named `telemetry-otlp` and `chaos-otlp` opt into loopback export. Pass one name after `--` to isolate it; for example, `dotnet run --project samples/Wiaoj.Samples.LoadBalancing -c Release --no-build --no-restore -- coalescing`. For debugger stepping, launch the console project in **Debug**, optionally with a scenario name, and put a breakpoint in its `RunAsync` method.

| Argument | Source | What to inspect |
| --- | --- | --- |
| `manual` | [ManualPoolDemo.cs](../../samples/Wiaoj.Samples.LoadBalancing/ManualPoolDemo.cs) | Two selectors share a pool. A held lease influences another policy, and disabling a backend affects the next selection. |
| `http` | [HttpEchoDemo.cs](../../samples/Wiaoj.Samples.LoadBalancing/HttpEchoDemo.cs) | An in-memory handler receives the selected backend URI. The original request keeps its logical URI and records the selected ID. |
| `di` | [DependencyInjectionDemo.cs](../../samples/Wiaoj.Samples.LoadBalancing/DependencyInjectionDemo.cs) | Resolve the management, selection, and executor interfaces from one provider. The provider owns async disposal. |
| `coalescing` | [CoalescingDemo.cs](../../samples/Wiaoj.Samples.LoadBalancing/CoalescingDemo.cs) | Three callers submit two distinct typed keys. Explicit gates keep both operations active, then let the distinct key finish first. |
| `readiness` | [ReadinessDemo.cs](../../samples/Wiaoj.Samples.LoadBalancing/ReadinessDemo.cs) | Start a monitor with a fake probe. The backend is unready before start, selectable after the probe, and unready again after shutdown. |

## Configure, select, and release

Use the constructor that takes endpoint definitions for a standalone selector. When several selectors must share registrations and active lease counts, give them the same `EndpointPool<T>`. `IEndpointPool<T>` owns management; `ILoadBalancer<T>` handles selection.

The shared-pool setup below is from [the manual scenario](../../samples/Wiaoj.Samples.LoadBalancing/ManualPoolDemo.cs).

```csharp
EndpointId primary = EndpointId.From("primary");
EndpointId secondary = EndpointId.From("secondary");
var pool = new EndpointPool<string>([
    new(primary, "worker-a"),
    new(secondary, "worker-b"),
]);
IEndpointPool<string> management = pool;
ILoadBalancer<string> roundRobin = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());
ILoadBalancer<string> leastBusy = new LoadBalancer<string>(pool, new LeastInFlightPolicy<string>());
```

```mermaid
flowchart TD
    A["TryAcquire with request context"] --> B["Check registrations and eligibility"]
    B --> C{"Eligible candidates remain?"}
    C -->|No| D["Return false with no lease"]
    C -->|Yes| E["Policy selects from eligible candidates"]
    E --> F{"Valid and still available?"}
    F -->|No| D
    F -->|Yes| G["Reserve one backend and return its lease"]
    G --> H["Use the selected endpoint"]
    H --> I["Dispose or Complete to release once"]
```

- A registration needs a unique endpoint ID and positive weight. Disabled, draining, saturated, cooling, unready, or application-filtered candidates are not offered to the policy.
- `TryAcquire(in context, out lease)` returns `false` with no lease if nothing can be reserved. The concrete `LoadBalancer<T>` also offers an overload that returns `LoadBalancingDecision` with a reason, optional selected ID and eligibility counts. It does not report backend addresses or request keys.
- Keep the lease for the work it represents. Dispose it, or call `Complete()` to release it and also read elapsed time since acquisition. Repeated completion/disposal does not release a second time. It does not report success or failure; when enabled, an adapter or caller can record one actual observation via `IEndpointObservation` before release.
- The pool serializes selection and reservation. An observation can change eligibility while a policy runs, so reservation rechecks the selected backend. Preview never reserves work or promises what a later request will select.

For an application-owned retry, carry a typed set of already attempted endpoint IDs
in `LoadBalancingContext.Excluded` and call ordinary `ILoadBalancer<T>.TryAcquire`.
The same context also works with diagnostics and supported preview. Exclusion
combines with capacity, health and any selector filter. It does not disable
endpoints, retry work, or fix membership across separate calls. Null or an empty
set leaves ordinary selection unchanged; no `State` cast or boxing is needed.
`Excluded` is an `ImmutableHashSet<EndpointId>` snapshot. `Add` returns a new set;
assigning that set to the caller's variable does not update an existing context,
including one used by asynchronous quota acquisition or shared coalesced work.
Create a new context to use the updated exclusions on the next attempt.

```csharp
using System.Collections.Immutable;

ImmutableHashSet<EndpointId> attempted = ImmutableHashSet<EndpointId>.Empty;
for (int attempt = 0; attempt < 2; attempt++)
{
    // Each call receives a new context with this attempt's immutable snapshot.
    if (!roundRobin.TryAcquire(new() { Excluded = attempted }, out var lease))
        break;
    EndpointId attemptedId = lease.EndpointId;
    using (lease)
    {
        // Run the real operation before reporting its actual outcome.
        // lease.TryRecordObservation(EndpointObservation.Responded);
    }
    attempted = attempted.Add(attemptedId);
}
```

`TryRecordObservation` is an optional-capability helper on `ILoadBalancerLease<T>`;
it returns false when observation is unsupported, disabled, already recorded, or
the lease has been released. Record only a real backend result before release.
The HTTP adapter already records its classified outcomes automatically. Undefined
observation values throw before optional-capability detection, consistently for
built-in and custom leases.

HTTP `ContextFactory` forwards `Excluded` with the request's selection context.
The quota adapter combines it with candidates denied by its own quota checks;
caller-excluded endpoints alone produce `NoEligibleEndpoint`, not `QuotaDenied`.
For coalescing, derive exclusions in the context factory from the shared work key.
All waiters for that key join one physical operation and its selection; exclusions
are not a separate per-waiter routing guarantee. Include routing requirements in
key equality whenever they affect whether work can be shared.

### Capacity, refresh, and drain

`MaxInFlight` limits active leases for one registration. Weight is a policy input, not a capacity limit. Lowering the cap does not cancel existing work. A refresh preserves active counts and drain state for the same ID and equal endpoint value. A different backend starts independently, and old leases retain their original endpoint. An equal replacement instance can restart policy-local scheduling state.

`DrainAsync(id, cancellationToken)` stops new leases for the current registration and waits for existing ones. Cancelling the wait does not cancel the drain or release somebody else's lease. After the registration is idle, call `SetEnabled(id, true)` to resume it. The optional readiness gate still requires it to pass a new probe.

## Choose a policy

All eight built-in policies live in `Wiaoj.LoadBalancing.Policies`. They rank eligible candidates; the pool is responsible for reserving one.

| Policy | Selection and ties |
| --- | --- |
| `RoundRobinPolicy<T>` | Advances a policy-local cursor modulo the eligible count, in pool order. Membership changes can change the rotation. |
| `SmoothWeightedRoundRobinPolicy<T>` | Adds weight to each eligible candidate's score, picks the highest score (first candidate on ties), and subtracts the total eligible weight from the winner. New candidate instances start at zero; existing scores can survive temporary ineligibility. |
| `LeastInFlightPolicy<T>` | Picks the smallest active lease count; a rotating scan start breaks ties. |
| `WeightedLeastInFlightPolicy<T>` | Minimizes `(inFlight + 1) / weight` using integer cross-products, with ordinal endpoint ID as the tie break. |
| `PowerOfTwoChoicesPolicy<T>` | Returns a lone candidate or samples two distinct candidates with `Random.Shared`. The smaller lease count wins, then the smaller ordinal ID. The pool still scans eligibility. |
| `RendezvousHashPolicy<T>` | For a nonblank session key, chooses the largest deterministic hash of key and endpoint ID. |
| `WeightedRendezvousHashPolicy<T>` | For a nonblank key, uses the upper 52 hash bits to compute `U = ((hash >> 12) + 0.5) / 2^52` and minimizes `-ln(U) / weight`. It can choose a different backend from the unweighted policy. |
| `PeakEwmaPolicy<T>` | Minimizes estimated header latency times `(inFlight + 1)`, then ordinal endpoint ID. The configurable no-history estimate defaults to 100 ms. Enable `TrackLatency` to collect header samples. |

```mermaid
flowchart LR
    A["Eligible candidates"] --> B["Round robin: advance cursor"]
    B --> C["Choose cursor modulo candidate count"]
    A --> D["Smooth weighted round robin: add weights to scores"]
    D --> E["Choose largest score, first candidate on ties"]
    E --> F["Subtract total eligible weight from winner"]
```

No built-in policy promises global or tenant fairness. Round robin spreads nominations across a stable eligible set, not completed work; weighted policies target relative preferences among eligible registrations, not exact shares over every short interval. Rendezvous trades even distribution for key affinity and can concentrate hot keys. Two-choice is randomized, and Peak EWMA uses local header-latency observations. To verify fairness, pin membership, weights, and workload first, then separately measure any effects of saturation, health, churn, and unequal request costs.

Both rendezvous policies break ties by ordinal ID. Reordering unchanged candidates does not change the keyed winner. If `SessionKey` is missing or blank, the fallback defaults to round robin. Affinity cannot override drain, capacity, or other eligibility rules.

```mermaid
flowchart TD
    A["Eligible candidates and context"] --> B{"Nonblank session key?"}
    B -->|No| C["Invoke configured fallback"]
    B -->|Yes| D["Hash the key with each candidate ID"]
    D --> E["Rendezvous: choose largest hash"]
    D --> F["Weighted rendezvous: choose smallest exponential score"]
    E --> G["Resolve ties by ordinal ID"]
    F --> G
```

`Preview` on the concrete selector or `ILoadBalancerDiagnostics<T>` is read-only. Weighted least in-flight and Peak EWMA support it. Rendezvous policies support keyed preview and may delegate keyless preview to a capable fallback. Round robin, smooth weighted round robin, least in-flight, and power of two choices do not support it. A selector with a custom filter returns `PreviewUnsupported` without calling the filter.

## Use the HTTP adapter

Configure an absolute HTTP(S) backend base URI without credentials, query, or fragment. Its path is a mount: a backend at `/v1` or `/v1/` receives logical `/users` or `users` at `/v1/users`. A relative reference cannot change the configured origin, and a query-only reference preserves the exact backend path. `HttpClient` resolves its own `BaseAddress` before the adapter sees the request. With no `BaseAddress`, `HttpClient` rejects a relative request with `InvalidOperationException` before selection or sending; an absolute logical URI still works. For a raw relative URI passed directly to the adapter, use `HttpMessageInvoker`.

- `LoadBalancedHttpMessageHandler` uses asynchronous sends only. Synchronous `Send` throws `NotSupportedException` before forwarding. An unsuccessful acquisition throws `HttpRequestException`; invalid backend or relative-origin configuration throws `ArgumentException`.
- Set `LoadBalancedHttpOptions.ContextFactory` to supply selection context from the original request. `TryGetSelectedEndpointId` reads the latest validated selection on that request. The marker is not sent as an HTTP header and does not prove a response arrived. The handler restores the original URI.
- The lease normally ends at response headers. Set `HoldLeaseThroughResponseBody` to hold it through buffering, copying, or reading the body to EOF. Disposing the body or response prevents further reads and releases the lease after any already-started body operation settles. Disposal does not wait for a pending stream factory: if it delivers after closure, the adapter closes the late stream instead of returning it. Custom stream factories must honor cancellation and eventually settle for deferred cleanup and lease release to finish. A failed or canceled body read/copy does not by itself release the lease: a still-usable stream may be resumed, or the caller must dispose it. HEAD, 204, 205, 304, and known zero-length responses do not transfer accounting to the body. Always dispose unread responses.
- Configure the underlying transport separately. For example, disable its automatic redirects if requests must remain with the selected backend. The synchronous adapter path does not retry or start checks; the executor path retries only through an explicit `RetryPolicy`.

### Request flow and cancellation

```mermaid
flowchart TD
    A["Async handler entry: clear prior selected endpoint marker"] --> B{"Caller already canceled?"}
    B -->|Yes| C["Cancel without calling context, policy, or transport"]
    B -->|No| D["Evaluate optional context, then try to acquire"]
    D -->|No eligible backend| E["HttpRequestException unless caller cancellation wins"]
    D -->|Lease| F{"Cancellation before send?"}
    F -->|Yes| G["Release lease and restore original URI"]
    F -->|No| H["Send to configured backend"]
    H --> I["Release at headers or transfer ownership to body"]
    I --> J["Completion, error, cancellation, or disposal ends ownership"]
```

**Text equivalent:** A pre-canceled invocation clears a previous diagnostic selection but invokes no callback, selector, or transport. A cancellation observed after acquisition and before sending releases the lease without forwarding. An HTTP response either releases at headers or carries the lease with its body. A request canceled after dispatch might already have reached the backend.

Cancellation checks are cooperative boundaries, not an atomic guarantee against an overlapping transport start. A handler records the selected identifier only for a validated route; the marker is local, never a receipt, and may describe a request canceled after selection. Use a new request per real operation. Do not retry a non-idempotent operation just because local cancellation happened or no response was observed. The transport or caller must own the actual deadline and retry decision.


### Passive health and latency

`EndpointPoolOptions.PassiveHealth` opts into cooldown after a failure streak. A recorded response resets the streak; a gap of at least `FailureWindow` breaks it. After cooldown and once idle, one normal request can test recovery. Another classified failure restarts cooldown.

The HTTP adapter records statuses below 500 as a response, including **429**. It preserves `Retry-After` and does not open a passive cooldown for 429. It classifies 502, 503, 504 and identified connection errors as backend failures; other 5xx responses and canceled attempts are not observations. If `TrackLatency` is enabled, successful observations sample response-header latency, not body duration. Earlier peaks decay toward the latest sample with the configured half-life. The pool's `TimeProvider` controls health/latency; the selector's `TimeProvider` controls elapsed lease timing.

## Warm up a backend with slow start

Slow start is off by default. Set `EndpointPoolOptions.SlowStart` on a pool used by `SmoothWeightedRoundRobinPolicy<T>` or `WeightedLeastInFlightPolicy<T>`. Its duration must be positive and no longer than one day; its initial `Wiaoj.Primitives.Percentage` must be greater than 0% and at most 100%. `Percentage.FromInt(25)` starts a backend at one quarter of its configured weight, not at 25% of all requests. The pool clock advances the effective weight linearly to its configured value. Internal fractional weights let a configured weight of one also warm up; public `Weight` still reports the configured value.

```csharp
using Wiaoj.Primitives;

services.AddLoadBalancing(builder => {
    builder.AddKeyedPool("images", definitions, _ => new SmoothWeightedRoundRobinPolicy<string>(),
        configure: options => options.Pool = new() { SlowStart = new(TimeSpan.FromSeconds(10), initialWeight: Percentage.FromInt(25)) });
});
```

The same options work with an unkeyed `AddPool` or a manually constructed `EndpointPool<T>`. Weighted Least In Flight uses the same effective weight for selection and side-effect-free preview. Smooth Weighted Round Robin still does not support preview. Other policies, including weighted rendezvous, continue to use their ordinary behavior; a shared pool can have both supporting and non-supporting selectors. A generic policy wrapper cannot make a policy use weights, and substituting candidate objects would break the pool’s identity/ownership checks. The pool supplies effective weights only to policies designed for them. Slow start neither opens eligibility nor limits absolute load, so one eligible backend can still receive all requests. Use `MaxInFlight` for a separate concurrency cap. The library adds no warm-up timer, probes or retries.

```mermaid
flowchart LR
    A["New, replaced, or re-enabled backend"] --> B{"Existing rules admit it?"}
    B -- No --> C["Disabled, draining, unready, or cooling"]
    C -- "Readiness / administrative recovery" --> B
    B -- "Normal eligibility" --> D["Start at initial relative weight"]
    B -- "Passive recovery pending" --> E["One recovery lease at a time"]
    E -- "Successful response observation" --> D
    D --> F["Linear ramp on pool clock"]
    F --> G["Configured weight"]
    E -- "Backend failure" --> C
    D -- "Admission lost" --> C
    G -- "Admission lost" --> C
```

An equal registration refresh, a repeated successful readiness check, and temporary capacity saturation do not reset the ramp. Endpoint equality defines reuse of the same registration and its readiness evidence; include probe-relevant backend identity in equality if using a custom endpoint type. A genuinely different endpoint or a removed-and-readded registration needs a fresh probe. If active readiness is required, a backend starts warming only after it becomes ready. With passive cooldown, the existing single recovery lease uses the initial weight; warm-up starts on its successful response observation rather than when the cooldown clock expires. Disabling, draining, losing readiness, or re-entering cooldown ends that phase. A later eligibility transition starts a new one.

Run `dotnet run --project samples/Wiaoj.Samples.LoadBalancing -- slow-start` and step through [SlowStartDemo.cs](../../samples/Wiaoj.Samples.LoadBalancing/SlowStartDemo.cs). It uses two keyed pools, local fake endpoint values, and a manual clock without making network requests.

## Register with dependency injection

Registration is optional and lives in the main package. The application supplies a DI provider. Import `Microsoft.Extensions.DependencyInjection` for `AddLoadBalancing` and `Wiaoj.LoadBalancing` for the builder extensions. `AddLoadBalancing(configure)` invokes a callback once and returns the original collection. Call `AddPool` and, optionally, `AddCoalescingExecutor` on the builder. To customize a pool registration, pass a configuration callback and assign its `Pool` and/or `Selector` property to the corresponding options object. Unassigned properties retain their defaults. The callback runs only for a new registration, not a complete repeat, and its settings are captured before provider activation. An empty callback adds no services. Conflict checks apply per registration; the callback does not roll back earlier successful registrations. This registration and the complete provider example are in [DependencyInjectionDemo.cs](../../samples/Wiaoj.Samples.LoadBalancing/DependencyInjectionDemo.cs):

```csharp
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.LoadBalancing;
using Wiaoj.LoadBalancing.Policies;

services.AddLoadBalancing(loadBalancing => {
    loadBalancing.AddPool<string>(
        [new(primary, "worker-a"), new(secondary, "worker-b")],
        _ => new RoundRobinPolicy<string>());
});
```

```mermaid
flowchart LR
    A["Explicit AddLoadBalancing callback"] --> B["One pool per provider and endpoint type"]
    C["IEndpointPool manages registrations"] --> B
    D["ILoadBalancer selects and acquires"] --> B
    E["Optional provider-owned coalescing executor"] --> D
```

Inject `IEndpointPool<T>` for management and `ILoadBalancer<T>` for selection. The concrete pool is also available for explicit composition. Repeating a complete package registration is a no-op: the first configuration, operation, and singleton lifetimes win. Partial or competing unkeyed closed registrations throw before any descriptors are added. Keyed services and open-generic fallbacks can coexist; the package guarantees its single unkeyed closed resolution, not the contents of service enumerations. Do not append competing registrations afterwards. Pool registration starts no readiness monitor and adds no HTTP handler. Add the HealthChecks monitor extension explicitly for host-managed readiness. For an executor, explicitly use `AddCoalescingExecutor` and inject `ICoalescingExecutor<TKey, TResult>`. Dispose the provider asynchronously when it owns an executor.

The definition overloads of `AddPool` and `AddKeyedPool` snapshot an enumerable at registration. Use the `sp => ...` overload if initial definitions need DI services: it snapshots the returned sequence when the pool singleton is first resolved. Explicit pool and selector settings are still captured at registration. The policy factory already receives the provider.

To report the backend outcome from coalesced work, use the `sp => (lease, key, token) => ...` overload of `AddCoalescingExecutor` or `AddKeyedCoalescingExecutor`. The provider-owned singleton resolves the operation factory once on activation. The operation borrows the lease for its duration; do not dispose or retain it. Complete and buffer any result that cannot safely be shared between callers. All DI executor registrations use a registered unkeyed `TimeProvider` for coalesced deadlines, or `TimeProvider.System` if none is registered; this does not change the pool or selector clock.

Use explicit generic arguments with a nested operation lambda so C# can determine the work key, endpoint, and result types:

```csharp
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.LoadBalancing;
using Wiaoj.LoadBalancing.Policies;

var services = new ServiceCollection();
services.AddSingleton(new BackendCatalog(new Uri("https://backend.example/")));
services.AddHttpClient("backend");
services.AddLoadBalancing(builder => {
    builder.AddPool<Uri>(
        sp => [new(EndpointId.From("primary"), sp.GetRequiredService<BackendCatalog>().Primary)],
        _ => new RoundRobinPolicy<Uri>(),
        settings => settings.Pool = new() { TrackLatency = true });
    builder.AddCoalescingExecutor<string, Uri, string>(sp => {
        var clients = sp.GetRequiredService<IHttpClientFactory>();
        return async (lease, key, token) => {
            using var client = clients.CreateClient("backend");
            string body = await client.GetStringAsync(new Uri(lease.Endpoint, key), token);
            lease.TryRecordObservation(EndpointObservation.Responded);
            return body;
        };
    }, maxConcurrentKeys: 32, timeout: TimeSpan.FromSeconds(10),
        contextFactory: key => new() { SessionKey = key });
});

await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
var executor = provider.GetRequiredService<ICoalescingExecutor<string, string>>();
var result = await executor.ExecuteAsync("catalog/items");
if (result.Status == CoalescingStatus.Succeeded)
    Console.WriteLine(result.Value);

sealed record BackendCatalog(Uri Primary);
```

Both factories receive the root provider, including when first resolved through a scope. Capture only services and data safe for a singleton's lifetime; create and dispose a scope inside each operation if it needs scoped services. The context factory runs once for each new shared operation, so its context must remain valid until that operation settles and must not borrow request-owned state. Include all result and authorization inputs in the work key. The operation above buffers the body before returning and disposes its client; the executor alone releases the borrowed lease after the operation settles.

When a caller needs the reason from the **same acquisition attempt**, inject the
optional `ILoadBalancerDiagnostics<T>` interface. Both DI contracts resolve the
same selector and use the same pool, including for keyed registrations. Existing
implementations can continue implementing only `ILoadBalancer<T>`.

```csharp
var diagnostics = provider.GetRequiredService<ILoadBalancerDiagnostics<Uri>>();
// Keyed alternative: provider.GetRequiredKeyedService<ILoadBalancerDiagnostics<Uri>>("orders")
if (!diagnostics.TryAcquire(default, out var lease, out var decision))
{
    Console.WriteLine(decision.Reason);
    return;
}

using (lease)
{
    // Only this successful attempt owns a backend lease.
    Console.WriteLine(lease.EndpointId);
}
```

`diagnostics.Preview(default)` is a separate observation without a reservation.
It is not a way to recover the reason from an earlier attempt.

`NoBackends` means the pool is empty. `NoEligibleBackends` means registrations
exist but none can be selected. `decision.Excluded` reports how many current
registrations matched `context.Excluded`, so a caller can distinguish deliberate
exclusion from capacity, health, administrative or filter rejections. It is also
available in supported preview. Caller exclusions are counted first, once per
registration; unknown IDs and the quota adapter's internal fallback exclusions
are not included in this count.

### Separate pools with keyed DI

Supply a DI service key when multiple pool/selector pairs use the same endpoint type. The key can be a string, an enum member such as `PoolKey.Orders`, or another non-null object with stable equality.

```csharp
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.LoadBalancing;
using Wiaoj.LoadBalancing.Policies;

services.AddLoadBalancing(loadBalancing => {
    loadBalancing.AddKeyedPool<string>("orders",
        [new(EndpointId.From("worker"), "orders-worker")], _ => new RoundRobinPolicy<string>());
    loadBalancing.AddKeyedPool<string>("payments",
        [new(EndpointId.From("worker"), "payments-worker")], _ => new RoundRobinPolicy<string>());
});

var ordersPool = provider.GetRequiredKeyedService<IEndpointPool<string>>("orders");
var ordersSelector = provider.GetRequiredKeyedService<ILoadBalancer<string>>("orders");
```

Each key has its own pool and lease counts. The same key follows .NET DI key equality and retains the first complete registration; a partial or competing closed registration fails before the collection changes. Use a stable, non-null key, not KeyedService.AnyKey. Keyed registration does not replace unkeyed registration or start readiness. Keys select DI services; they do not enforce authorization or tenant isolation.

To use `AddKeyedCoalescingExecutor`, register exactly one closed keyed selector of the endpoint type at the same DI key first. An unkeyed selector, wildcard, or open-generic fallback does not meet that requirement. Resolve the executor at the same DI key; its execution `TKey` still describes equivalent in-flight work and is separate from the DI key. When a policy needs selection context, pass an explicit non-null `contextFactory` from the work key; otherwise selection uses the default context. DI executors measure their timeout using the registered unkeyed `TimeProvider`, or the system clock when none is registered.

## Share in-flight work by key

The optional `CoalescingExecutor<TKey, TEndpoint, TResult>` uses an existing selector. You configure one delegate, a maximum number of active distinct keys, and a timeout. It does not change `ILoadBalancer<T>` and is not specific to HTTP or any other protocol.

```mermaid
flowchart TD
    A["ExecuteAsync with a typed key"] --> B{"Key already active?"}
    B -->|Yes| C["Join its existing outcome without a new lease"]
    B -->|No| D{"Distinct-key capacity available?"}
    D -->|No| E["Return CapacityReached"]
    D -->|Yes| F["Start independent work and try to acquire one lease"]
    F --> G{"Endpoint available?"}
    G -->|No| H["Publish NoEligibleEndpoint and remove key"]
    G -->|Yes| I["Run configured operation against selected endpoint"]
    I --> J["Release lease and publish the shared outcome"]
    J --> K["Next call for this key creates fresh work"]
```

- Key equality must represent equivalent work, including tenant and authorization scope where relevant. Keys should be immutable and bounded in size, with pure, nonblocking, nonthrowing equality/hash behavior. Only share values safe for every waiter. A disposable stream or per-request response object is not a share-safe result.
- Existing keys may be joined even at capacity. New keys return `CapacityReached` when the active-key limit is full. `NoEligibleEndpoint` means no endpoint was reserved and the operation did not run. `Succeeded` may wrap `null` if `TResult` allows it. Check `Status` before reading `Value`. The executor does not bound waiter count or result size, cache completed work, or automatically retry.
- A caller token cancels that caller's wait only. Owner timeout and shutdown request cooperative cancellation but leave the lease held until the operation exits. If it ignores cancellation and returns later, the value is discarded: pending waiters get `TimeoutException` or cancellation for shutdown. Shutdown wins when both are signaled before settlement; normal operation exceptions are shared.
- `DisposeAsync` closes admission and waits for outstanding work. It cannot kill a delegate that never returns; never await the executor's own disposal or recursively await the same key from inside the operation.

[CoalescingDemo.cs](../../samples/Wiaoj.Samples.LoadBalancing/CoalescingDemo.cs) uses separate in-process gates to make the join and independent execution visible in a debugger.

## Require active readiness when needed

Opt in with `EndpointPoolOptions.RequireActiveReadiness = true`. Explicitly run `EndpointReadinessMonitor<T>.RunAsync` with the application shutdown token, or register a [host-managed monitor](Wiaoj.LoadBalancing.HealthChecks/README.md#host-managed-http-readiness) with `AddHttpEndpointReadinessMonitor` (URI pools) or `AddEndpointReadinessMonitor<T>` (application probes). Each has a keyed equivalent; registration alone does not start I/O. The host starts the loop without waiting for the first ready result and requests cancellation on shutdown. The core pool has no probe I/O or timers. The monitor checks configured backends sequentially, applies an individual timeout to each probe, and waits the configured interval after each round. Only one monitor runs per pool. A custom probe must honor cancellation; cancel and await the monitor before disposing the probe. The timeout requests cancellation through a timer; it is not a hard wall-clock deadline. A probe that ignores cancellation still owns its turn until it exits, even if the host requests shutdown. The monitor cannot terminate or detach it, and a permanently hung delegate stalls that pool's readiness rounds. Transient or configuration exceptions affect that backend only; subsequent probes continue after it returns. An optional monitor logger reports only a bounded reason, not exception text or backend addresses.

```mermaid
flowchart TD
    A["New, re-enabled, or cooldown-invalidated backend"] --> B["Unready while waiting for a fresh probe"]
    B --> C["Caller explicitly runs readiness monitor"]
    C --> D{"Probe succeeds for current registration?"}
    D -->|False or isolated probe failure| B
    D -->|Yes| E["Ready for normal eligibility checks"]
    E --> F["Disable, drain, passive cooldown, or monitor stop invalidates readiness"]
    F --> B
```

**Text equivalent:** Active readiness starts unready. A successful result for the current registration permits ordinary eligibility checks. A false or isolated failing result keeps that backend unready; disable, drain, cooldown, and shutdown invalidate readiness. A stale probe cannot revive a previous registration. A round visits only the registrations captured at its start; refreshes do not skip unchanged siblings, and newly added or replaced registrations wait for the next round.

`HttpEndpointReadinessProbe` checks one configured origin-root path, such as `/ready`, on each configured HTTP(S) backend. It accepts only 2xx, uses no redirects, proxies, cookies, or request credentials, and is not the HTTP request adapter. Use only operator-configured backends. Disable, drain, and passive cooldown still take priority. After a cooldown, a fresh successful probe is required before a normal request can test passive recovery; a successful probe is not proof that application traffic will succeed, and it does not clear the passive failure streak. Stopping the monitor clears readiness. The console example uses a fake callback, not the HTTP probe.

See [synchronization and benchmark results](synchronization.md) for the active synchronization design and earlier experiments.

## Two owned backends: opt-in integration recipe

Run the [executable pilot](../../tests/LoadBalancing/Wiaoj.LoadBalancing.Tests.Integration/Configuration/TwoBackendPilotTests.cs) from the repository root. It starts exactly two Kestrel backends on ephemeral IPv4 loopback ports and needs no production data, network credentials, or external services:

```powershell
dotnet test --project tests/LoadBalancing/Wiaoj.LoadBalancing.Tests.Integration/Wiaoj.LoadBalancing.Tests.Integration.csproj -c Release -- --filter-method '*TwoOwnedBackendsShareTransportPolicyAndDistinguishQuotaFromNoRoute'
```

The pilot uses the ordinary selector through the existing quota adapter, **not** a second balancing engine or a quota-aware mode in the HTTP handler. The following is the essential registration from the executable test; `firstAddress` and `secondAddress` are the two started fixture URIs. Imports also include `System.Net`, `Microsoft.Extensions.DependencyInjection`, `Wiaoj.Net`, `Wiaoj.LoadBalancing`, `Wiaoj.LoadBalancing.Policies` and `Wiaoj.LoadBalancing.RateLimiting`.

```csharp
services.AddLoadBalancing(lb => {
    lb.AddPool<Uri>([
        new(EndpointId.From("first"), firstAddress),
        new(EndpointId.From("second"), secondAddress)
    ], _ => new RoundRobinPolicy<Uri>());
    lb.AddEndpointRateLimiting<Uri>(1, TimeSpan.FromHours(1));
});

services.AddHttpClient("owned-pilot", client => client.Timeout = Timeout.InfiniteTimeSpan)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler {
        UseProxy = false, UseCookies = false, AllowAutoRedirect = false
    })
    .AddOutboundNetworkPolicy(OutboundNetworkPolicy.PublicOnly with {
        AllowedScopes = new HashSet<IPAddressScope>(),
        AllowedNetworks = [IPNetwork.Parse("127.0.0.1/32")],
        AllowedPorts = new HashSet<int> { firstAddress.Port, secondAddress.Port }
    });
```

Resolve `IEndpointRateLimitedLoadBalancer<Uri>`, call `AcquireAsync(default, cancellationToken)`, and hold the returned lease through a single buffered HTTP send. With no lease, branch on the result before calling the transport. In the test the expected sequence is two successful responses (one from each backend), local 429 with positive Retry-After advice when quota is exhausted, and 503 without advice once both are disabled. Local rejections issue **zero** backend requests. This mapping is the pilot's host policy, not a library-wide status contract. The unwrapped HTTP handler's no-route result is a local `HttpRequestException`, and one upstream 429 is a distinct actual backend response.

- **Wiaoj.Net** restricts the explicitly registered named transport to the approved loopback address and ports. This is an example for disposable fixture backends, not a general production allowlist. Give production transports an independently reviewed egress policy and explicit proxy/redirect/TLS settings. The selection handler's URI checks are not network authorization. The built-in readiness probe owns a separate client; the named transport policy does **not** automatically apply to its traffic.
- **Wiaoj.Http** supplies `RetryAfter.ToDeltaSeconds` for composing typed advice and `RetryAfter.GetDelay` for reading it. It does not retry. The pilot forwards the test runner's cancellation token; an application must choose its own finite outer deadline even when the underlying client timeout is intentionally infinite.
- **RateLimiting** spends one permit per admitted operation and owns quota, not backend health. Lease disposal returns in-flight capacity, not the quota permit. **Resilience** is opt-in host policy for deadlines, retries and application fallback, with idempotency and unknown-send outcomes explicitly considered. No pilot retry, Resilience dependency, or default transport change is introduced.


## Benchmarks

[The BenchmarkDotNet project](../../benchmarks/Wiaoj.Benchmarks.LoadBalancing) measures in-memory lease acquisition and disposal against 8 or 64 synthetic backends. It covers round robin, smooth weighted round robin, and power of two choices. It is part of the solution but runs separately from `dotnet test`. It does not exercise HTTP or check performance thresholds. The pinned 0.15.8 toolchain runs in the host .NET 11 process because its generated-project toolchain does not recognize .NET 11. Compare runs using the same toolchain and settings.

From the solution directory, use a Release build and choose a job:

```powershell
# Quick smoke check; do not use the timings as performance evidence.
dotnet run --project benchmarks/Wiaoj.Benchmarks.LoadBalancing -c Release -- --job Dry --filter '*WorkerLeaseBenchmarks*'

# Short single-worker run, including allocation statistics.
dotnet run --project benchmarks/Wiaoj.Benchmarks.LoadBalancing -c Release -- --job Short --filter '*SingleWorkerLeaseBenchmarks*'

# Short run with six dedicated workers sharing one selector.
dotnet run --project benchmarks/Wiaoj.Benchmarks.LoadBalancing -c Release -- --job Short --filter '*SixWorkerLeaseBenchmarks*'
```

One reported operation is one successful acquisition and disposal. The six-worker result divides elapsed batch time by all completed operations; it includes batch coordination and is not per-request latency. Worker threads are reused between batches. Allocation reporting is enabled only for the single-worker benchmark, where lease work runs on the benchmark's calling thread. [BenchmarkDotNet 0.15.8 uses process-wide allocated bytes on modern .NET](https://github.com/dotnet/BenchmarkDotNet/blob/v0.15.8/src/BenchmarkDotNet/Engines/GcStats.cs#L125-L143); it does not separately attribute allocations to the six workers. The parallel benchmark does not report bytes per operation.

## Run focused tests

Unit tests cover selection, ownership, and configuration. Integration tests cover routing, lifecycle, readiness, and DI; shared HTTP fixtures use ephemeral loopback ports and require no external service. The readiness cases are in their own folder and retain the Lifecycle test category.

| Layer | Current evidence and responsibility |
| --- | --- |
| Unit | [Concurrent publication](../../tests/LoadBalancing/Wiaoj.LoadBalancing.Tests.Unit/Acquisition/ConcurrentPublicationTests.cs), policy fairness/invariants, ownership and configuration. Keep state-machine races deterministic with gates and fake clocks. |
| Integration | [Readiness](../../tests/LoadBalancing/Wiaoj.LoadBalancing.Tests.Integration/Readiness/ActiveReadinessTests.cs), [HTTP cancellation](../../tests/LoadBalancing/Wiaoj.LoadBalancing.Tests.Integration/Lifecycle/HttpCancellationTests.cs), [body ownership](../../tests/LoadBalancing/Wiaoj.LoadBalancing.Tests.Integration/Lifecycle/ResponseBodyLeaseTests.cs), DI and the real two-backend pilot. Use actual ephemeral loopback only where transport behavior matters. |
| Opt-in, not in normal CI | The [chaos scenario](../../tests/LoadBalancing/Wiaoj.LoadBalancing.Tests.Chaos/README.md) covers a deterministic drain/replacement/recovery schedule on owned loopback. The [GET resilience pilot](../../tests/LoadBalancing/Wiaoj.LoadBalancing.Tests.ResiliencePilot/README.md) demonstrates caller-owned retry/deadline policy. The [Linux container lifecycle suite](../../tests/LoadBalancing/Wiaoj.LoadBalancing.Tests.ContainerChaos/README.md) tests drain and restart against owned Docker backends. Use each suite's explicit project entry point. |
| Readiness timing | [Serial readiness experiment](../../benchmarks/Wiaoj.Benchmarks.LoadBalancing.Readiness/README.md): synthetic probes, virtual and wall-clock observations, no CI performance threshold. |
| Performance | Standalone synthetic BDN workloads above; not functional test thresholds or an end-to-end latency/load certification. |

The [Ubuntu](https://github.com/wiaoj/libraries/actions/runs/47431282809/job/145384923930) and [Windows](https://github.com/wiaoj/libraries/actions/runs/47431282809/job/145384924270) standalone jobs at commit `2a16cb28a0583a0f986f46f64bc84ed2e3eadbf5` each passed **177 tests, zero failures or skips**, and packed and consumed five local candidates with SDK 11.0.100 in the former incubation layout, outside the repo with a fresh NuGet cache. This evidence belongs to Load Balancing, not the broader repository regression or unrelated package tests. To reproduce packaging after the Release build, run the [package smoke script](../../.github/package-smoke/load-balancing/Test-Packages.ps1) with an explicitly chosen scratch directory outside the repository. The script packs the Load Balancing candidates and their complete first-party source package graph at one scratch version. It validates their package identities, dependency versions and the Load Balancing READMEs/binaries before restoring and running consumers outside the repository. A published Wiaoj package cannot replace a local candidate. It does not publish anything. Dedicated CI compiles the sample and benchmark projects, but does not run throughput benchmarks.

The script also runs the adapter-isolation consumption matrix. `-Profiles` accepts `core`, each adapter alone, or `all`:

| Profile | Direct package references | Result (2026-12-21, SDK 11.0.100) |
| --- | --- | --- |
| `core` | `Wiaoj.LoadBalancing` | Pass |
| `healthchecks` | core + `Wiaoj.LoadBalancing.HealthChecks` | Pass |
| `http` | core + `Wiaoj.LoadBalancing.Http` | Pass |
| `ratelimiting` | core + `Wiaoj.LoadBalancing.RateLimiting` | Pass |
| `all` | core + all three adapters | Pass |

Prerequisites: a Release pack of the candidate graph, the pinned SDK, network access for third-party NuGet packages, and a scratch directory outside the repository. The matrix proves that each package restores and runs without the other adapters; it does not publish the packages or change release eligibility.

```powershell
./.github/package-smoke/load-balancing/Test-Packages.ps1 -ScratchDirectory $env:TEMP `
    -Profiles core,healthchecks,http,ratelimiting,all
```


The three regular suites (unit, integration, fixture unit) are in both the [main test filter](../../.github/test-filters/all-tests.slnf) and the [focused filter](../../.github/test-filters/load-balancing.slnf). Use the focused filter for this family without running unrelated suites.

```powershell
dotnet test --project tests/LoadBalancing/Wiaoj.LoadBalancing.Tests.Integration/Wiaoj.LoadBalancing.Tests.Integration.csproj -c Release -- --filter-trait Category=Routing
```

## Observe load balancing

The library does not configure an exporter or open a network connection. Provide an `ILoggerFactory` in DI to enable Core's structured logs for registered pools and executors. The HTTP handler also has an overload accepting an `ILoggerFactory`. Without a factory those paths use a no-op logger. Subscribe to `Wiaoj.LoadBalancing` for the Core meter and activity source and to `Wiaoj.LoadBalancing.Http` for the HTTP meter. The host owns sampling, filtering, batching, and exporter lifetime.

| Event ID | Category | Level | Bounded fields |
| --- | --- | --- | --- |
| 2100 | [`Wiaoj.LoadBalancing`](Wiaoj.LoadBalancing/README.md) | Debug | Selection reason, eligible count and caller-excluded count. Preview does not emit attempts. |
| 2101 | [`Wiaoj.LoadBalancing`](Wiaoj.LoadBalancing/README.md) | Information | Effective configuration change, enable/disable, drain start, readiness established, cooldown recovery, or warm-up start. Equivalent refresh publishes its snapshot without a transition. |
| 2102 | [`Wiaoj.LoadBalancing`](Wiaoj.LoadBalancing/README.md) | Warning | Ready → unready or entry into cooldown. Initial unready and repeated rejections do not warn. |
| 2103 | [`Wiaoj.LoadBalancing`](Wiaoj.LoadBalancing/README.md) | Debug | Owner start, join, capacity, caller cancellation, success, no backend, deadline, shutdown, operation cancellation or fault. |
| 2104 | [`Wiaoj.LoadBalancing.Http`](Wiaoj.LoadBalancing.Http/README.md) | Debug | Response, 429, backend failure, unobserved response, cancellation, denial, or local failure. |
| 1 | Optional readiness monitor logger | Warning | First configuration/unexpected probe failure of each reason per monitor run; no original exception. |
| 2105 | [`Wiaoj.LoadBalancing`](Wiaoj.LoadBalancing/README.md) | Error | Unexpected invalid index from an internally indexed built-in policy; no external details. |
| 2106 | [`Wiaoj.LoadBalancing`](Wiaoj.LoadBalancing/README.md) | Debug | Selection fault phase: filter, policy or selection. |
| 2107 | [`Wiaoj.LoadBalancing`](Wiaoj.LoadBalancing/README.md) | Debug | Final quota outcome, selection attempts, quota denials, presence of retry advice. |
| 2110 | Optional readiness monitor logger | Debug | Timeout/transient probe failure, or repeated configuration/unexpected failure. |
| 2111 / 2112 | Optional readiness monitor logger | Information | Monitor acquired its session / finished session cleanup; bounded stop reason. |
| 2113 | Optional readiness monitor logger | Debug | One completed round: probed, ready, not ready, timeout, transient, configuration, unexpected and discarded counts. |

Expected absence of a backend, upstream failures, timeouts, and cancellation are not library errors. Caller exceptions still reach the caller; library logs do not include the exception object or its raw message.

| Instrument (prefix `wiaoj.load_balancing.`) | Type / unit | Attributes |
| --- | --- | --- |
| `selection.attempts` | Counter / attempts | `reason`: fixed selection outcome, or Faulted for an exception during selection |
| `selection.exclusions` | Counter / endpoints | `reason`: disabled, draining, saturated, cooling, unready, filtered, caller |
| `leases.active` | Gauge / leases | None; process-wide held library leases |
| `leases.events` | Counter / leases | `event`: reserved or released, once per lease |
| `leases.duration` | Histogram / seconds | None; lease acquisition to release (including body lifetime only when configured) |
| `endpoint.transitions` | Counter / transitions | `transition`: the same fixed state changes listed above |
| `coalescing.events` | Counter / events | `event`: the same fixed shared-work outcomes listed above |
| `http.attempts` | Counter / attempts | `outcome`: the same fixed HTTP outcomes listed above |

`load_balancing.select` is an internal decision span. Only the coalescing owner creates a `load_balancing.coalesced_work` span, and its selection is a child. Joining produces no additional backend attempt or span; a join log follows the caller's ambient context. The HTTP adapter does not duplicate the host's outbound HTTP span. Logs inherit trace and span identifiers when present. The library does not put endpoint IDs, URIs, query/body text, DI keys, work keys, tenant IDs, or credentials in its diagnostic events.

Selection spans expose numeric `eligible`, `excluded`, `disabled`, `draining`,
`saturated`, `cooling`, `unready` and `filtered` counts under `load_balancing.*`;
debug event 2100 includes eligible and caller-excluded counts. A thrown selection
callback records `outcome=Faulted`, a fixed `failure_phase` and Error span status.
The `caller` exclusion metric counts matching registrations per real selection
attempt. Preview returns diagnostics without emitting selection telemetry.

`load_balancing.quota.acquire` is one Internal span for the complete quota call;
its individual selection spans are children. It reports fixed `outcome`, numeric
`selection_attempts` / `quota_denials`, `has_retry_after` and optional
`retry_after_seconds` fields under `load_balancing.*`. Quota rejection and normal
cancellation leave status Unset; an unexpected thrown failure records Error.

Coalesced owners record a fixed `failure_phase` (`context_factory`, `acquire` or
`operation`) on faults or cancellation, plus `cancellation_reason` (`shutdown`,
`deadline` or `operation`) when applicable. `OperationCanceled` differs from
host `Stopped`; both preserve the caller's existing cancellation result. Actual
faults have Error span status without an Error log. Shutdown and timeout spans
end only after the physical work releases its lease, even if it ignores
cancellation. All detail preparation is gated by `IsAllDataRequested`; log and
metric emission remain independent of that sampling decision.

### Verify local OTLP on Windows

The debugger-first [TelemetryDemo.cs](../../samples/Wiaoj.Samples.LoadBalancing/TelemetryDemo.cs) uses an in-process synthetic HTTP backend. The default example and `telemetry` scenario export nothing. Only `telemetry-otlp` starts all three OpenTelemetry exporters, pinned to `127.0.0.1:14318` over OTLP HTTP/protobuf, with no credentials, proxies, or redirects. Running enabled with no receiver leaves the same routing and lease outcomes; it does not prove delivery.

```powershell
dotnet build samples/Wiaoj.Samples.LoadBalancing -c Release
dotnet run --project samples/Wiaoj.Samples.LoadBalancing -c Release --no-build -- telemetry

# After unpacking the verified official Collector executable into a scratch directory:
./samples/Wiaoj.Samples.LoadBalancing/Telemetry/Verify-LoopbackCollector.ps1 -CollectorExe C:\path\to\otelcol.exe
```

Use the official [Collector v0.148.0 Windows amd64 archive and published digest](https://github.com/open-telemetry/opentelemetry-collector-releases/releases/expanded_assets/v0.148.0): `otelcol_0.148.0_windows_amd64.tar.gz`, SHA-256 `0f2bc858339635d87ec3c2ee9ee3880ddc2933c509445383efb002aa03ec0655`. Check the archive with `Get-FileHash -Algorithm SHA256` before extracting it. No service installation is needed. The script uses the explicit executable, binds only its loopback receiver through the included configuration, saves synthetic output in a unique temporary directory, and stops only its own Collector. It verifies all three signals, a log-to-span link, warning and recovery, five reservations and releases, and a gauge of one held lease followed by zero. Do not use the detailed debug exporter configuration for production data.
