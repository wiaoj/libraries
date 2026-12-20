# #598: safe runtime updates for named and typed policies

**Decision: no runtime update surface in this round.** Named and typed policies are
resolved once per service provider and then cached for the provider's lifetime.
Composite pipeline registration is a startup boundary: provider choice, policy
names/types, shared keys and budget identities are host-lifecycle decisions.
Changing them means a host/provider restart. There is no last-known-good
activation, generation rollback or in-place policy swap today.

This document inventories what exists, separates parameters that could in
principle change from identities that cannot, and records what a future update
mechanism would have to guarantee before it is exposed.

## Inventory: factories, caches and lifetimes

All registrations below are made by `AddWiaojResilience` and the package
builder extensions. "Singleton" means one instance per `IServiceProvider`.

| Component | Lifetime | Cache / state | Configuration captured | Observable effect of a later change |
| --- | --- | --- | --- | --- |
| `ResilienceOptions` | singleton options snapshot (`IOptions`) | policy/default/timeout dictionaries, fail-open options | copied into factories on construction | editing the dictionaries after the provider is built is not observed |
| `DefaultCircuitBreakerFactory` (`ICircuitBreakerFactory`) | singleton | `ConcurrentDictionary<string, Lazy<ICircuitBreaker>>`, one `Lazy` default | `IOptions<ResilienceOptions>.Value` read in the constructor | a breaker already handed out keeps its policy; a new name can still resolve, an existing name never re-resolves |
| `TypedCircuitBreakerWrapper<TPolicy>` (`ICircuitBreaker<>`) | transient wrapper | per-instance `Lazy`, delegating to the singleton factory cache | policy name = `typeof(TPolicy).Name` | a new wrapper resolves the same cached breaker |
| `ConsecutiveFailuresCircuitBreaker` / `SamplingWindowCircuitBreaker` | created by a policy factory | holds the supplied options instance; distributed trip/probe counters | `KeyPrefix`, thresholds, windows, break duration | state is keyed by `KeyPrefix` + operation key; changing either starts a different circuit identity |
| `DefaultTimeoutStrategyFactory` (`ITimeoutStrategyFactory`) | singleton | `ConcurrentDictionary<string, Lazy<ITimeoutStrategy>>`, `""` reserved for the default | `IOptions<ResilienceOptions>.Value` | named/default timeout instances are cached for the provider |
| `TypedTimeoutStrategyWrapper<TPolicy>` (`ITimeoutStrategy<>`) | transient wrapper | per-instance `Lazy` | policy name | resolves through the singleton factory cache |
| `DefaultRetryStrategyFactory` (`IRetryStrategyFactory`) | singleton | `ConcurrentDictionary` of strategies by name and by type, one `Lazy` default | `IOptions<RetryResilienceOptions>.Value` | strategies are cached for the provider; `RetryStrategy` deep-clones options at construction |
| `TypedRetryStrategyWrapper<TPolicy>` (`IRetryStrategy<>`) | singleton | per-instance inner strategy | policy type | same cached strategy per provider |
| `DefaultResiliencePipelineFactory` (`IResiliencePipelineFactory`) | singleton | `ConcurrentDictionary` of `Lazy<IResiliencePipeline>` by name and type, one `Lazy` default | `IOptions<PipelineResilienceOptions>.Value` | a pipeline is built once per name/type; failed builds are evicted, successful ones never are |
| `TypedResiliencePipelineWrapper<TPolicy>` (`IResiliencePipeline<>`) | singleton | wraps the factory result | policy type | same pipeline per provider |
| `HttpResilienceDelegatingHandler` and its middleware chain | owned by `HttpClientFactory` handler lifetime | per-handler closure over cloned `HttpRetryOptions` | options cloned when the handler is constructed | a rotated handler can observe a mutated source options object and produce a second, mixed configuration generation |
| `IRetryBudget` | caller-owned object | shared by explicit reference | nothing captured by the library | a budget survives or does not survive based solely on which object the caller passes to each options instance |

Two details matter for updates:

- `RetryStrategy` copies its options, but the circuit breakers keep the options
  instance. Mutating a `CircuitBreakerOptions` object after a breaker is built
  can therefore change its behaviour, and is not a supported update mechanism.
- HTTP retry options are deep-cloned per handler construction, so mutating an
  `HttpRetryOptions` instance affects only handlers built afterwards. Existing
  in-flight handlers keep their clone.

## Parameters versus identity

A future mechanism must classify each setting:

| Class | Examples | Can it change without losing state? |
| --- | --- | --- |
| Policy parameter | retry delay/backoff/jitter/max attempts, timeout duration, sampling thresholds, break duration, permitted half-open probes | Yes, for *new* executions, if the running policy can keep a consistent view |
| Admission parameter | retry budget capacity/window, failure threshold | Yes only if the budget/counter scope is unchanged and admission remains atomic |
| Provider identity | `IDistributedCounterFactory` / counter storage, `TimeProvider`, logger | No; changing it moves or invalidates shared state |
| Key identity | circuit `KeyPrefix`, operation key, retry-budget scope key | No; a new key is a new circuit/budget, not an update |
| Registration identity | policy name, marker type, pipeline composition/order | No; this is a different policy, not a newer version of the same one |

Renaming a policy or changing its key prefix must not be presented as a "reload".
It silently abandons the old circuit/budget state and starts a cold one.

## Requirements for a future update surface

Before any public API is added, all of these need a written contract and tests:

1. **Validation before activation.** Build and validate the complete candidate
   policy first. An invalid candidate must leave the working policy and every
   unrelated key untouched.
2. **Last-known-good.** Keep the active generation as the fallback. A failed
   build, failed options validation or unavailable provider must not clear it.
3. **Execution-level consistency.** One execution takes one immutable policy
   snapshot and keeps it for the whole logical operation, including retries,
   probes, fallback and deadline handling. A mid-execution swap must not mix
   old and new parameters in one attempt chain.
4. **Generations and rollback.** Every published policy needs a generation or
   equivalent identity. Rollback means re-publishing an older validated
   generation; it must not resurrect stale callbacks from the replaced one.
   Late success/failure callbacks from an older generation must not mutate the
   newer generation's circuit record.
5. **Open breakers.** Decide explicitly whether an open circuit survives an
   update. Recommended: circuit state is keyed by the stable circuit identity,
   independent of policy generation, so an open breaker stays open. If the
   update changes `KeyPrefix` or the operation key, it is a new circuit and
   must be reported as such, not migrated silently.
6. **Disposal.** A retired generation may hold timers, distributed-counter
   handles or HTTP handlers. Retire it only after its in-flight executions
   finish; in-flight work must not be cancelled just because configuration
   changed. A bounded drain/lease is required, with an explicit policy for
   what happens after the bound.
7. **Races.** Update must be tested against active retries (including backoff),
   half-open probes, deadline expiry and cancellation. A probe admitted under
   the old generation must settle under that generation's rules.
8. **Observability.** Diagnostics may report a bounded generation number and
   policy scope, not keys, URLs, headers or payloads. Metrics must not gain a
   per-policy-name or per-operation-key dimension.

## Restart-only settings (current)

- Provider/storage choice and `KeyPrefix`.
- Policy names, marker types and default-policy selection.
- Pipeline step order/composition.
- Shared retry-budget scope (which budget object is passed to which options).
- HTTP handler pipeline composition and named-client wiring.
- `TimeProvider` and logging services for the cached policies.
- Fail-open-on-storage-failure options, because the breaker factory reads them
  once.

## What would need to change

Minimum shape of an implementation, if the decision later becomes go:

1. Replace the `IOptions<T>` constructor reads with an explicit immutable
   policy registry (a generationed snapshot) owned by a singleton.
2. Change each factory cache from `Lazy<T>` to a published generation record
   containing the policy instance, generation id and an in-flight lease count.
3. Resolve one generation at the start of a logical operation and pass it down
   the pipeline; do not let each layer resolve independently.
4. Add an update command that validates a candidate, atomically publishes it,
   and retires the old generation after drain. Keep the old generation as
   last-known-good on any failure.
5. Keep circuit and budget state keyed by stable identity, not by generation.
6. Add tests for: invalid update retains working policy; unrelated key state
   unchanged; concurrent update vs. retry/probe/deadline; open breaker survives;
   rollback; duplicate/late callbacks from a retired generation; disposal after
   drain.

## Evidence and boundaries

- Source inspection: `ResilienceServiceCollectionExtensions`,
  `PipelineResilienceBuilderExtensions`, `RetryResilienceBuilderExtensions`,
  `DefaultCircuitBreakerFactory`, `DefaultRetryStrategyFactory`,
  `DefaultTimeoutStrategyFactory`, `DefaultResiliencePipelineFactory`,
  `HttpClientBuilderExtensions` and the README section "Pipeline registration
  is a startup boundary".
- Existing tests establish per-provider caching and failed-build eviction
  (`ResiliencePipelineFactoryLifetimeTests`, `CircuitBreakerFactoryLifetimeTests`,
  `ResilienceRegistrationShapeTests`, `TimeoutStrategyFactoryTests`).
- No runtime update implementation or multi-process update test exists. This is
  a design inventory, not evidence of a safe hot-reload contract.
