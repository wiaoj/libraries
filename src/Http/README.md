# Wiaoj HTTP libraries

Two packages for HTTP metadata in .NET. The core owns the protocol semantics; the ASP.NET Core adapter translates those semantics to framework request and response types. Use either at an application boundary without moving resource, tenant, or caching decisions into the library.

| Package | Use when you need | What it does not decide |
| --- | --- | --- |
| [Wiaoj.Http](Wiaoj.Http/README.md) | Typed validators and headers, language negotiation, query or URI construction, or an evaluator independent of ASP.NET Core | Which resource is selected, what languages exist, or where a URI is allowed to go |
| [Wiaoj.Http.AspNetCore](Wiaoj.Http.AspNetCore/README.md) | Conditional request helpers, header adapters, or query handling for ASP.NET Core | Whether a request is authorized, whether a representation exists, or whether it may be cached publicly |

Both projects target `net11.0` and are included in the repository’s [publishing solution](../../Wiaoj.Publish.slnf). The publishing solution defines what can be packed; it does not establish that a version has been published. The adapter references the core and `Microsoft.AspNetCore.App`. The core depends on the Wiaoj primitives and argument guards but not on ASP.NET Core or an application container. The adapter does not require service registration.

## Which API should I reach for?

| Task | Start here |
| --- | --- |
| Revalidate an existing GET/HEAD representation | `context.TryHandleConditionalGetOrHead(policy)` in ASP.NET Core |
| Evaluate write preconditions or supply detailed representation facts | `PreconditionEvaluator` in the core; `ConditionalRequest.TryHandle` in ASP.NET Core |
| Prepare a cache policy, entity tag, or variant metadata | `CacheControl`, `EntityTag`, `VaryList`; apply them with the typed header writers |
| Inspect upstream caching or link metadata | `HttpResponseHeaders.ReadEntityTag`, `ReadCacheControl`, `ReadVary`, and `ReadLinks`; inspect presence and status before using a value |
| Use `Accept-Language` with a supported language list | `request.TryNegotiateLanguage` in ASP.NET Core; `AcceptLanguageHeader` and `LanguageMatcher` in the core |
| Add, replace, or retain repeated URI query parameters | `HttpQuery` and `HttpUriReference`; build from raw components or explicitly parse encoded input |
| Produce a canonical, policy-controlled query string | `QueryCanonical` or `IQueryCollection.ToCanonicalQuery`; choose case, repeated-value order, and null policy deliberately |
| Emit or parse relation metadata, such as a next-page link | `LinkHeader`, `HttpLink`, and `LinkHeaderReader`; compute page tokens elsewhere |

## Integration order

1. Route, authenticate, authorize, and handle ordinary errors first. Determine what representation the request selects, whether it exists, and which validators apply.
2. Evaluate preconditions before sending a success body or committing a write. The shared evaluator follows [RFC 9110 §13.2.2](https://www.rfc-editor.org/rfc/rfc9110.html#section-13.2.2). Detecting a concurrent write at commit time remains the application's responsibility.
3. When the adapter handles the request, stop the normal body path. On continuation, write the correct success metadata and representation. Keep `Vary` consistent between normal and revalidated responses.
4. Set transport header limits as well as the parser limits relevant to your endpoints. Parse and format are not trust decisions: URI and Link APIs do not fetch, authorize redirects, or supply an outbound allow-list.

For example, a localized and compressed catalog can construct `Vary: Accept-Language, Accept-Encoding` with the adapter. The application still chooses the catalog revision, effective display language, and cache visibility. A validator shared across semantically equivalent but differently encoded responses should be weak; a strong validator identifies the encoded representation. Do not place personalized representations in a shared cache without an explicit application policy.

## Canonical values are not raw wire captures

- The reader APIs distinguish absence, present-empty fields, malformed input, unsupported models, and configured limits. Do not infer a usable policy just because a header was present.
- Cache-Control readers retain extensions. Typed projection succeeds only when the full directive set fits the typed model. Valid quoted durations are accepted as input; `max-age` and `s-maxage` are written as unquoted digits. See [RFC 9111 §5.2](https://www.rfc-editor.org/rfc/rfc9111.html#section-5.2).
- Language matching retains `q=0` exclusions. It is syntactic lookup over the supported tag forms, not a language database or CLDR resolver. Decide how to handle an entirely unacceptable request at the application level.
- Query construction preserves pair order and repeated values. Canonicalization is a separate operation. A literal `+` in an encoded URI query is not a space; ASP.NET Core's parsed query collection can already contain form-decoded values. Use the adapter that matches your input.
- Prepared values can be reused. Allocation tests apply to specific warmed operations, not to a complete HTTP request, parsing with owned output, or every toolchain and workload.

## Build and verify

Use the .NET 11 SDK and run these from the repository root:

```sh
dotnet test --project tests/Http/Wiaoj.Http.Tests.Unit/Wiaoj.Http.Tests.Unit.csproj -c Release
dotnet test --project tests/Http/Wiaoj.Http.AspNetCore.Tests.Unit/Wiaoj.Http.AspNetCore.Tests.Unit.csproj -c Release
dotnet test --project tests/Http/Wiaoj.Http.AspNetCore.Tests.Integration/Wiaoj.Http.AspNetCore.Tests.Integration.csproj -c Release
```

- [Core unit tests](../../tests/Http/Wiaoj.Http.Tests.Unit/README.md): parsing, comparison, formatting, limits and allocation contracts.
- [Adapter unit tests](../../tests/Http/Wiaoj.Http.AspNetCore.Tests.Unit/README.md) and [transport integration tests](../../tests/Http/Wiaoj.Http.AspNetCore.Tests.Integration/README.md): ASP.NET behavior, in-memory TestServer and loopback Kestrel. They do not certify proxy, CDN, or distributed cache behavior.
- [HTTP benchmark guide](../../benchmarks/Wiaoj.Benchmarks.Http/README.md): measurement scope and methodology. Measure the application path separately before claiming a throughput or latency improvement.

When changing shared HTTP behavior, add a core regression first. Add an adapter or real transport regression when the behavior depends on header-line preservation, response start, compression, or transport limits.
