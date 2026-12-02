# Wiaoj.Http.AspNetCore

Adapters for ASP.NET Core 10 and 11. Use [Wiaoj.Http](https://github.com/wiaoj/libraries/blob/main/src/Http/Wiaoj.Http/README.md) for protocol semantics and this package for `HttpContext`, header and query integration. It references `Microsoft.AspNetCore.App` and adds no serialization, resilience, database, or result-model dependency.

## Installation

```sh
dotnet add package Wiaoj.Http.AspNetCore --prerelease
```

ASP.NET Core applications do not need a registration call. [HTTP package guide](https://github.com/wiaoj/libraries/blob/main/src/Http/README.md) · [Integration tests](https://github.com/wiaoj/libraries/blob/main/tests/Http/Wiaoj.Http.AspNetCore.Tests.Integration/README.md)

## Choose an entry point

| API | Purpose |
| --- | --- |
| ConditionalRequest.TryHandle | Explicit existence, wildcard, GET/HEAD and write preconditions (304/412) |
| ConditionalGet.TryHandle | Compatibility facade over the shared evaluator; assumes existence and defers GET/HEAD 200 stamping |
| ConditionalGetPolicy | Immutable preformatted headers reusable across requests for the same representation |
| IHeaderDictionary.AppendVary | Merge missing fields, with an allocation-free already-present fast path |
| IQueryCollection.ToCanonicalQuery | Flatten values without per-key LINQ closures and use escaped core normalization |
| IHeaderDictionary.SetEntityTag / SetCacheControl / SetVary / SetLink | Replace response fields using validated core values |
| IHeaderDictionary.AppendVary(VaryList) / AppendLink | Merge Vary fields or append validated Link values explicitly |
| IHeaderDictionary.SetAcceptLanguage / SetIfMatch / SetIfNoneMatch | Typed request-header writing, useful in adapters and tests |
| IHeaderDictionary.SetPreconditions / ReadPreconditions | Replace all four preconditions or snapshot raw header lines |

## Quick start: conditional GET with a selected representation

This example exposes a fixed public representation. In an application, resolve authorization, existence, and the relevant representation first; use the selected representation's validators and cache policy, not client input.

```csharp
using Wiaoj.Http;
using Wiaoj.Http.AspNetCore;

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

var tag = EntityTag.Strong("greeting-v1");
var cache = CacheControl.Public(60);
var policy = new ConditionalGetPolicy(tag, cache);

app.MapGet("/greeting", (HttpContext context) =>
{
    if (ConditionalRequest.TryHandle(context, resourceExists: true, policy: policy))
        return Results.Empty; // The helper already set the response status.

    context.Response.Headers.SetEntityTag(tag);
    context.Response.Headers.SetCacheControl(cache);
    return Results.Text("Hello");
});

app.Run();
```

| Outcome | Handler responsibility |
| --- | --- |
| Return `false` | Continue the ordinary response. For `ConditionalRequest`, write the normal success metadata and body yourself. |
| Return `true` | Stop writing the normal response. Depending on the inputs, the helper already selected 304, 412, or 431. |
| Ordinary routing, authorization, or validation failure | Preserve the normal outcome; do not turn a 401, 403, or read-time 404 into 304. Let the application establish that outcome before calling the helper. |

For a conditional write, evaluate before mutation. The application's persistence boundary must enforce the same revision atomically; an HTTP helper alone cannot prevent a concurrent update after the check.

## Extension surface and lifecycle

IHeaderDictionary also provides ReadEntityTag/ReadCacheControl/ReadVary/ReadLinks with the same core result
and limit contracts as HttpResponseHeaders. Presence and repeated lines remain distinct; a present empty
StringValues is not turned into absence. Extended HttpLink values with attributes can be written using
SetLink/AppendLink. All reader adapters are stateless; failed or unsupported input never yields a partial
cache policy. Their materialized output allocations are separate from prepared buffer formatting.

`HttpRequest.GetRelativeUriReference` includes PathBase, Path and the raw QueryString without using Host
or forwarded headers. It preserves encoded wire spelling; its query view follows RFC URI plus semantics.
For ASP.NET form-decoded values use `IQueryCollection.ToHttpQuery`: it retains each StringValues element,
encodes decoded names/values once, and uses ordinal-ignore-case key lookup. Empty StringValues maps to a
key-only pair. Both adapters accept explicit limits; neither performs canonical sorting or route selection.

These are transport adapters, so they remain static extension methods. They do not capture a context,
resolve services, own a clock or require AddWiaojHttp registration. There is no mutable global policy.
ConditionalRequest/ConditionalGet also remain static: selected validators, existence, policy and optional
configuration are explicit arguments through overloads. A prepared ConditionalGetPolicy is an immutable
instance, reusable across requests for the same selected representation.

Use application services for tenant-specific policy, dynamic options and external validator lookup.
The handler establishes authorization, existence and representation selection before evaluation.
An automatic middleware/filter cannot infer those decisions safely; no universal caching middleware,
service-locator extension or generic unvalidated header bag is introduced. Existing query canonicalization
is for canonical output, not a general URI/query builder.

```csharp
var links = LinkHeaderValue.Create(new LinkValue("/items?page=2", LinkHeader.RelNext));
response.Headers.SetLink(links);
response.Headers.SetCacheControl(CacheControl.Public(60));
response.Headers.AppendVary(VaryList.Of("Accept-Language", "Accept-Encoding"));

// A transport view preserving repeated lines and present-empty fields:
var incoming = request.Headers.ReadPreconditions();
var decision = PreconditionEvaluator.Evaluate(incoming, isGetOrHead, resourceExists, validators);
```

Set methods replace existing values. Empty VaryList and empty CacheControl remove the corresponding
field. SetPreconditions replaces all four fields, removing any fields absent from the typed set;
use SetIfMatch/SetIfNoneMatch to change only one. AppendVary merges case-insensitively, preserving an
already sufficient header; AppendLink appends a separate line and retains existing links. Header values
are validated completely before mutation. This is not a transaction against concurrent access or a custom
IHeaderDictionary throwing during writes; request/response headers must be owned by the current operation.

ReadPreconditions returns AspNetPreconditionHeaders, preserving each line without concatenation or
allocating a list. It retains field presence separately from the value count. Do not mutate arrays backing
StringValues while evaluating the view. Combining lines into one raw string would lose invalid-but-present
input distinctions and could change tolerant wildcard evaluation. Default view has no headers.

There is no implicit cache policy in the writers. SetEntityTag and SetCacheControl materialize their
strings; prepared ConditionalGetPolicy paths reuse cached wire values. Prepared language/link/condition
writing, already-present Vary merging and the raw header view have warmed zero-allocation regressions.
Caller-buffer formatting is supplied by the core; IHeaderDictionary itself accepts strings/StringValues.

Real Kestrel tests cover typed client writing to server parsing and typed response writing to client
reading for HTTP/1.1 and HTTP/2, including GET/HEAD, 304/412, Vary merging and no-store on 412.
The existing compression matrix retains weak shared validators and encoding-specific strong validators
under gzip, Brotli and Zstandard. No package can establish application resource existence automatically.

```csharp
using Wiaoj.Http;
using Wiaoj.Http.AspNetCore;

// Prepare once per stable representation; do not build an unbounded cache from arbitrary request keys.
var policy = new ConditionalGetPolicy(EntityTag.Strong("revision-1"),
    CacheControl.Public(60), "Accept-Language", "Accept-Encoding");

// In the handler, after establishing that this resource exists:
if (ConditionalGet.TryHandle(context, policy)) return;
context.Response.Headers.AppendVary("Accept-Language", "Accept-Encoding");
// Write the normal representation; OnStarting stamps ETag/cache headers for a final 200.
```

Both ConditionalGet overloads now use the same evaluator as ConditionalRequest, including If-Match
precedence, wildcard If-None-Match and 412 for matching write preconditions. They assume the selected
resource exists; new integrations should use ConditionalRequest with explicit existence. The raw
cache-string overload validates configuration before modifying the response, just like prepared policies.
The successful response's Vary fields remain the caller's responsibility.

AppendVary preserves an existing header when it already contains the requested fields. Otherwise it
performs one bulk merge, validating added field tokens. Prepared-policy 304 responses reuse formatted
strings; measured zero managed allocation applies to the warmed helper path, excluding context creation,
HTTP transport, policy construction and initial header dictionary allocation.

Migration: import Wiaoj.Http.AspNetCore for adapters and replace QueryCanonical.Build(request.Query)
with request.Query.ToCanonicalQuery(). Both packages target .NET 10 and .NET 11; building from source requires SDK 11.

```powershell
dotnet test --project tests/Http/Wiaoj.Http.AspNetCore.Tests.Unit/Wiaoj.Http.AspNetCore.Tests.Unit.csproj -c Release
dotnet test --project tests/Http/Wiaoj.Http.AspNetCore.Tests.Integration/Wiaoj.Http.AspNetCore.Tests.Integration.csproj -c Release
```

Integration tests use in-memory TestServer, including actual OnStarting execution, encoded query input,
method/status handling and 50 batches of 8 parallel requests for each prepared-policy response path.
Additional loopback Kestrel tests exercise HTTP/1.1 and cleartext HTTP/2, gzip/Brotli/Zstandard revalidation, encoding-specific strong validators, HEAD,
client cancellation, transport header limits and parser limits. These do not establish proxy or distributed-system behavior.

For full preconditions use `ConditionalRequest.TryHandle(context, resourceExists, policy, lastModified)`
after routing, authorization and representation selection. Stop writing when it returns true. It models existence and Last-Modified explicitly and writes
304/412 metadata immediately; 412 responses use no-store instead of the representation cache policy. A Continue result leaves normal success headers and the body to the caller.
Use the explicit options overload with `new PreconditionEvaluationOptions { Limits = limits, TimeProvider = clock }`
to produce 431 on excess aggregate precondition characters/items and control obsolete-date interpretation. Header lines are scanned through a
struct view without StringValues.ToString concatenation. The warmed multiline matching path allocates zero.

Select strong ETags per encoded representation, or use a shared weak tag for semantically equivalent
identity/gzip/Brotli/Zstandard variants. Always include Accept-Encoding in Vary when encoding varies.
Almanac's endpoint filter now evaluates conditionals after a successful handler result; this preserves
404/400 responses when wildcard conditions are supplied. Handler work therefore runs before a 304,
while serialization and response-body transmission are skipped.

Query defaults preserve key case and repeated-value order. Existing consumers requiring the previous
normalization must pass `QueryCanonicalOptions.CaseInsensitiveSorted`. Optional `HttpInputLimits`
flow through the query adapter. TryToCanonicalQuery returns Success/LimitExceeded without throwing for a limit failure. See the core README for exact policies and restrictions.

## Explicit overloads

No method or constructor has optional parameters. CancellationToken = default is the only allowed
exception, guarded by assembly-wide tests. Supply a policy, date and/or PreconditionEvaluationOptions
through the corresponding overload; null configuration is rejected. Reuse prepared options and policies.

```csharp
ConditionalRequest.TryHandle(context, exists);
ConditionalRequest.TryHandle(context, exists, policy);
ConditionalRequest.TryHandle(context, exists, policy, modified);
var options = new PreconditionEvaluationOptions { Limits = limits, TimeProvider = clock };
ConditionalRequest.TryHandle(context, exists, policy, modified, options);
request.Query.ToCanonicalQuery();
request.Query.ToCanonicalQuery(QueryCanonicalOptions.CaseInsensitiveSorted);
request.Query.ToCanonicalQuery(QueryCanonicalOptions.CaseInsensitiveSorted, limits);
```

When passing target-typed new to an overloaded configuration position, use the explicit type or a typed
local to distinguish policy/options/limits. Empty queries validate configuration without allocating an iterator.
