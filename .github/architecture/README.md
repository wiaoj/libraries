# Architecture checks

Two source-scan checks enforce the namespace and API-surface rules in
`CONTRIBUTING.md`. They read declarations from C#, not compiled symbols, so each
section states exactly what it can and cannot prove.

Run them from the repository root:

```sh
python .github/architecture/test_extension_namespaces.py
python .github/architecture/check_extension_namespaces.py
python .github/architecture/test_api_boundaries.py
python .github/architecture/check_api_boundaries.py
```

## Extension namespace check

`check_extension_namespaces.py` enforces the rule that an extension is declared
in the namespace of the type it extends. It is a source scan, so it cannot
resolve arbitrary framework types or unconstrained type parameters.

## Policy

- A type declared in this repository must match the namespace that declares it.
- Namespaces are resolved per member from the enclosing namespace block, not per
  file, so one file may mix namespaces.
- A small explicit map covers the framework builders named in `CONTRIBUTING.md`
  (`IServiceCollection`, `IHttpClientBuilder`, `ModelBuilder`) plus
  `IEndpointRouteBuilder`, whose mapping extensions conventionally live in
  `Microsoft.AspNetCore.Builder`.
- `global::`, `using X = Y;` aliases, `ref`/`in`/`out`/`scoped` receivers,
  nullable annotations and one level of constructed generics are normalized
  before resolution. A qualified receiver disambiguates a type name declared in
  more than one namespace.
- Any other receiver is printed as `unresolved` for review and does not fail the
  check. This is deliberate for BCL types such as `ILogger`, `Task` or
  `RedisValue`: forcing their extensions into a framework namespace pollutes it
  and only moves the mismatch behind an `IDE0130` pragma. Package-owned
  diagnostics namespaces are the better home. Comments and literals are masked
  before matching, and the scan never silently skips a `this` parameter: array,
  pointer and tuple shapes it cannot normalize are reported as unresolved too.
  A repository or framework receiver that can be resolved goes through the same
  comparison; an ambiguous or unconstrained one is reported, not guessed.

## Baseline

`extension-namespaces.baseline` records existing violations. The check fails for
a new violation and for a baseline entry that no longer reproduces. Regenerate it
deliberately with `--write-baseline` after reviewing the diff.

## Reported, not enforced

The six `Wiaoj.Webhooks` `ILogger` extension classes stay in their package
diagnostics namespaces and appear in the unresolved report. Moving them
previously made the `LoggerMessage` generator emit no implementations in those
projects (CS8795); that is recorded on #624 for a generator-level fix.

## Public API boundary check

`check_api_boundaries.py` enforces the exported-surface, builder-placement and
`InternalsVisibleTo` rules. It walks `src/` and finds each project's
`RootNamespace` (falling back to `AssemblyName`, then the project file name).

## Policy

- **Internal namespace exports.** An exported type declared under an exact
  `Internal` namespace segment is a violation. A nested `public` type counts as
  exported only when every enclosing type is exported too; `public` members of an
  internal type are not.
- **Builder interfaces.** An `I*Builder` interface must be `public` and live in
  the package contract namespace. The contract may be the project root or a
  shared family namespace that is a prefix of it, because abstractions and
  runtime assemblies share namespaces such as `Wiaoj.LoadBalancing`.
- **Builder implementations.** A type that implements `I*Builder` (except the
  generic `IBuilder<T>`/`IAsyncBuilder<T>` helpers) must be `internal sealed` and
  live under a contract prefix's `DependencyInjection` namespace or below.
- **InternalsVisibleTo.** Friends that are test assemblies (a `Tests` segment),
  benchmark assemblies (`Wiaoj.Benchmarks.*`) or the mocking proxy
  `DynamicProxyGenAssembly2` are allowed. Every other production friend is
  reported. Approved exceptions go in `internals-visible-to.allowlist`, one
  assembly per line with an `# owner: narrow rationale` comment; an entry without
  that comment fails the check, and an entry that no longer appears is stale.

## Baseline

`api-boundaries.baseline` records the current violations, including the production
`InternalsVisibleTo` friends that are not yet approved. The check fails for a new
violation and for a baseline entry that no longer reproduces. Regenerate it with
`--write-baseline` after reviewing the diff; do not remove an entry to get green.

## Not automated

- **Implementation leaks through public signatures** (generic arguments,
  constraints, delegates, base types, attributes) need semantic symbols. A source
  scan sees the declaration text but not what a type resolves to.
- **The exact package contract root** is a design decision. The check accepts a
  project root or any prefix of it as the contract namespace and reports the rest;
  it cannot tell that a new subnamespace is the intended contract home.
- **Full receiver semantics.** Source scanning resolves simple aliases and
  qualified names, not every overload, type inference result or unconstrained
  type parameter. Those are printed as `unresolved` for review rather than
  silently skipped.
- **Whether a production friend is necessary** is an ownership decision. The
  check rejects new unapproved friends and keeps the current inventory in the
  baseline; approving one is an explicit allowlist line with a rationale.

## CI

`.github/workflows/release-input-regression.yml` runs both test suites and both
checks on pull requests that touch `src/**`, the architecture scripts or the
release inputs.
