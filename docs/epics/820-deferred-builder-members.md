# #820: deferred pipeline composition and builder members

Decision after #799: keep the adapter's builder as it is. No inline composition and no dedicated deadline, retry-budget or fallback members until a consumer needs them.

| Deferred member | Decision | Why |
| --- | --- | --- |
| Inline pipeline composition (`IResiliencePipelineBuilder` members on the adapter builder) | Not added | The bound `IResiliencePipeline` already **is** the composition. Rebuilding it from adapter members would duplicate `Wiaoj.Resilience`'s builder and create a second way to make the same object, with no consumer. |
| Dedicated deadline member | Not added | The executor's `timeout` is the single deadline. It already bounds admission, work, retries and backoff; a builder member would be a second source for the same value. |
| Dedicated retry-budget member | Not added | A budget is configured on the bound pipeline's retrying strategy (`IRetryBudget`). The adapter owns no retry loop, so it has nothing to budget. |
| Dedicated fallback member | Not added | Fallback is a terminal application policy. The adapter returns a typed execution or refusal result and never invokes `ExecuteWithFallbackAsync`. |

## Circuit scope

`Circuit scope` is a DI registration identity, not an authorization boundary. It contains the pool registration identity and the endpoint ID so that two pools with the same endpoint IDs stay independent, but anyone who can resolve the same keyed pool services shares it. It must not separate untrusted tenants. This is now stated in the package README under "Ownership and accounting".

## Revisit when

A real consumer asks for one of these members. At that point the member is added to `ILoadBalancingResilienceBuilder<TEndpoint>` with tests for composition order and for the specific behavior (deadline, budget or fallback), not before.
