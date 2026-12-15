# Wiaoj.Http

HTTP values and protocol decisions for .NET 11 / C# 15, independent of ASP.NET Core. The core does not send requests, select resources, authorize access, or choose cache visibility.

## Start with the value you need

```csharp
using Wiaoj.Http;

var query = HttpQuery.Empty.Append("tag", "http").Append("tag", "caching");
var tag = EntityTag.Weak("catalog-v42");
var cache = CacheControl.Public(TimeSpan.FromMinutes(1));
var links = LinkHeader.Create(HttpLink.Create("/items?page=2", "next"));
```

| Task | Entry point |
| --- | --- |
| Entity tags and strong/weak comparison | `EntityTag` |
| Cache metadata, including extension directives | `CacheControl` |
| Ordered links, relations, anchor and parameters | `HttpLink`, `LinkHeader` |
| Accept-Language reading and typed construction | `AcceptLanguage` |
| Language lookup and negotiation | `LanguageCatalog` |
| Ordered query pairs and explicit canonicalization | `HttpQuery` |
| Encoded URI references and query replacement | `HttpUriReference` |
| Conditional headers and protocol evaluation | `HttpPreconditions`, `HttpRepresentation` |
| Retry hints and monotonic countdowns | `RetryAfter` |
| Authentication challenge reading and editing | `AuthenticationChallenges` |
| Fetch Metadata request fields | `FetchMetadataHeaderReader` |

## One result union

`Read`, language negotiation and conditional evaluation return the same compiler-recognized `HttpResult<T>` union. Its cases are `HttpSuccess<T>`, `HttpAbsent`, `HttpInvalid`, `HttpUnsupported`, `HttpLimitExceeded`, and `HttpNotAcceptable`. Type patterns select cases; C# 15 checks that switches cover them all:

```csharp
var read = EntityTag.Read(rawHeader);
var message = read switch {
    HttpSuccess<EntityTag>(var tag) => tag.OpaqueTag,
    HttpAbsent => "No field was supplied",
    HttpInvalid => "Malformed field",
    HttpUnsupported => "Unsupported value",
    HttpLimitExceeded => "Configured limits exceeded",
    HttpNotAcceptable => "No acceptable representation",
    null => "Uninitialized result"
};
Console.WriteLine(message);
```

`default(HttpResult<T>)` has null union contents: it is **uninitialized**, distinct from the explicit `HttpAbsent` returned for missing input. Include a `null` arm when defaults can reach your switch. Avoid a discard arm so adding a new case remains a compiler warning. An empty input remains present and is evaluated according to the field's grammar.

`HttpSuccess<T>` owns a non-null payload and optional `HttpReadDiagnostics`. Use `result is HttpSuccess<T>(var value)` or two-output deconstruction `(var value, var diagnostics)` for recovery counts. Null payload construction and conversion of a default/uninitialized success case are rejected. `result.IsSuccess`, typed `Value` and `TryGetValue(out T)` remain conveniences; failed or default results never expose a partial value. `GetValueOrThrow` throws `ArgumentException` for limits, `FormatException` for other explicit failures, and `InvalidOperationException` for an uninitialized result.

The custom `[Union]` struct uses inline storage and the compiler's non-boxing access pattern, including value-type payloads. Its nested `IUnionMembers` provider keeps union object access separate from typed access: provider `HasValue` means **any non-null case**, including a failure. Use `IsSuccess` to test success. Explicitly accessing the provider as an interface/object can box; ordinary case/null patterns and typed extraction avoid that cost.

`Parse` returns a value or throws, and `TryParse` returns `bool`, using the same union-backed readers. Query/URI methods use the explicit `ParseEncoded`, `TryParseEncoded`, and `ReadEncoded` names.

Typed `HttpResponseHeaders` readers expose the same result: `ReadEntityTag`, `ReadCacheControl`, `ReadVary`, and `ReadLinks`. They use raw nonvalidated field lines, retaining absence, empty fields, repeated lines, and aggregate limits.

Strict readers are the default where a mode is offered. Use `HttpParseMode.Tolerant` explicitly for recovery. `Diagnostics.InvalidItems`, `UnsupportedItems`, and `IgnoredParameters` report recovery without masquerading as an unqualified success. Link recovery skips whole items; duplicate singleton parameters retain their first occurrence. Language negotiation deliberately uses the tolerant language reader and retains the existing syntactic lookup policy.

`HttpInputLimits` bounds parser work. Omitted limits are unlimited; set transport limits independently. A parser does not impose an origin, redirect, tenant, or authorization policy.

## Cache-Control: read and write the same model

```csharp
var cache = CacheControl.Parse(
    "private=\"Set-Cookie\", max-age=60, custom=yes");
Console.WriteLine(cache.MaxAge); // 60 seconds
Console.WriteLine(cache.ReadDuration("max-age").Value); // TimeSpan
var updated = cache with { MaxAge = 120 }; // keeps qualified private and custom
```

`Directives` retains ordered extensions, quoted values, field-qualified directives, and durations exceeding Int32. The nullable integer convenience properties represent Int32 seconds; use `ReadDuration` to distinguish an absent duration from one outside a typed range. An unrepresentable duration reports `Unsupported` without discarding its text. `WithDirective` replaces a named directive; `WithoutDirective` removes it. Known init properties replace only their own directives, retaining other metadata. Setting visibility replaces either public/private form.

Factories accept seconds or whole-second `TimeSpan` values. `Private()` selects private visibility without adding must-revalidate; request that directive explicitly. New typed policies use stable formatting and no-store precedence. Parsed values retain the full directive list; canonical output preserves semantics rather than original whitespace, quoting, or casing. Contradictory supported directives and malformed numeric values are rejected.

## Fetch Metadata

`FetchMetadataHeaderReader` reads raw HTTP field values after the transport has split header names
from values. It does not parse an entire request. Pass `null` for a missing field and preserve
each line for a present field; do not take the first value or split on commas.

```csharp
var limits = new HttpInputLimits(maxCharacters: 128, maxItems: 1);
var site = FetchMetadataHeaderReader.ReadSite(["same-origin"], limits);
var mode = FetchMetadataHeaderReader.ReadMode(["navigate"], limits);
var destination = FetchMetadataHeaderReader.ReadDestination(["document"], limits);
var user = FetchMetadataHeaderReader.ReadUser(["?1"], limits);

if (site is HttpSuccess<FetchSite>(var relationship)) {
    Console.WriteLine(relationship); // SameOrigin
}
```

| Field | Typed result |
| --- | --- |
| `Sec-Fetch-Site` | `FetchSite` (including the explicit `none` token) |
| `Sec-Fetch-Mode` | `FetchMode` |
| `Sec-Fetch-Dest` | `FetchDestination` (the `empty` token is a value, not an empty field) |
| `Sec-Fetch-User` | `bool`: `?1` is true, `?0` is false. The browser send algorithm emits only `?1` or omits the field. |

All four readers return `HttpResult<T>`. A missing field returns `HttpAbsent`; present-empty, repeated, comma-joined, or malformed values
return `HttpInvalid`. For the three token fields, a syntactically valid but unrecognized token
returns `HttpUnsupported`. Known tokens are case-sensitive. HTTP OWS (space and tab) is accepted
at the edges only. Limits apply to raw characters (before trimming) and raw field lines, per
header; when exceeded, the result is `HttpLimitExceeded`. Omitted or null limits use `HttpInputLimits.Unlimited`. A missing `Sec-Fetch-User` is `HttpAbsent`,
while `?0` is `HttpSuccess<bool>(false)`. These results describe wire values,
not browser identity, trust, or an authorization decision.

References: [Fetch Metadata §2](https://www.w3.org/TR/fetch-metadata/#headers),
[Fetch request modes and destinations](https://fetch.spec.whatwg.org/#requests),
and [RFC 9651](https://www.rfc-editor.org/rfc/rfc9651.html).

## Conditional requests

```csharp
using System.Net.Http;

var representation = HttpRepresentation.Existing(
    entityTag: EntityTag.Strong("revision-7"),
    lastModified: modifiedAt);
var conditions = HttpPreconditions.FromHeaders(ifNoneMatch: rawIfNoneMatch);
var evaluation = conditions.Evaluate(HttpMethod.Get, representation);
// HttpSuccess<PreconditionDecision>: Continue, NotModified or PreconditionFailed.
// A configured work limit produces the common HttpLimitExceeded case.
```

`HttpRepresentation.Missing` expresses absence independently of missing validators. Existing representations may have an entity tag, a last-modified timestamp, both, or neither. A supplied default-invalid entity tag is rejected. Prepare and reuse stable representations to reuse their formatted metadata.

Use `HttpPreconditions.Empty.WithIfMatch(...)` / `WithIfNoneMatch(...)` / date methods to construct validated outgoing fields. `FromHeaders` captures single raw conditional fields, preserving malformed-but-present input for evaluation. Writers revalidate captured fields before any header mutation; malformed captures can be evaluated but cannot be emitted. For repeated lines, use an adapter or implement `IPreconditionHeaders`; the generic evaluator accepts struct views without boxing.

Evaluation retains RFC 9110 precondition ordering, strong If-Match, weak If-None-Match, second precision, obsolete HTTP dates, explicit existence, and aggregate limits before matching. GET/HEAD can produce 304; QUERY and other methods produce 412 for matching If-None-Match. `HttpPreconditionOptions` supplies limits and a deterministic `TimeProvider`.

Evaluate after routing, authorization, and representation selection, before a success body or mutation. Atomic revision checks remain the persistence boundary's responsibility. Range/If-Range and historical validator metadata remain outside this evaluator.

## Query and URI

Query edits preserve repeated values and pair order. Null is key-only; empty strings retain `=`. `Set` replaces all matching keys at the first match. Canonicalization is explicit:

```csharp
var canonical = query.ToCanonicalString(new() {
    LowercaseKeys = true,
    SortValues = true,
    NullValues = QueryNullValueHandling.KeyOnly
});
var bounded = query.ReadCanonicalString(limits: new(4096, 32));
```

`ReadEncoded` takes a query component without `?`, strictly decodes percent-encoded UTF-8, and treats `+` as a literal plus. Raw component constructors encode `%` as data. Empty raw segments count toward limits. Query limits survive edits; canonicalization uses its own explicit case, repeated-value, and null policy.

`HttpUriReference` preserves encoded spelling and the presence of bare `?`/`#` until edits. `WithQuery(Empty)` retains `?`; `WithoutQuery()` removes it. `FromPath` retains slash boundaries; `FromPathSegments` encodes slashes inside a segment. Explicit resolution removes dot segments. `FormatWithQueryParameters` and its buffer counterpart retain the direct formatting path for repeated URI generation.

## Languages and links

```csharp
var languages = LanguageCatalog.Create("tr", "en", "zh-Hant");
var selected = languages.Negotiate("tr-TR, en;q=0", fallback: "en");
if (selected is HttpSuccess<string>(var language))
    Console.WriteLine(language.ToUpperInvariant()); // non-null success payload

// Typed outgoing header: strings validate tags (or "*"), weights use exact thousandths.
var preferences = AcceptLanguage.Create(
    new AcceptLanguagePreference("tr-TR"),
    new AcceptLanguagePreference("en", new HttpQuality(500)),
    new AcceptLanguagePreference("*", HttpQuality.Zero));
using var request = new HttpRequestMessage(HttpMethod.Get, "https://example.com/greeting");
request.Headers.SetAcceptLanguage(preferences); // tr-TR, en;q=0.5, *;q=0
```

Language negotiation returns `HttpResult<string>`: a selected language is `HttpSuccess<string>`, exclusions can produce `HttpNotAcceptable`, and bounded work can produce `HttpLimitExceeded`. Tolerant recovery diagnostics accompany a successful selection. Matching retains q=0 exclusions, most-specific range precedence, duplicate-zero ties, and parent fallback. Fallback cannot override exclusions. Lookup uses the supported LanguageTag subset, without CLDR/likely-subtag data. Typed outgoing preferences use exact `HttpQuality` thousandths; tolerant reading retains the established numeric tolerance. `LanguageCatalog.TryLookup` remains the prepared allocation-free lookup path.

`LinkHeader.Read` produces the same immutable collection used for writing. `HttpLink` retains ordinary parameters, repeated hreflang, multiple relations, and context-changing anchor values. `Resolve` returns both target and context; target and anchor resolve independently against the representation URI. Extended RFC 8187 parameters remain unsupported. No link is followed automatically.

```csharp
var read = LinkHeader.Read("</items?page=2>; rel=\"next\"; anchor=\"/catalog\"", new(4096, 32));
if (read.TryGetValue(out var links)) {
    foreach (var link in links) {
        if (!link.ContainsRelation("next")) continue;
        var resolved = link.Resolve(new Uri("https://example.com/items?page=1"));
        Console.WriteLine(resolved.Target);  // https://example.com/items?page=2
        Console.WriteLine(resolved.Context); // https://example.com/catalog
    }
}
```

## Retry and authentication

`RetryAfter.GetDelay(headers)` uses the system clock; its clock overload supports deterministic tests. Delta zero is a usable hint. `Capture` returns a process-local monotonic countdown. `ToDeltaSeconds` rounds up and clamps to the platform header range. These helpers do not schedule, sleep, or choose retry eligibility.

`RetryAfter.Read(headers, clock, limits)` and its raw-string overload return `HttpResult<TimeSpan>`, distinguishing absent, malformed, unsupported numeric range and exceeded limits. The diagnostic reader clamps elapsed HTTP dates to a successful zero delay. The nullable `GetDelay` convenience retains its existing null result for elapsed dates.

`AuthenticationChallenges.Parse`/`TryParse`/`Read` accept a single string or physical field lines, with optional limits. They preserve scheme boundaries, token68 credentials, ordered named parameters, and quoted escapes. Typed null inputs mean absence; an empty string is a present empty list. When passing a null literal, cast to `string?` or `IEnumerable<string>?` to select the intended overload. `TryAddParameter` retains its exact-name, duplicate, raw-text, and token68 editing rules; it does not interpret credentials or choose schemes.

```csharp
AuthenticationChallenges.TryParse("Bearer realm=\"api\"", out var challenges, new(4096, 32));

// Keep the original physical fields for raw-preserving edits, including token68 and spacing.
if (response.Headers.NonValidated.TryGetValues("WWW-Authenticate", out var raw)) {
    string[] fields = raw.ToArray();
    var read = AuthenticationChallenges.Read(fields, new(4096, 32));
    if (read.IsSuccess && AuthenticationChallenges.TryAddParameter(
            fields, "Bearer", "hint", "use a fresh token", out var edited)) {
        response.Headers.Remove("WWW-Authenticate");
        response.Headers.TryAddWithoutValidation("WWW-Authenticate", edited);
    }
}
```

## Performance and verification

Immutable prepared values cache wire output. Concrete `TryFormat` methods keep the no-partial-write contract and caller-buffer paths. Formatting parsed unedited cache values, prepared headers, and warmed conditional evaluation retain allocation regressions. Construction and materializing readers allocate owned storage; editing parsed cache values can allocate. No shared formatting interface or required DI registration is introduced.

Run the core suite with the .NET 11 SDK:

```sh
dotnet test --project tests/Http/Wiaoj.Http.Tests.Unit/Wiaoj.Http.Tests.Unit.csproj -c Release
```

See [ASP.NET Core integration](../Wiaoj.Http.AspNetCore/README.md), the [feature migration map](../MIGRATION.md), and the [benchmark scope](../../../benchmarks/Wiaoj.Benchmarks.Http/README.md).

### Request Origin

`HttpOrigin.Read` preserves absent, invalid, unsupported, and explicit opaque `null` separately.
`IsSameOrigin` compares HTTP(S) scheme, host and effective port; an opaque or uninitialized
origin never matches. Pass one raw field line with an ASCII host (IDNA form where needed).
ASP.NET Core exposes `ReadOrigin()` and `HasForwardingHeaders()` on `IHeaderDictionary`.
The latter tests only for the presence of Forwarded or X-Forwarded-For, not their provenance
or trustworthiness. None of these helpers decide authorization.
