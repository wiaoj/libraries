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

## Baseline is empty

All recorded violations have been remediated. The former `Wiaoj.Webhooks` exception
(the `LoggerMessage` generator emitted no implementations after the namespace move,
CS8795) no longer reproduces on the current tree; the six classes were moved to
`Microsoft.Extensions.Logging` and their consumers updated. Keep the baseline empty
unless a reviewed exception is added deliberately.
