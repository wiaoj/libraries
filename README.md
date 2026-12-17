# Wiaoj Libraries

[![NuGet including prereleases](https://img.shields.io/nuget/vpre/Wiaoj.Primitives.svg)](https://www.nuget.org/packages/Wiaoj.Primitives)

A collection of .NET libraries for building applications and services. Install the
package family that owns the capability you need; the repository is not a single
runtime dependency.

## Find a package

| If you need… | Start here |
| --- | --- |
| Value types, guards, or typed application outcomes | [Primitives](src/Extensions/Primitives/README.md), [Preconditions](src/Preconditions/README.md), [Results](src/Extensions/Results/README.md) |
| Typed identifiers or domain events and a transactional outbox | [Identifiers](src/Identifiers/Wiaoj.Identifiers/README.md), [DDD](src/Extensions/Ddd/README.md) |
| HTTP protocol helpers, filtering, ordering, and pagination | [HTTP](src/Http/README.md), [Querying](src/Querying/README.md), [Pagination](src/Pagination/README.md) |
| Webhook delivery, rate limits, or circuit breakers | [Webhooks](src/Webhooks/README.md), [Rate Limiting](src/RateLimiting/README.md), [Resilience](src/Resilience/README.md) |
| Distributed counters, probabilistic membership, or protocol discovery | [Distributed Counter](src/DistributedCounter/README.md), [Bloom Filter](src/BloomFilter/README.md), [Well Known](src/WellKnown/README.md) |
| Application composition, message dispatch, or serialization | [Modulith](src/Modulith/Wiaoj.Modulith/README.md), [Mediator](src/Mediator/README.md), [Serialization](src/Serialization/README.md) |
| In-process backend selection and readiness (development) | [Load Balancing](src/LoadBalancing/README.md) |
| Background scheduling and polling (pilot) | [Polling](src/Polling/README.md) |

Package READMEs describe setup, examples, and integration boundaries. The default target
in **this source revision** is `net11.0`; an older NuGet release may target a different
framework. Check the version you actually consume.

## Experiments

[Sketches](src/experiments/Sketches/README.md) explores approximate distinct counts,
frequency estimates, and heavy-hitter candidates. These are runnable prototypes,
not NuGet packages or dependencies of the published libraries.

## Build and test

Install the SDK selected by [global.json](global.json). From the repository root:

```sh
dotnet build .github/test-filters/all-tests.slnf -c Release -p:GeneratePackageOnBuild=false
dotnet test --solution .github/test-filters/all-tests.slnf -c Release --no-build --minimum-expected-tests 1
```

The test filter excludes samples and benchmarks as top-level projects.
The [regression workflow](.github/workflows/library-regression.yml) supplies service
fixtures and per-platform test selection for provider-specific suites. A local run
without those services is not proof that the corresponding provider tests ran.

- [Build and package conventions](docs/BUILD-CONVENTIONS.md)
- [.NET 11 migration notes](docs/NET11-MIGRATION.md)
- [Contributing](CONTRIBUTING.md)
- [MIT license](LICENSE)
