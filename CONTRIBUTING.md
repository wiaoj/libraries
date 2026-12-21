# Contributing

Conventions every package in this repository follows. A pull request that changes a public API is checked against them.

## Repository layout

Keep source and test projects under the root `src/` and `tests/` directories.
Group related projects by family (for example, `src/BloomFilter/` and
`tests/BloomFilter/`). Use the same family name in the solution folders.
Keep the existing project and assembly names when moving files. Update project
references, solution entries, test filters and documented commands as applicable.
Use `Wiaoj.Libs.slnx` rather than adding a solution for each family.

## Argument guards

In the RateLimiting family, use `Preca.ThrowIf*` for argument guards, including the standard null,
range and blank-string checks. It keeps the exception type and parameter name in one place. Do not
mix it with the BCL `ArgumentNullException.ThrowIfNull` family inside that family.

Other families still mix both styles; see "Not yet aligned".

## Running tests

Run the whole test suite from the repository root without selecting sample or
benchmark projects:

```sh
dotnet test --solution .github/test-filters/all-tests.slnf -c Release -p:GeneratePackageOnBuild=false
```

The full suite includes Redis integration tests that require a container
engine. Windows CI derives its non-container selection from the same filter.
When adding a test project, add it to both `Wiaoj.Libs.slnx` and
`.github/test-filters/all-tests.slnf`; CI checks that the lists match the
tracked projects under `tests/`. The full solution remains the entry point
for building samples and benchmarks.

## NuGet packaging

- Preserve each project's target frameworks, assembly name, package ID, and
  namespace conventions. Source generators shipped inside another package stay
  non-packable; do not add an independent NuGet package for them.
- A packable project generates API XML and declares a real README packed at the
  package root. Use its own README when available or the relevant package-family
  guide. Do not add a second item that packs to the same README path.
- Enable package validation. Set a baseline only after that package ID has a
  published version to compare against. Do not copy a different package's
  baseline or suppress a compatibility error just to make pack pass.
- Treat warnings as errors for packages that build cleanly. Set AOT compatibility
  only when appropriate to the package and supported by analyzer and dependency
  checks. An AOT analyzer build is not a native application smoke test.
- Wiaoj.Publish.slnf is the explicit release allowlist. A project being packable
  does not automatically include it in public release.

## Dependency injection

### Registration shape

A package that has a builder offers **both** registration overloads on `IServiceCollection`:

```csharp
// Fluent: returns the builder, for one or two calls.
public static IXBuilder AddX(this IServiceCollection services);

// Block: configures the builder inside the callback and returns the service collection.
public static IServiceCollection AddX(this IServiceCollection services, Action<IXBuilder> configure);
```

```csharp
services.AddIdentifiers().UseAesCodec();

services.AddWiaojWebhooks(webhooks => {
    webhooks.AddPublishing(...);
    webhooks.UseInMemoryTransport();
});
```

- **The callback overload returns `IServiceCollection`, never the builder,** so `services.AddX(...).AddY(...)` keeps chaining on the collection. The fluent overload is the one that returns the builder.
- **The callback overload is written in terms of the fluent one:** `configure(services.AddX()); return services;`. All registration happens in `AddX()`, so both overloads register exactly the same services.
- **Calling `AddX` twice is safe.** Use `TryAdd*` and `TryAddEnumerable` for infrastructure. Return the existing builder when the package keeps one per collection, as `AddDdd()` does.
- **Nested builders follow the same shape:** `AddY(this IXBuilder)` returns `IYBuilder`, and `AddY(this IXBuilder, Action<IYBuilder>)` returns `IXBuilder`. See `AddPublishing` on `IWebhookBuilder`.
- **Options belong on the builder,** not in a lambda on `AddX`. Use `ConfigureKeyRotation(...)` on `ISecurityBuilder`, `Configure(...)` on `IQueryingBuilder`, or `services.Configure<TOptions>()`. A second `Action<TOptions>` overload of `AddX` would compete with `Action<IXBuilder>`: `AddX(_ => { })` then fails to compile.
- **A package without a builder** returns `IServiceCollection` and takes its options as an `Action<TOptions>`.

#### When the configuration must be complete

The fluent overload has no moment at which the configuration is known to be finished: calls can follow it at any time. Anything that depends on the whole configuration therefore happens **when the service is resolved**, not when `AddX` returns.

- **Serialization:** the default `ISerializer` is chosen on first resolution (`SerializationBuilder.ResolveDefault`).
- **BloomFilter:** the builder's options are copied inside a `Configure<BloomFilterOptions>` delegate, which runs when options are first read.

A callback overload may additionally validate on the registration line, because its configuration *is* complete when the callback returns. `AddIdentifiers(configure)` fails immediately when no codec was chosen, while `AddIdentifiers()` reports the same mistake when the host starts.

A package may offer **only** the callback overload when the complete configuration is needed while the service collection is still being built, so it cannot be deferred to resolution. It says why in the method's `<remarks>`. This applies today to `AddModulith`, which instantiates the active modules and calls each module's `Register(services, …)` as soon as the callback returns, and to `AddMediator`, which must add handler descriptors before the provider is built and cannot know when a fluent configuration is finished.

### Builder types

- **`IXBuilder`** is a public interface in the package's root namespace, for example `Wiaoj.Resilience.IResilienceBuilder`. It holds `IServiceCollection Services { get; }` and only the primitive operations everything else is built on, for example `IIdentifiersBuilder.UseCodec(...)`.
- **`XBuilder`** is `internal sealed` and lives in `<Package>.DependencyInjection` or a namespace below it.
- **Conveniences are extension methods** in `XBuilderExtensions`, for example `UsePlainCodec` and `UseAesCodec` over `UseCodec`. An integration package extends the builder the same way (`UseKeyRingCodec`, `AddEntityFrameworkKeyStore`). It never needs access to the implementation.

### Namespaces

Namespaces with an Internal segment must not export public types. Expose an
intentional contract in a public namespace when a sibling assembly needs to
collaborate; keep the implementation internal. Use InternalsVisibleTo for test
assemblies, not as the default integration contract.

An extension method lives in the namespace of the type it extends:

| Extends | Namespace | Examples |
|---|---|---|
| `IServiceCollection` (`AddX`) | `Microsoft.Extensions.DependencyInjection` | `AddIdentifiers`, `AddWiaojResilience`, `AddInMemoryIdempotencyStore` |
| The package's builder (`IXBuilder`) | The builder's namespace | `IdentifiersBuilderExtensions` → `Wiaoj.Identifiers`, `ResilienceBuilderExtensions` → `Wiaoj.Resilience` |
| Another package's builder | That builder's namespace, even from a sibling package | `RedisBloomFilterBuilderExtensions` → `Wiaoj.BloomFilter`, `UseKeyRingCodec` → `Wiaoj.Identifiers` |
| A framework builder (`IHttpClientBuilder`, `IEndpointRouteBuilder`, `ModelBuilder`) | The framework's namespace | `AddOutboundNetworkPolicy` → `Microsoft.Extensions.DependencyInjection` |

Files in a framework namespace suppress the folder-mismatch analyzer:

```csharp
#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Microsoft.Extensions.DependencyInjection;
#pragma warning restore IDE0130 // Namespace does not match folder structure
```

The namespace, builder-placement and `InternalsVisibleTo` rules above are checked by
`.github/architecture/`; run `python .github/architecture/check_extension_namespaces.py`
and `python .github/architecture/check_api_boundaries.py` from the repository root.

## Unions and result types

- Model a result as a closed union of case types. Each case carries only the payload that is valid for it; do not add a `reason` enum plus optional fields that only some reasons may set.
- Prefer the native `union` declaration for cold paths and reference-type cases.
- Use the hand-written `[Union]` struct pattern when the result is on a hot path and its cases are value types. Native unions box struct cases: measured in this repository at about 44 bytes per produced decision.
- The default value must be a safe case (a rejection), or the type must document that the default is not a decision. A default must never read as "allowed".
- Keep one stored representation. Convenience properties may project from the active case, but must not duplicate its state or re-map sentinel values.
- When the wire shape must stay flat, put the conversion in one converter and keep the typed properties out of serialization.

## Packing and API validation

Every project in `Wiaoj.Publish.slnf` that is a package carries:

```xml
<EnablePackageValidation>true</EnablePackageValidation>
<PackageValidationBaselineVersion>0.3.0-alpha.1</PackageValidationBaselineVersion>
```

`dotnet pack` then compares the produced package's public API against that version on nuget.org and fails on a
break (`CP0001` type removed, `CP0002` member removed, `CP0008` interface implementation lost, `CP0021` constraint
added, `CP0003` assembly version lower than the baseline). A break is allowed only as a decision: generate the
record, read it, commit it.

```bash
touch <project>.csproj                                    # otherwise pack may skip validation as up to date
dotnet pack <project>.csproj -c Release \
  -p:ApiCompatGenerateSuppressionFile=true                # writes CompatibilitySuppressions.xml
# read the generated file, keep only what you intend to break, then pack again to confirm it is clean
```

Three things that produce confidently wrong answers here, all measured in this repo:

- **`dotnet pack` does not compile.** Build first — `dotnet build ./Wiaoj.Publish.slnf -c Release` — or pack with
  `--no-build` after an explicit build; otherwise the failure is `NU5026 … dll not found`, not an API finding.
- **A zero exit code is not evidence.** `RunPackageValidation` skips itself when the project looks up to date, so
  `touch` the csproj and grep `-v normal` output for `RunPackageValidation:`. And `Wiaoj.Identifiers.Generators`
  sits in the publish filter with `IsPackable=false`, so packing it does nothing at all and succeeds. It is not its
  own package: the source generator travels as a file inside `Wiaoj.Identifiers.Abstractions`, which packs
  `…\bin\$(Configuration)\netstandard2.0\Wiaoj.Identifiers.Generators.dll` into `analyzers/dotnet/cs`, and
  `Wiaoj.Identifiers` then passes it on with `PrivateAssets="none"`. Verified against the feed —
  `Wiaoj.Identifiers.Abstractions 0.3.0-alpha.1` contains `analyzers/dotnet/cs/Wiaoj.Identifiers.Generators.dll`,
  while `wiaoj.identifiers.generators` itself returns `BlobNotFound`. Because that path is hardcoded per
  configuration, building the generator before packing Abstractions is not optional (the same reason as the first
  bullet above).
- **On a Turkish-locale Windows machine, restore the invariant flag.** ApiCompat lowercases the package id with the
  current culture and looks for `wiaoj.ıdempotency` (dotless `ı`), which fails for every id containing a capital `I`
  with `FileNotFoundException: … nupkg not found`. Run local packs with
  `DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1`; CI is unaffected because runners use an invariant culture.

The baseline is the release train's previous version, one value for all packages: the repository publishes every
package at the same version (`publish.yml` passes a single `-p:Version` to `Wiaoj.Publish.slnf`), and each id in the
publish filter carries `0.3.0-alpha.1` on the feed. When `0.4.0-alpha.1` ships, move the baseline forward in the same
change. Do not point the baseline at a version that is not on the feed.

## Not yet aligned

These predate the rules above. Align them when you next change their public API, and remove them from this list.

- `Wiaoj.Mediator`: `AddMediator` offers only the callback overload.
- `Wiaoj.Webhooks.AspNetCore`: use nested `AddInboundReceiver` with `AddWiaojWebhooks` when configuring the webhook engine, or standalone `AddInboundReceiver` for a receiver-only host.
- `Http`, `Extensions`, `DistributedCounter`, `LoadBalancing` and `Polling`: they still mix `Preca.ThrowIf*` with the BCL `ThrowIf*` family.
