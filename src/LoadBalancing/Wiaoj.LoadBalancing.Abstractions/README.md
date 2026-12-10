# Wiaoj.LoadBalancing.Abstractions

The shared .NET 11 contracts for an in-process Load Balancing selector. Use
this project when an application surface or adapter should accept endpoints,
policies, selectors, or leases without choosing a concrete pool.

- Define one `EndpointDefinition<T>` per configured backend, with a stable
  `EndpointId`, a positive weight, and an optional in-flight limit.
- Acquire work through `ILoadBalancer<T>.TryAcquire`. A successful call
  returns a lease; its owner releases it after the physical work settles.
- Set `LoadBalancingContext.Excluded` to skip endpoint IDs for an operation
  without changing pool health or membership. Ordinary acquisition, diagnostics,
  and supported preview use the same exclusions. Null or an empty set keeps
  ordinary selection unchanged; separate calls use current membership. Exclusions
  are an `ImmutableHashSet<EndpointId>` snapshot: `attempted = attempted.Add(id)`
  creates a new set and leaves existing contexts unchanged. Give the next attempt
  a new context with the updated set.
- Call `lease.TryRecordObservation(EndpointObservation.Responded)` before
  release to report a real outcome. This returns false when the optional
  observation capability is unsupported or disabled, or the lease is late.
  Undefined observation values throw before capability detection, including for
  custom leases without observation support.
- Use `ILoadBalancerDiagnostics<T>` when the selector offers same-attempt
  decision details and optional read-only preview. An ordinary custom
  `ILoadBalancer<T>` need not implement diagnostics.
- Read `decision.Excluded` for the number of current registrations excluded by
  the caller's context. An empty pool reports `NoBackends`; a fully excluded pool
  reports `NoEligibleBackends` with its caller-excluded count.
- A policy ranks eligible candidates; eligibility, admission, and transport
  remain separate concerns. Use the Core project for the built-in pool.

This is a development project reference or a local package-smoke candidate,
not a released package. See the [family guide](../README.md).
