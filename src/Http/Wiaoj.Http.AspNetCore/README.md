# Wiaoj.Http.AspNetCore

ASP.NET Core 11 adapters for Wiaoj.Http. No service registration is required.

## Conditional responses

Prepare stable metadata once, then call the adapter after authorization and representation selection:

```csharp
using Wiaoj.Http;
using Wiaoj.Http.AspNetCore;

var representation = HttpRepresentation.Existing(EntityTag.Weak("catalog-v42"));
var cache = new ResponseCachePolicy {
    CacheControl = CacheControl.Public(TimeSpan.FromMinutes(1)),
    Vary = VaryList.Of("Accept-Language")
};

app.MapGet("/catalog", (HttpContext context) => {
    var handling = context.HandlePreconditions(representation, cache);
    if (handling.IsHandled) return Results.Empty;
    return Results.Text("catalog");
});
```

`HandlePreconditions` returns `HttpResult<PreconditionDecision>`. Successful decisions are `Continue`, `NotModified`, or `PreconditionFailed`; a configured work limit is the common `HttpLimitExceeded` case. The adapter writes 304, 412, and 431 respectively. The `IsHandled` extension property means stop the normal operation/body path. It is false only for a successful `Continue`; default/uninitialized results, unexpected shared failure cases and unknown decision values throw a contract error.

Representation metadata and cache policy are independent. `HttpRepresentation.Existing(lastModified: date)` works without an ETag or cache policy. `Missing` preserves wildcard existence semantics. All methods use the same evaluator; QUERY is not classified as GET/HEAD. Write preconditions must run before mutation, and persistence must still enforce the revision atomically.

The [runnable PUT sample](../../../samples/Wiaoj.Samples.Http.AspNetCore/README.md) selects an existing snapshot or `Missing`, checks conditions before reading a body, then compares and writes the selected revision under a lock. A failed comparison returns 412. Successful PUT responses explicitly write the **new** persisted ETag; `HandlePreconditions` never stamps the pre-write validator onto write success. Run it with `--verify` to exercise the typed client through loopback Kestrel.

On a continued GET/HEAD, the adapter stamps validators and supplied cache metadata only if the final response is 200. It preserves subsequent ordinary error responses. On 304 it writes selected metadata immediately. On 412 it writes no-store and retains relevant validators/Vary. Existing Vary fields are merged. No cache visibility is inferred when cache metadata is absent. Calls after the response has started fail before mutation.

Supply limits or a test clock using `HttpPreconditionOptions`. Default parser limits are unlimited; transport byte/header limits are configured separately. Authorization, representation selection, cache lifetimes, and encoding-specific validators remain application decisions.

## Languages

```csharp
var languages = LanguageCatalog.Create("en", "tr");
var selection = context.Request.NegotiateLanguage(
    languages, fallback: "en", limits: new(4096, 32));
if (selection is HttpSuccess<string>(var language))
    Console.WriteLine(language.ToUpperInvariant());
```

Negotiation returns `HttpResult<string>`, using `HttpSuccess<string>`, `HttpNotAcceptable`, or `HttpLimitExceeded`. It does not change culture, status, Content-Language, or Vary. Fallback cannot override q=0 exclusions. Include Accept-Language in your cache policy when it selects a representation.

## Headers

`SetEntityTag`, `SetCacheControl`, `SetVary`, `SetLink`, `SetAcceptLanguage`, and `SetPreconditions` write validated core values. Set replaces; AppendVary merges; AppendLink appends. SetPreconditions replaces all four conditional fields, removing absent ones. Other per-field methods change only the named field.

`ReadEntityTag`, `ReadCacheControl`, `ReadVary`, and `ReadLinks` return `HttpResult<T>`, preserving missing/empty/repeated fields and parser limits. Link recovery requires explicit tolerant mode and reports diagnostics. Cache-Control readers return the full CacheControl model directly.

`ReadPreconditions` returns a raw struct view for `HttpPreconditions.Evaluate`. It preserves repeated lines and present-empty fields without joining them. Do not mutate backing header values during evaluation.

## Read Fetch Metadata request headers

The adapter reads `HttpContext.Request.Headers` without combining repeated lines and delegates
to the [core Fetch Metadata readers](../Wiaoj.Http/README.md#fetch-metadata). No DI registration
or middleware is required.

```csharp
using Wiaoj.Http;
using Wiaoj.Http.AspNetCore;

var headers = context.Request.Headers;
var limits = new HttpInputLimits(maxCharacters: 128, maxItems: 1);
var site = headers.ReadFetchSite(limits);
var mode = headers.ReadFetchMode(limits);
var destination = headers.ReadFetchDestination(limits);
var user = headers.ReadFetchUser(limits);
```

Omitted or null limits use `HttpInputLimits.Unlimited`. Each reader returns `HttpResult<T>`; match
`HttpSuccess<T>` or use `TryGetValue` before reading `Value`. In particular, an absent `Sec-Fetch-User`
is `HttpAbsent`, while `?0` is `HttpSuccess<bool>(false)`.
The adapter does not authorize requests.

## Query and URI

| Input/intent | API |
| --- | --- |
| Encoded request query, with URI literal-plus semantics | `request.ReadRawQuery()` |
| Values already decoded by ASP.NET Core | `request.ReadDecodedQuery()` or `request.Query.ReadDecodedQuery()` |
| Direct conversion of decoded values, throwing on failure | `request.ToHttpQuery()` or `request.Query.ToHttpQuery()` |
| Canonical output under an explicit policy | `request.Query.ToCanonicalQuery(options)` |
| Canonical output with diagnostics | `request.Query.ReadCanonicalQuery(options, limits)` |
| Relative request URI without trusting Host | `request.GetRelativeUriReference()` |

Both raw and decoded readers return `HttpResult<HttpQuery>`. `ToHttpQuery` is the explicit throwing conversion for decoded values. Decoded query adapters retain repeated values and use case-insensitive name lookup. An empty StringValues is key-only; empty strings retain `=`. ASP.NET parsing may already merge or normalize those distinctions. Raw reading keeps literal `+`; decoded reading treats ASP.NET's existing spaces and plus signs as data without decoding a second time. Invalid UTF-16 produces `HttpInvalid`, exceeded limits produce `HttpLimitExceeded`, and neither exposes partial pairs. Request reading checks the raw query length before decoding; both decoded overloads enforce encoded output limits and retain them through edits.

```csharp
var read = request.ReadDecodedQuery(new(4096, 32));
if (read is HttpSuccess<HttpQuery>(var query))
    Console.WriteLine(query.Set("page", "2"));
else if (read is HttpLimitExceeded)
    Console.WriteLine("Query limits exceeded");
else if (read is HttpInvalid)
    Console.WriteLine("Invalid decoded query data");
// Or, for trusted data where exceptions are desired:
var converted = request.Query.ToHttpQuery();
```

Canonicalization does not recover spelling or order discarded by framework parsing; it is not an application cache-key policy.

See the [runnable sample](../../../samples/Wiaoj.Samples.Http.AspNetCore/Program.cs), [core guide](../Wiaoj.Http/README.md), and [migration map](../MIGRATION.md).

```sh
dotnet test --project tests/Http/Wiaoj.Http.AspNetCore.Tests.Unit/Wiaoj.Http.AspNetCore.Tests.Unit.csproj -c Release
dotnet test --project tests/Http/Wiaoj.Http.AspNetCore.Tests.Integration/Wiaoj.Http.AspNetCore.Tests.Integration.csproj -c Release
```

Tests cover TestServer and loopback Kestrel, HTTP/1.1 and HTTP/2, GET/HEAD, concurrent reuse, compression variants, response lifecycle, and transport limits. They do not certify proxy/CDN behavior.
