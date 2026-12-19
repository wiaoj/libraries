# Extension namespace check

`check_extension_namespaces.py` enforces the `CONTRIBUTING.md` rule that an extension
method is declared in the namespace of the type it extends. It is a source scan, so it
cannot resolve generic parameters, arbitrary nested receivers or every framework type.

## Policy

- A type declared in this repository must match the namespace that declares it.
- A small explicit map covers the framework builders named in `CONTRIBUTING.md`
  (`IServiceCollection`, `IHttpClientBuilder`, `ModelBuilder`, `ILogger`).
- Any other receiver is printed as `unresolved` and does not fail the check. This is
  deliberate for types such as `IEndpointRouteBuilder`: its mapping extensions
  conventionally live in `Microsoft.AspNetCore.Builder`, while the type itself is
  declared in `Microsoft.AspNetCore.Routing`. Moving them to `Routing` broke the
  ASP.NET Core test consumers, so the ambiguity is reported for review instead of
  being decided by the checker.

## Baseline

`extension-namespaces.baseline` records existing violations. The check fails for a new
violation and for a baseline entry that no longer reproduces. Regenerate it deliberately
with `--write-baseline` after reviewing the diff.

## Accepted exception

The six `Wiaoj.Webhooks` `ILogger` extension classes stay in their package diagnostics
namespaces. Moving them to `Microsoft.Extensions.Logging` makes the `LoggerMessage`
source generator stop emitting the partial implementations (CS8795) in those projects,
while the same move works in `Wiaoj.Polling`, `Wiaoj.Resilience`,
`Wiaoj.BloomFilter` and `Wiaoj.DistributedCounter`. Resolve this with a generator fix or
an explicit wrapper before removing those baseline entries.
