# HTTP API redesign

This revision intentionally breaks source compatibility. There are no obsolete public aliases or legacy compatibility facades. Existing scanners remain internal where useful for protocol/performance regression tests.

| Previous surface | New entry point | Preserved capabilities |
| --- | --- | --- |
| HttpReadResult<T>, public parser statuses and earlier query/header result wrappers | HttpResult<T> C# 15 union | Explicit HttpSuccess<T>/HttpAbsent/HttpInvalid/HttpUnsupported/HttpLimitExceeded/HttpNotAcceptable cases; no partial failed values |
| EntityTag parsing and formatting | EntityTag Parse/TryParse/Read | Strong/weak comparison, empty opaque tags, strict/tolerant marker, raw no-allocation matching and formatting |
| CacheControl plus CacheControlReadResult projection | CacheControl | Typed fields, full ordered directives, unknown extensions, qualified fields, large durations, editing and formatting |
| LinkValue, LinkHeaderValue, LinkHeaderReader | HttpLink, LinkHeader | Ordered/repeated links, parameters, anchors, relations, strict/tolerant diagnostics, resolution and prepared formatting |
| LinkHeader static paging formatter | LinkHeader direct formatting methods | Final-buffer paging path without intermediate models |
| AcceptLanguageHeader, AcceptLanguageValue | AcceptLanguage | Stable quality order, duplicates, q=0, explicit tolerant recovery, exact typed outgoing weights |
| LanguageMatcher and LanguageCatalog | LanguageCatalog | Prepared lookup, prefix fallback, syntactic matching, exclusions and explicit fallback |
| LanguageSelection / LanguageSelectionStatus | HttpResult<string> from Negotiate / NegotiateLanguage | Non-null selected language, not-acceptable and limit cases, tolerant recovery diagnostics |
| QueryCanonical | HttpQuery.ToCanonicalString / ReadCanonicalString | Case policy, sorted keys, optional value sorting, null policy and limits |
| HttpQueryReadResult | HttpQuery.ReadEncoded | Strict UTF-8, literal plus, repeated and key-only pairs, ordered edits and retained limits |
| Direct ReadDecodedQuery conversions | request/collection.ReadDecodedQuery or ToHttpQuery | Diagnostic results or explicit throwing conversion, case-insensitive edits, repeated decoded values and retained limits |
| HttpUriReference | HttpUriReference plus ReadEncoded/TryParseEncoded | Wire spelling, empty query/fragment presence, path segments, resolution, direct query replacement |
| RequestPreconditionSet | HttpPreconditions | Typed conditional field writing and immutable edits |
| RequestPreconditions, PreconditionFacts, RepresentationValidators, PreconditionEvaluator | HttpPreconditions.FromHeaders / Evaluate, HttpRepresentation | Existence, independent ETag/date metadata, all-method evaluation and RFC precedence |
| PreconditionEvaluationOptions | HttpPreconditionOptions | Reusable limits and injected TimeProvider |
| HttpPreconditionEvaluation / ConditionalHandling / HttpPreconditionOutcome | HttpResult<PreconditionDecision> | Continue/NotModified/PreconditionFailed domain decisions; shared HttpLimitExceeded case; guarded IsHandled adapter convenience |
| ConditionalResponse, ConditionalGetPolicy, ConditionalRequest, conditional-read helper | HandlePreconditions(HttpRepresentation, ResponseCachePolicy?) | 200 metadata, 304/412/431, Vary merge, final-status lifecycle, GET/HEAD/QUERY and writes |
| Collection-based request language helpers | request.NegotiateLanguage(LanguageCatalog) | Repeated fields, exclusions, fallback, not-acceptable vs limit failure |
| Header writers and readers | Existing adapters with new value/result types | Replace/append rules, validation before mutation, raw repeated-line reading |
| RetryAfter | Union-backed Read plus existing conveniences | Delta/date hints, explicit read failures, zero delay, monotonic countdown, rounded/clamped output |
| AuthenticationChallenges | Existing helpers plus Parse/Read | Scheme boundaries, token68, ordered parameters, raw-preserving edits and bounded reading |
| Fetch Metadata HttpHeaderReadResult<T> readers | FetchMetadataHeaderReader / ReadFetchSite, ReadFetchMode, ReadFetchDestination, ReadFetchUser | HttpResult<T> cases, raw singleton fields, strict grammar, bounded work and successful false distinct from absence |

## Intentional contract changes

- Vary Parse uses the same strict read contract as TryParse/Read; absent or malformed input throws. Use Empty or Merge for explicit construction/merging.
- Structured reads, negotiation and conditional evaluation share HttpResult<T>. Public Try methods return bool. Default union contents are null/uninitialized; missing fields produce an explicit HttpAbsent. Use case patterns and include a null arm when defaults can reach a switch.
- HttpSuccess<T> carries a non-null value and tolerant-read diagnostics. IsSuccess and typed Value/TryGetValue remain conveniences; compiler provider HasValue means any non-null union case, including failure.
- Fetch Metadata reads return HttpSuccess<T> with a FetchSite, FetchMode, FetchDestination or bool payload, or explicit HttpAbsent/HttpInvalid/HttpUnsupported/HttpLimitExceeded cases. Sec-Fetch-User ?0 is a successful false; a missing field is HttpAbsent. Adapters preserve raw physical lines and make no access-policy decision.
- Optional configuration is allowed. Null optional configuration selects documented defaults; nullable HTTP metadata still represents missing data.
- Public primitive construction uses concise factories/init properties instead of the nine-argument cache constructor.
- CacheControl.Private selects visibility without implicitly adding must-revalidate. Set MustRevalidate explicitly when desired.
- LinkHeader.Create accepts an empty collection, matching a present-empty read. HttpLink supports an empty relative target. Null link entries are rejected.
- Strict Accept-Language reading rejects malformed items and nonstandard weight syntax. Explicit tolerant reading preserves the prior reader policy and reports skipped items. Negotiation uses that tolerant reader.
- Canonicalizing a decoded ASP.NET collection retains key-only entries rather than dropping them; NullValues controls their output.
- ReadDecodedQuery returns HttpResult<HttpQuery>, matching ReadRawQuery. Use TryGetValue/Value for diagnostic reading, or ToHttpQuery for a direct throwing conversion. HttpQuery.ReadPairs provides diagnostic reading for other decoded pair sources.
- Conditional success metadata is consistently stamped on final 200 GET/HEAD, including date-only validators. There is no separate stamp-success flag.

## Validation scope

The existing protocol, formatting, allocation and transport regressions are retained. Public-API regressions exercise unified reading, cache edits with extensions/qualified fields/large durations, all-method conditional outcomes, aggregate limits, language selection, raw query/URI failures, date-only revalidation, and final-response status handling. Downstream Pagination, Querying, WellKnown, Resilience, RateLimiting and Webhooks builds/tests are checked alongside the HTTP suites.
