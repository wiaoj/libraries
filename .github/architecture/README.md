# Extension namespace check

`check_extension_namespaces.py` enforces the `CONTRIBUTING.md` rule that an extension
method is declared in the namespace of the type it extends. It is a source scan, so it
cannot resolve generic parameters, arbitrary nested receivers or every framework type.

## Policy

- A type declared in this repository must match the namespace that declares it.
- A small explicit map covers the framework builders named in `CONTRIBUTING.md`
  (`IServiceCollection`, `IHttpClientBuilder`, `ModelBuilder`) plus `IEndpointRouteBuilder`,
  whose mapping extensions conventionally live in `Microsoft.AspNetCore.Builder`.
- Any other receiver is printed as `unresolved` and does not fail the check. This is
  deliberate for BCL types such as `ILogger`, `Task` or `RedisValue`: forcing their
  extensions into a framework namespace pollutes it and only moves the mismatch behind
  an `IDE0130` pragma. Package-owned diagnostics namespaces are the better home. An
  `unresolved` receiver that belongs to this repository or to the framework map is
  always a failure, never a note.

## Baseline

`extension-namespaces.baseline` records existing violations. The check fails for a new
violation and for a baseline entry that no longer reproduces. Regenerate it deliberately
with `--write-baseline` after reviewing the diff.

## Reported, not enforced

The six `Wiaoj.Webhooks` `ILogger` extension classes stay in their package diagnostics
namespaces and appear in the unresolved report. Moving them previously made the
`LoggerMessage` generator emit no implementations in those projects (CS8795); that is
recorded on #624 for a generator-level fix.
