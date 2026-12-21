# Modular builder rollout

Tracks [#577](https://github.com/wiaoj/libraries/issues/577). The integration branch is
`feat/modular-builders`; implementation pull requests target it until the epic is ready for `main`.

| Step | Deliverable | Evidence required |
| --- | --- | --- |
| Audit | Inventory all source projects against the publish filter and explicit release exclusions, including nonconfigurable and embedded projects. | One row per project with entry points, options/callbacks, ownership, DI lifetime, identity, compatibility, disposition and rollout PR. |
| Pilot | [#601](https://github.com/wiaoj/libraries/issues/601): keyed and unkeyed LoadBalancing pool and endpoint callbacks on the existing registration path. | Runtime DI resolution, exact-key isolation, duplicate/partial registration, existing overloads and core independence. |
| Exercise adapters | Follow [#568](https://github.com/wiaoj/libraries/issues/568) in dependency order: #602, #603, #604, #607, then #608/#609 and #610. Each configurable adapter owns its child callback; the parent passes registration identity. | Two URI pools with distinct policies and no copied keys; configured HTTP clients cannot bypass admission. Cross-epic RateLimiting and Resilience semantics remain with their owners. |
| Migrate | Ship package-family changes from the inventory, retaining convenience overloads where practical and avoiding a shared mandatory runtime dependency. | Test old/new registration, missing optional packages, invalid configuration, scope validation and independent packed consumers; check applicable trimming/AOT. |
| Finish | Document conventions, ownership, precedence and migrations. Add a repeatable inventory check. | Every published and source-only project has evidence or a non-applicability rationale before #577 closes. |

The initial pilot does not implement capacity, shared quota, retries or transport wiring.

## Tracked project matrix

[Builder inventory](577-builder-inventory.tsv) has one row per tracked source
project, including both embedded Identifier tooling assemblies, release
exclusions, and experiments. Its release-filter column is scope, not a claim
of publication. Packing shape reads literal project metadata plus the two
known embedded assemblies; it is not an MSBuild evaluation. Direct dependencies
are declarations in that project, not an evaluated/transitive dependency graph.
Candidate files are filename-based leads, not a public API scan. A dash means
no candidate by that heuristic, not necessarily no configurable API.

The last five columns are reviewed facts and decisions, not generated guesses.
`Not yet reviewed` means the family still needs an explicit decision. Adding a
row does not complete an audit, migrate an API, or authorize package publication.

```sh
python3 .github/release/verify_builder_inventory.py
# After staging any added/removed source paths, refresh catalog facts:
python3 .github/release/verify_builder_inventory.py --refresh
```

A refresh preserves review notes only when their row facts are unchanged. For
a changed row, compare the old notes in Git and record what remains true; code
changes inside existing candidate files can require review even if the checker
finds no structural drift. Commit matrix and any catalog changes together.

## Round 12 inventory decisions

Three rows carried a potential/defer/future note. Each is now an explicit
decision in the inventory:

- **`Wiaoj.Ddd.EntityFrameworkCore`** - not applicable now. `AddEntityFrameworkCore`
  already exposes `Action<DddEfCoreOptionsBuilder>`; the concrete builder is the
  published callback contract, so a new interface would be breaking API churn
  without a consumer.
- **`Wiaoj.Idempotency.StackExchangeRedis`** - not applicable. The provider
  intentionally references idempotency contracts only. A typed builder bridge
  would require a core or moved-contract dependency and reverse the optional
  adapter direction. Keep the direct `IServiceCollection` options callback.
- **`Wiaoj.LoadBalancing.HealthChecks`** - accepted deferral. The monitor already
  has duplicate-registration protection, so a nested pool callback is an
  ergonomic improvement rather than a correctness fix: it would remove the
  repeated pool key but add public surface. Keep the root-level keyed extension
  and revisit when a consumer needs pool-scoped configuration.

## Item 9: family DI and registration evidence

This maps each family to the test projects that exist. "Not evidenced" is a
recorded gap, not a claim that the behavior is broken. Scope validation means a
provider built with `ValidateScopes`/`ValidateOnBuild`.

| Family | DI/registration test project(s) | Scope validation | Missing optional package |
| --- | --- | --- | --- |
| BloomFilter | `tests/BloomFilter/Wiaoj.BloomFilter.Tests.Unit`, `Wiaoj.BloomFilter.StackExchangeRedis.Tests.Unit` | Not evidenced | Redis provider integration exists; missing-package behavior not separately recorded |
| DistributedCounter | `tests/DistributedCounter/Wiaoj.DistributedCounter.Tests.Unit`, `Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration` | Not evidenced | Not evidenced |
| Ddd | `tests/Ddd/Wiaoj.Ddd.Tests.Unit`, `Wiaoj.Ddd.EntityFrameworkCore.Tests.Integration` | Covered: `ContextRegistrationMatrixTests` | Not evidenced |
| Extensions / Security / DependencyInjection | `tests/Extensions/Wiaoj.Extensions.Tests.Unit`, `tests/Security/Wiaoj.Security.Tests.Unit`, `tests/DependencyInjection/Wiaoj.Extensions.DependencyInjection.Tests.Unit` | Not evidenced | Not evidenced |
| Http | `tests/Http/Wiaoj.Http.Tests.Unit`, `Wiaoj.Http.AspNetCore.Tests.Unit`, `Wiaoj.Http.AspNetCore.Tests.Integration` | Not evidenced | Not evidenced |
| Endpoints | `tests/Endpoints/Wiaoj.Endpoints.Tests.Unit` | N/A: registration is on `IEndpointRouteBuilder`, not a service builder | N/A: no optional package dependency |
| Idempotency | `tests/Idempotency/Wiaoj.Idempotency.Tests.Unit`, `Wiaoj.Idempotency.StackExchangeRedis.Tests.Integration` | Not evidenced | Not evidenced |
| Identifiers | `tests/Identifiers/Wiaoj.Identifiers.Tests.Unit`, `Wiaoj.Identifiers.Security.Tests.Unit`, `Wiaoj.Identifiers.EntityFrameworkCore.Tests.Integration`, `Wiaoj.Identifiers.OpenApi.Tests.Integration` | Not evidenced | Not evidenced |
| LoadBalancing | `tests/LoadBalancing/Wiaoj.LoadBalancing.Tests.Unit`, `Tests.Integration`, `Resilience.Tests.Unit`, `ServiceDiscovery.Tests.Unit`, `Testing.Tests.Unit` | Covered: `SingletonScopeOwnershipTests`, `ModularPoolRegistrationTests`, `FactoryRegistrationTests` | Covered: missing pool key, keyed fallback and missing named policy in `NamedHttpClientTests`/`ModularPoolRegistrationTests` |
| Mediator / Modulith | `tests/Mediator/Wiaoj.Mediator.Tests.Unit`, `tests/Modulith/Wiaoj.Modulith.Tests.Unit` | Not evidenced | Not evidenced |
| Net / Preconditions / Primitives / Concurrency | `tests/Net`, `tests/Preconditions`, `tests/Primitives`, `tests/Concurrency` unit projects | N/A: no builder registration in these value-oriented packages | N/A: no optional package dependency |
| Pagination | `tests/Pagination/Wiaoj.Pagination.Tests.Unit`, `.Client`, `.Signing`, `.OpenApi`, `.EntityFrameworkCore.Tests.Integration`, `.AspNetCore` | Not evidenced | Not evidenced |
| Polling | `tests/Polling/Wiaoj.Polling.Tests.Unit`, `Tests.Integration`, `Npgsql.Tests.Integration`, `Tyto.Redis.Tests.Integration` | Not evidenced; `ItemPollerBuilderExtensions` registers scoped pollers | Not evidenced |
| Querying | `tests/Querying/Wiaoj.Querying.Tests.Unit`, `Tests.Integration`, `AspNetCore.Tests.Unit`, `OpenApi.Tests.Unit`, `Pagination.EntityFrameworkCore.Tests.Integration` | Not evidenced | Not evidenced |
| RateLimiting | `tests/RateLimiting/Wiaoj.RateLimiting.Tests.Unit`, `Tests.RedisComposition` | Not evidenced | Redis composition exists; missing-package behavior not separately recorded |
| Resilience | `tests/Resilience/Wiaoj.Resilience.Tests.Unit` | Not evidenced | Not evidenced |
| Results | `tests/Results/Wiaoj.Results.Tests.Unit`, `Wiaoj.Results.AspNetCore.Tests.Unit` | Not evidenced | Not evidenced |
| Serialization | `tests/Serialization/Wiaoj.Serialization.Tests.Unit`, `Wiaoj.Serialization.DependencyInjection.Tests.Unit` | Not evidenced | Not evidenced |
| ServiceDiscovery | `tests/ServiceDiscovery/Wiaoj.ServiceDiscovery.Tests.Unit`, `.Configuration.Tests.Unit`, `.Configuration.Tests.Integration`, `.Kubernetes.Tests.Unit`, `.Kubernetes.Tests.Integration` | Not evidenced | Not evidenced |
| Webhooks | `tests/Webhooks/Wiaoj.Webhooks.Tests.Unit`, `.Publishing.Tests.Unit`, `.Signing.Asymmetric.Tests.Unit`, `.Tests.Integration`, `.EntityFrameworkCore.Tests.Integration` | Covered: `InboundBuilderRegistrationTests`, `StoreTestBase` | Not evidenced |
| WellKnown | `tests/WellKnown/Wiaoj.WellKnown.Discovery.Tests.Unit`, `Wiaoj.WellKnown.Tests.Integration` | Not evidenced | Not evidenced |
| experiments | No DI test project; excluded experiments | N/A: no registration surface | N/A: experimental and excluded |

Reading: three families have a real scope-validation test, one family has a
missing-optional-package test, and the rest are recorded gaps. No tests were
invented here.

## Item 10: packed consumers, API validation and trimming/AOT

API validation runs for every release package through the `Wiaoj.Publish.slnf`
pack job in `.github/workflows/library-regression.yml`. The columns below record
only the additional independent-consumer and AOT/trimming evidence.

| Family | Packed consumer | Trimming / Native AOT | Disposition |
| --- | --- | --- | --- |
| Extensions.DependencyInjection | `.github/package-smoke/di-registration` | `di-registration-native-aot.yml` | Covered |
| Http | `.github/package-smoke/http` | N/A: no `IsAotCompatible` claim in the Http projects | Covered for packed consumption |
| Pagination | `.github/package-smoke/http` | `Wiaoj.Pagination.Client` claims AOT; no dedicated AOT workflow | Packed consumer covered; AOT gap tracked by #847 |
| WellKnown | `.github/package-smoke/http` | `Wiaoj.WellKnown`, `.AspNetCore` and `.Discovery` claim AOT; no dedicated AOT workflow | Packed consumer covered; AOT gap tracked by #847 |
| Identifiers | `.github/package-smoke/identifiers`, `identifier-openapi` | `identifier-native-aot.yml` covers `Wiaoj.Identifiers.Abstractions` only; `Wiaoj.Identifiers` and `.Security` claim AOT but are not in the AOT feed/Host, and the OpenAPI smoke is a plain `dotnet run` | Qualified: tracked by #847 |
| Results | `.github/package-smoke/results` | `results-native-aot.yml` | Covered |
| Serialization | `.github/package-smoke/serialization`, `serialization-baseline`, `serialization-security` | `serialization-native-aot.yml` covers the feed packages; `Wiaoj.Serialization.Transcoding` claims AOT, is referenced by no project and is not in the feed | Qualified: tracked by #847 |
| LoadBalancing | `.github/package-smoke/load-balancing` (5 profiles) | N/A: no `IsAotCompatible` claim | Covered for packed consumption |
| Ddd | Not recorded | `Wiaoj.Ddd.Abstractions` claims AOT; no dedicated AOT workflow | Tracked by #847 |
| BloomFilter | Not recorded | `Wiaoj.BloomFilter.Abstractions` claims AOT; Redis adapter does not | Tracked by #847 |
| DistributedCounter | Not recorded | `Wiaoj.DistributedCounter.Abstractions` claims AOT; Redis adapter does not | Tracked by #847 |
| Idempotency | Not recorded | `Wiaoj.Idempotency` and `.Abstractions` claim AOT; no dedicated AOT workflow | Tracked by #847 |
| Querying | Not recorded | `Wiaoj.Querying`, `.Abstractions` and `.AspNetCore` claim AOT; no dedicated AOT workflow | Tracked by #847 |
| RateLimiting | Not recorded | `Wiaoj.RateLimiting.Abstractions` claims AOT; no dedicated AOT workflow | Tracked by #847 |
| Resilience | Not recorded | N/A: no `IsAotCompatible` claim | Tracked by #847 for packed consumption |
| Security | Not recorded | `Wiaoj.Security` (Release), `.Abstractions`, `.DependencyInjection` and `.Rotation` claim AOT; no dedicated AOT workflow | Tracked by #847 |
| Webhooks | Not recorded | N/A: no `IsAotCompatible` claim | Tracked by #847 |
| Mediator / Modulith / Endpoints | N/A: not in `Wiaoj.Publish.slnf` | N/A: release-excluded; no AOT evidence required | Release excluded |
| ServiceDiscovery | Not recorded | N/A: no `IsAotCompatible` claim | Release-excluded; rationale recorded |
| Polling | Not recorded | N/A: no `IsAotCompatible` claim | Rationale recorded |
| experiments | N/A | N/A | Excluded experiments |
| Value-only packages | N/A: no package-level consumer scenario beyond unit tests | `Wiaoj.Net`, `Wiaoj.Preconditions`, `Wiaoj.Primitives`, `Wiaoj.Abstractions` and `Wiaoj.Extensions` claim AOT; Preconditions and Primitives are exercised transitively by existing AOT consumers, while Net, Abstractions and Extensions are tracked by #847 | Mixed: transitive rationale for Preconditions/Primitives; #847 for Net/Abstractions/Extensions |

An "AOT claim" above means the project literally sets `IsAotCompatible=true`; it is not inferred from the provider or package type. A family AOT workflow is evidence only for the packages it actually builds. A claimed-but-unchecked package is tracked by #847 rather than described as having no claim.

Issue [#847](https://github.com/wiaoj/libraries/issues/847) tracks the remaining
packed-consumer and claimed-AOT work. No workflow was added in this round.
