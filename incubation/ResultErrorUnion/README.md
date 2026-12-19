# Built-in Error cases with a C# 15 union

This source-only experiment explores a **closed set of common error cases**, not a replacement for Wiaoj's extensible `ErrorType` or a new `Result<T,TError>`. The library, public contracts, delivery format and release configuration are unchanged. It uses the real Wiaoj.Results.AspNetCore mapper via ProjectReference.

## Before and after

Before, a caller had the wire identity but no typed way to read the resource:

```csharp
Error missing = Error.NotFoundById("CatalogItem", "item-42");
if(missing.Type == ErrorType.NotFound) {
    // Only code, description and optional untyped metadata are available.
}
```

After, the native union arm carries the resource identity, without copying the public error code into it:

```csharp
if(NotFound.TryCreate("CatalogItem", "item-42", out var missing)) {
    BuiltInError error = missing;
    string? resourceId = error switch {
        NotFound value => value.ResourceId,
        Validation => null,
        LegacyError => null,
        null => null, // default(BuiltInError)
    };
    var problem = error.ToLegacy().ToProblemDetails();
}
```

A `Validation` case carries a nonempty, ordered, read-only snapshot of field/rule pairs, such as `email/format` and `quantity/positive`. It keeps the existing caller-assigned validation code and description as one public identity, not one code per field. Each case uses a `Try` factory to reject inadmissible inputs. There is no reflection, free-form data guessing, or type-dispatch in the core.

## Compatibility boundaries

- `NotFound` derives its normal code and description by calling the existing `Error.NotFoundById`; the example still returns HTTP 404 and `CatalogItem.NotFound`.
- `Validation` calls the existing `Error.Validation(code, description)`; the example still returns HTTP 400 and `Input.Invalid`. Typed issue details are **in-process only**. Projecting new fields or mapping an issue list to legacy multi-error `violations` would change the contract, so neither is done here.
- `LegacyError` is an explicit, named escape hatch for a valid existing error, including custom categories or manually coded NotFound/Validation values. It does not infer details from text, switch the existing HTTP policy, or transform metadata/cause. Do not use arbitrary unreviewed metadata as an HTTP payload or treat the escape hatch as a metadata policy. The existing mapper writes its authoritative `code` after metadata; the exception cause remains internal.
- `default(BuiltInError)` reaches the compiler-recognized `null` arm. The adapter projects `Error.Uninitialized` (HTTP 500), not a client-side problem; the producer can see and handle this accidental state separately.
- This is a native C# 15 union of three reference-case types, not a wire DTO. The compiler recognizes its cases and rejects an omitted fallback; adding an arm can break exhaustive consumer source. Replacing the public legacy struct would also affect ABI, equality, allocation and serializer behavior. Keep ordinary `Error` at published/serialized boundaries. No binary compatibility, performance, trimming or Native AOT promise for this experiment.

## Run

```sh
bash incubation/ResultErrorUnion/smoke.sh
```

Use the repository-pinned .NET 11 SDK. The offline JIT smoke uses actual project sources and both ASP.NET Core ProblemDetails projection and HTTP result execution against an in-memory response. It compares status, content type and complete JSON with the existing Error factories; the focused checks also pin the public status, code, detail, category title, type URI and instance. The build-only negative fixture requires CS8509 for an incomplete switch and CS0029 for treating raw `Error` as a union arm. The runner disables packing, baseline validation and AOT analysis for this invocation only.
