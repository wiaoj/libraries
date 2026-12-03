# Wiaoj Libraries: .NET 11 migration and modernization audit

Baseline: [`a6d0d79815abd1b953cd809c0e6485832906e3a4`](https://github.com/wiaoj/libraries/tree/a6d0d79815abd1b953cd809c0e6485832906e3a4). This is a source audit and migration plan, not the migration itself. No project, package version, CI configuration, or production source is changed by this PR. Proposed changes are not benchmark or compatibility claims.

## Decision summary

Move all **runtime libraries, tests, samples, and benchmarks** to `net11.0` in the next migration phase. Build and validate the entire solution with an explicit .NET 11 SDK. Keep the source-generator **host artifact** on `netstandard2.0` for now: it is loaded inside Roslyn or an IDE, rather than run as an application. Building it with the .NET 11 SDK is compatible with that plan; changing its target or Roslyn floor is a separate decision requiring tested IDE/SDK host support. Do not put `net11.0` in the generator merely to make an inventory look uniform.

Treat this as a new minimum supported runtime, not a drop-in update for existing .NET 10 package consumers. Microsoft’s [support policy](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core) lists .NET 11 as STS, .NET 10 as LTS, and the same November 14, 2028 end-of-support date for both when checked on December 3, 2026. The migration is to gain features or simplify the stack, not to extend that published support date. The audit does not authorize publishing, adding the HTTP packages to the release allowlist, or switching downstream repositories to a new package graph.

| Project group | Count | net10.0 | net11.0 | netstandard2.0 |
| --- | ---: | ---: | ---: | ---: |
| Source libraries / tooling | 79 | 76 | 2 | 1 |
| Tests | 44 | 41 | 3 | 0 |
| Samples | 9 | 7 | 2 | 0 |
| Benchmarks | 7 | 6 | 1 | 0 |
| **Total** | **139** | **130** | **8** | **1** |

Inventory counts are project declarations at the baseline; conditional package resolution and effective build properties still need executable verification.

## Sequence and release gates

1. **Baseline the graph.** Restore/build Debug and Release under the known SDK and record the exact SDK/runtime, project count, per-suite pass/fail/skip, and the package inventory. Export the graph, package dependencies, API baselines, analyzer assets and packed README links; record current consumer TFMs. Keep `Wiaoj.Libs.slnx`, `Wiaoj.Publish.slnf`, and the narrow HTTP test filter separate. Preserve per-project AOT, trim, optimization and analyzer settings instead of centralizing them during the move. `global.json` currently selects Microsoft.Testing.Platform but does not pin an SDK; add a verified SDK pin in the implementation PR with an intentional roll-forward policy.
2. **Retarget before refactoring.** Move runtime projects and their supporting harnesses in dependency order, starting with lower-level packages, then web/EF/data integrations and hosted consumers. Keep the existing wire formats, public contracts, HTTP authentication defaults, serialized payloads, persisted state, and package IDs. Do not bump every transitive dependency by search/replace. Verify ASP.NET package majors, EF Core + provider compatibility (including Npgsql), Microsoft.Extensions behavior, and project-conditioned Roslyn/Tyto pins in `Directory.Packages.props`. Inspect both restores and actual loaded assemblies. Where the provider is not yet compatible, record the exact pin or gate; do not suppress NuGet compatibility diagnostics.
3. **Verify on Windows and Linux before behavior changes.** Run all previously discovered unit suites; use real local Kestrel and existing database/Redis fixtures for the corresponding integration suites. Publish trimmed/AOT sample binaries as *local build artifacts only* where the project claims support; exercise startup and serialization instead of counting analyzer silence as compatibility. Compile sample code and build benchmarks before running targeted before/after measurements. Update CI to .NET 11 only after any deliberate .NET 10 consumer negative test or generator host matrix is recorded. Do not deploy.
4. **Validate package boundaries.** Compare Release package IDs, dependency ranges, analyzer payloads, reference assets and API baselines; treat disappearance of `lib/net10.0` as intentional incompatibility, not a reason to hide validation failures. Restore from an isolated feed into fresh .NET 11 applications with only PackageReferences; prove no source/project reference or machine cache masks missing dependencies. Confirm the expected .NET 10 restore outcome. Keep release/publishing closed until explicitly approved.
5. **Modernize selectively.** Do mechanical TFM/dependency work separately from public API, persistence, security policy, or performance work. Adopt C# 15 unions/closed hierarchies only in genuinely closed internal domains where they make invalid states harder to represent; prove serializer, null/default, trimming and source-gen behavior first. New BCL/JIT features are not a reason to change a correct public contract. For hot paths measure cold costs, steady-state allocations, throughput and latency on the same pinned environment; current zero-allocation behavior should not be assumed from a version bump.

## Gates that are already visible in this repository

| Gate | Why it matters | Evidence required |
| --- | --- | --- |
| HTTP, Pagination and [#301](https://github.com/wiaoj/libraries/issues/301) | HTTP projects are already `net11.0`, source-only; Pagination has internal compatibility copies during the interim. | Exact ETag/Link/query wire parity before deleting copies; clean consumer restore; no package cross-wiring or publication in this audit. |
| Quick JIT and [#308](https://github.com/wiaoj/libraries/issues/308) | An intermittent Windows 248-byte **total** was observed, but no object-level cause or recurring allocation was proven. | Preserve the behavior tests and zero-byte intent; capture the allocation stack or minimize the repro. Do not make CI green by silently relaxing the assertion or disabling Quick JIT globally. |
| Generator host | `Wiaoj.Identifiers.Generators` is `netstandard2.0` with an intentional Roslyn 4.14 pin. | Compile an external consumer in the lowest supported Roslyn/IDE host and .NET 11 SDK; check analyzer path and generated public output. |
| Hosting/DI | .NET 11 includes changes around scope disposal, async change callbacks, and host shutdown failures. | Verify ordering, ownership, disposal exceptions, readiness, and graceful stop in applicable hosted packages. Do not assume immutable/public service lifetimes change with retargeting. |
| Providers and wire contracts | HTTP, EF providers, serialization codecs, persisted Webhook/Redis records, and Tyto integrations have compatibility obligations beyond compilation. | Exact fixtures and cross-version read/restore checks where applicable; retain registered names and stable idempotency/partition keys. |
| Platform floor | Runtime 11 changes supported hardware/platform assumptions. | Add representative x64/arm64 and Windows/Linux/macOS coverage as applicable; do not infer platform support from the hosted Windows and Linux jobs alone. |

Primary references: [.NET 11 overview](https://learn.microsoft.com/en-us/dotnet/core/whats-new/dotnet-11/overview), [breaking changes](https://learn.microsoft.com/en-us/dotnet/core/compatibility/11), [ASP.NET Core 11](https://learn.microsoft.com/en-us/aspnet/core/release-notes/aspnetcore-11.0), [EF Core 11](https://learn.microsoft.com/en-us/ef/core/what-is-new/ef-core-11.0/whatsnew), [C# 15](https://learn.microsoft.com/en-us/dotnet/csharp/whats-new/csharp-15), [SDK selection](https://learn.microsoft.com/en-us/dotnet/core/tools/global-json). Revalidate exact API and provider versions when implementing.


## Source-project reviews

Per-project findings are being collected from three parallel source reviews. This draft does not yet make package-specific recommendations.

## Supporting project inventory (60 projects)

These projects migrate with the corresponding package. The list is generated from tracked project files. Validate that the same suites are discovered and use the same owned fixtures after retargeting. The list does not claim execution.

### Tests

Record counts and active fixtures; verify skipped cases individually.

| Project | Current target |
| --- | --- |
| [`Wiaoj.BloomFilter.Redis.Tests.Unit`](../tests/BloomFilter/Wiaoj.BloomFilter.Redis.Tests.Unit/Wiaoj.BloomFilter.Redis.Tests.Unit.csproj) | `net10.0` |
| [`Wiaoj.BloomFilter.Tests.Unit`](../tests/BloomFilter/Wiaoj.BloomFilter.Tests.Unit/Wiaoj.BloomFilter.Tests.Unit.csproj) | `net10.0` |
| [`Wiaoj.Concurrency.Tests.Unit`](../tests/Concurrency/Wiaoj.Concurrency.Tests.Unit/Wiaoj.Concurrency.Tests.Unit.csproj) | `net10.0` |
| [`Wiaoj.Ddd.EntityFrameworkCore.Tests.Integration`](../tests/Ddd/Wiaoj.Ddd.EntityFrameworkCore.Tests.Integration/Wiaoj.Ddd.EntityFrameworkCore.Tests.Integration.csproj) | `net10.0` |
| [`Wiaoj.Ddd.Tests.Unit`](../tests/Ddd/Wiaoj.Ddd.Tests.Unit/Wiaoj.Ddd.Tests.Unit.csproj) | `net10.0` |
| [`Wiaoj.Extensions.DependencyInjection.Tests.Unit`](../tests/DependencyInjection/Wiaoj.Extensions.DependencyInjection.Tests.Unit/Wiaoj.Extensions.DependencyInjection.Tests.Unit.csproj) | `net10.0` |
| [`Wiaoj.DistributedCounter.Redis.Tests.Integration`](../tests/DistributedCounter/Wiaoj.DistributedCounter.Redis.Tests.Integration/Wiaoj.DistributedCounter.Redis.Tests.Integration.csproj) | `net10.0` |
| [`Wiaoj.DistributedCounter.Tests.Unit`](../tests/DistributedCounter/Wiaoj.DistributedCounter.Tests.Unit/Wiaoj.DistributedCounter.Tests.Unit.csproj) | `net10.0` |
| [`Wiaoj.Endpoints.Tests.Unit`](../tests/Endpoints/Wiaoj.Endpoints.Tests.Unit/Wiaoj.Endpoints.Tests.Unit.csproj) | `net10.0` |
| [`Wiaoj.Http.AspNetCore.Tests.Integration`](../tests/Http/Wiaoj.Http.AspNetCore.Tests.Integration/Wiaoj.Http.AspNetCore.Tests.Integration.csproj) | `net11.0` |
| [`Wiaoj.Http.AspNetCore.Tests.Unit`](../tests/Http/Wiaoj.Http.AspNetCore.Tests.Unit/Wiaoj.Http.AspNetCore.Tests.Unit.csproj) | `net11.0` |
| [`Wiaoj.Http.Tests.Unit`](../tests/Http/Wiaoj.Http.Tests.Unit/Wiaoj.Http.Tests.Unit.csproj) | `net11.0` |
| [`Wiaoj.Idempotency.Redis.Tests.Integration`](../tests/Idempotency/Wiaoj.Idempotency.Redis.Tests.Integration/Wiaoj.Idempotency.Redis.Tests.Integration.csproj) | `net10.0` |
| [`Wiaoj.Idempotency.Tests.Unit`](../tests/Idempotency/Wiaoj.Idempotency.Tests.Unit/Wiaoj.Idempotency.Tests.Unit.csproj) | `net10.0` |
| [`Wiaoj.Identifiers.EntityFrameworkCore.Tests.Integration`](../tests/Identifiers/Wiaoj.Identifiers.EntityFrameworkCore.Tests.Integration/Wiaoj.Identifiers.EntityFrameworkCore.Tests.Integration.csproj) | `net10.0` |
| [`Wiaoj.Identifiers.Security.Tests.Unit`](../tests/Identifiers/Wiaoj.Identifiers.Security.Tests.Unit/Wiaoj.Identifiers.Security.Tests.Unit.csproj) | `net10.0` |
| [`Wiaoj.Identifiers.Tests.Unit`](../tests/Identifiers/Wiaoj.Identifiers.Tests.Unit/Wiaoj.Identifiers.Tests.Unit.csproj) | `net10.0` |
| [`Wiaoj.Modulith.Tests.Unit`](../tests/Modulith/Wiaoj.Modulith.Tests.Unit/Wiaoj.Modulith.Tests.Unit.csproj) | `net10.0` |
| [`Wiaoj.Net.Tests.Unit`](../tests/Net/Wiaoj.Net.Tests.Unit/Wiaoj.Net.Tests.Unit.csproj) | `net10.0` |
| [`Wiaoj.Pagination.AspNetCore.Tests.Unit`](../tests/Pagination/Wiaoj.Pagination.AspNetCore.Tests.Unit/Wiaoj.Pagination.AspNetCore.Tests.Unit.csproj) | `net10.0` |
| [`Wiaoj.Pagination.EntityFrameworkCore.Tests.Integration`](../tests/Pagination/Wiaoj.Pagination.EntityFrameworkCore.Tests.Integration/Wiaoj.Pagination.EntityFrameworkCore.Tests.Integration.csproj) | `net10.0` |
| [`Wiaoj.Pagination.OpenApi.Tests.Integration`](../tests/Pagination/Wiaoj.Pagination.OpenApi.Tests.Integration/Wiaoj.Pagination.OpenApi.Tests.Integration.csproj) | `net10.0` |
| [`Wiaoj.Pagination.OpenApi.Tests.Unit`](../tests/Pagination/Wiaoj.Pagination.OpenApi.Tests.Unit/Wiaoj.Pagination.OpenApi.Tests.Unit.csproj) | `net10.0` |
| [`Wiaoj.Pagination.Tests.Unit`](../tests/Pagination/Wiaoj.Pagination.Tests.Unit/Wiaoj.Pagination.Tests.Unit.csproj) | `net10.0` |
| [`Wiaoj.Primitives.Tests.Unit`](../tests/Primitives/Wiaoj.Primitives.Tests.Unit/Wiaoj.Primitives.Tests.Unit.csproj) | `net10.0` |
| [`Wiaoj.Querying.AspNetCore.Tests.Unit`](../tests/Querying/Wiaoj.Querying.AspNetCore.Tests.Unit/Wiaoj.Querying.AspNetCore.Tests.Unit.csproj) | `net10.0` |
| [`Wiaoj.Querying.OpenApi.Tests.Unit`](../tests/Querying/Wiaoj.Querying.OpenApi.Tests.Unit/Wiaoj.Querying.OpenApi.Tests.Unit.csproj) | `net10.0` |
| [`Wiaoj.Querying.Pagination.EntityFrameworkCore.Tests.Integration`](../tests/Querying/Wiaoj.Querying.Pagination.EntityFrameworkCore.Tests.Integration/Wiaoj.Querying.Pagination.EntityFrameworkCore.Tests.Integration.csproj) | `net10.0` |
| [`Wiaoj.Querying.Tests.Integration`](../tests/Querying/Wiaoj.Querying.Tests.Integration/Wiaoj.Querying.Tests.Integration.csproj) | `net10.0` |
| [`Wiaoj.Querying.Tests.Unit`](../tests/Querying/Wiaoj.Querying.Tests.Unit/Wiaoj.Querying.Tests.Unit.csproj) | `net10.0` |
| [`Wiaoj.RateLimiting.Tests.Unit`](../tests/RateLimiting/Wiaoj.RateLimiting.Tests.Unit/Wiaoj.RateLimiting.Tests.Unit.csproj) | `net10.0` |
| [`Wiaoj.Resilience.Tests.Unit`](../tests/Resilience/Wiaoj.Resilience.Tests.Unit/Wiaoj.Resilience.Tests.Unit.csproj) | `net10.0` |
| [`Wiaoj.Results.AspNetCore.Tests.Unit`](../tests/Results/Wiaoj.Results.AspNetCore.Tests.Unit/Wiaoj.Results.AspNetCore.Tests.Unit.csproj) | `net10.0` |
| [`Wiaoj.Results.Tests.Unit`](../tests/Results/Wiaoj.Results.Tests.Unit/Wiaoj.Results.Tests.Unit.csproj) | `net10.0` |
| [`Wiaoj.Security.Tests.Unit`](../tests/Security/Wiaoj.Security.Tests.Unit/Wiaoj.Security.Tests.Unit.csproj) | `net10.0` |
| [`Wiaoj.Serialization.DependencyInjection.Tests.Unit`](../tests/Serialization/Wiaoj.Serialization.DependencyInjection.Tests.Unit/Wiaoj.Serialization.DependencyInjection.Tests.Unit.csproj) | `net10.0` |
| [`Wiaoj.Serialization.Tests.Unit`](../tests/Serialization/Wiaoj.Serialization.Tests.Unit/Wiaoj.Serialization.Tests.Unit.csproj) | `net10.0` |
| [`Wiaoj.Webhooks.EntityFrameworkCore.Tests.Integration`](../tests/Webhooks/Wiaoj.Webhooks.EntityFrameworkCore.Tests.Integration/Wiaoj.Webhooks.EntityFrameworkCore.Tests.Integration.csproj) | `net10.0` |
| [`Wiaoj.Webhooks.Publishing.Tests.Unit`](../tests/Webhooks/Wiaoj.Webhooks.Publishing.Tests.Unit/Wiaoj.Webhooks.Publishing.Tests.Unit.csproj) | `net10.0` |
| [`Wiaoj.Webhooks.Signing.Asymmetric.Tests.Unit`](../tests/Webhooks/Wiaoj.Webhooks.Signing.Asymmetric.Tests.Unit/Wiaoj.Webhooks.Signing.Asymmetric.Tests.Unit.csproj) | `net10.0` |
| [`Wiaoj.Webhooks.Tests.Integration`](../tests/Webhooks/Wiaoj.Webhooks.Tests.Integration/Wiaoj.Webhooks.Tests.Integration.csproj) | `net10.0` |
| [`Wiaoj.Webhooks.Tests.Unit`](../tests/Webhooks/Wiaoj.Webhooks.Tests.Unit/Wiaoj.Webhooks.Tests.Unit.csproj) | `net10.0` |
| [`Wiaoj.WellKnown.Discovery.Tests.Unit`](../tests/WellKnown/Wiaoj.WellKnown.Discovery.Tests.Unit/Wiaoj.WellKnown.Discovery.Tests.Unit.csproj) | `net10.0` |
| [`Wiaoj.WellKnown.Tests.Integration`](../tests/WellKnown/Wiaoj.WellKnown.Tests.Integration/Wiaoj.WellKnown.Tests.Integration.csproj) | `net10.0` |

### Samples

Build and run the documented entry points; keep tests and samples outside publish filters.

| Project | Current target |
| --- | --- |
| [`Wiaoj.Samples.BloomFilter`](../samples/Wiaoj.Samples.BloomFilter/Wiaoj.Samples.BloomFilter.csproj) | `net10.0` |
| [`Wiaoj.Samples.Concurrency`](../samples/Wiaoj.Samples.Concurrency/Wiaoj.Samples.Concurrency.csproj) | `net10.0` |
| [`Wiaoj.Samples.DistributedCounter`](../samples/Wiaoj.Samples.DistributedCounter/Wiaoj.Samples.DistributedCounter.csproj) | `net10.0` |
| [`Wiaoj.Samples.Http.AspNetCore`](../samples/Wiaoj.Samples.Http.AspNetCore/Wiaoj.Samples.Http.AspNetCore.csproj) | `net11.0` |
| [`Wiaoj.Samples.Http`](../samples/Wiaoj.Samples.Http/Wiaoj.Samples.Http.csproj) | `net11.0` |
| [`Wiaoj.Samples.Primitives`](../samples/Wiaoj.Samples.Primitives/Wiaoj.Samples.Primitives.csproj) | `net10.0` |
| [`Wiaoj.Samples.RateLimiting`](../samples/Wiaoj.Samples.RateLimiting/Wiaoj.Samples.RateLimiting.csproj) | `net10.0` |
| [`Wiaoj.Samples.Security`](../samples/Wiaoj.Samples.Security/Wiaoj.Samples.Security.csproj) | `net10.0` |
| [`Wiaoj.Samples.Webhooks`](../samples/Wiaoj.Samples.Webhooks/Wiaoj.Samples.Webhooks.csproj) | `net10.0` |

### Benchmarks

Preserve benchmark scenarios and input fixtures; compare exact environments.

| Project | Current target |
| --- | --- |
| [`Wiaoj.Benchmarks.BloomFilter`](../benchmarks/Wiaoj.Benchmarks.BloomFilter/Wiaoj.Benchmarks.BloomFilter.csproj) | `net10.0` |
| [`Wiaoj.Benchmarks.DistributedCounter`](../benchmarks/Wiaoj.Benchmarks.DistributedCounter/Wiaoj.Benchmarks.DistributedCounter.csproj) | `net10.0` |
| [`Wiaoj.Benchmarks.Http`](../benchmarks/Wiaoj.Benchmarks.Http/Wiaoj.Benchmarks.Http.csproj) | `net11.0` |
| [`Wiaoj.Benchmarks.Mediator`](../benchmarks/Wiaoj.Benchmarks.Mediator/Wiaoj.Benchmarks.Mediator.csproj) | `net10.0` |
| [`Wiaoj.Benchmarks.Primitives`](../benchmarks/Wiaoj.Benchmarks.Primitives/Wiaoj.Benchmarks.Primitives.csproj) | `net10.0` |
| [`Wiaoj.Benchmarks.Results`](../benchmarks/Wiaoj.Benchmarks.Results/Wiaoj.Benchmarks.Results.csproj) | `net10.0` |
| [`Wiaoj.Benchmarks.Webhooks`](../benchmarks/Wiaoj.Benchmarks.Webhooks/Wiaoj.Benchmarks.Webhooks.csproj) | `net10.0` |

