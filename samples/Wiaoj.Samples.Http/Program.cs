using Wiaoj.Http;

var limits = new HttpInputLimits(4096, 32);

// Edit a literal, then step into the matching example with F11.
ShowCacheControl("public, max-age=60, stale-while-revalidate=\"30\", stale-if-error=120", limits);
ShowLinks("</items?page=2>; rel=next, malformed", limits);
ShowLanguage("tr-TR, en-US;q=0.8, en;q=0", limits);
ShowVary("Accept-Encoding, Accept-Language, accept-encoding", limits);
ShowEntityTag("W/\"version-7\"", limits);
ShowQuery("z=2&flag&a=hello+world&empty=", limits);
ShowConditional("\"old\", W/\"version-7\"", limits);

static void ShowCacheControl(string input, HttpInputLimits limits) {
    HttpHeaderReadResult<CacheControlReadResult> read = ResponseHeaderReader.ReadCacheControl([input], limits);
    Console.WriteLine($"Cache-Control: {read.Status}");
    if (!read.TryGetValue(out var directives)) return;
    Console.WriteLine($"  wire = {directives}");
    HttpValueParseStatus projection = directives.TryGetPolicy(out CacheControl policy);
    if (projection == HttpValueParseStatus.Success)
        Console.WriteLine($"  typed policy = {policy}");
    else
        Console.WriteLine($"  typed policy = {projection}");
}

static void ShowLinks(string input, HttpInputLimits limits) {
    HttpValueParseStatus strict = LinkHeaderReader.TryParse(input, out LinkReadResult strictLinks, limits, HttpParseMode.Strict);
    HttpValueParseStatus tolerant = LinkHeaderReader.TryParse(input, out LinkReadResult recovered, limits, HttpParseMode.Tolerant);
    Console.WriteLine($"Link: strict={strict} ({strictLinks.Count} links), tolerant={tolerant} ({recovered.InvalidItems} invalid)");
    foreach (HttpLink link in recovered)
        Console.WriteLine($"  {link}");
}

static void ShowLanguage(string input, HttpInputLimits limits) {
    HttpParseStatus status = AcceptLanguageHeader.TryParse(input, out IReadOnlyList<AcceptLanguageRange> preferences, limits);
    Console.WriteLine($"Accept-Language: {status}");
    if (status != HttpParseStatus.Success) return;
    string[] available = ["en-US", "en-GB", "tr-TR"];
    bool found = LanguageMatcher.TryNegotiate(preferences, available, "en-US", out string language);
    Console.WriteLine($"  selected = {(found ? language : "(none)")}");
}

static void ShowVary(string input, HttpInputLimits limits) {
    HttpHeaderReadResult<VaryList> read = ResponseHeaderReader.ReadVary([input], limits);
    Console.WriteLine($"Vary: {read.Status}");
    if (read.TryGetValue(out var fields))
        Console.WriteLine($"  wire = {fields}; wildcard = {fields.IsAny}");
}

static void ShowEntityTag(string input, HttpInputLimits limits) {
    HttpHeaderReadResult<EntityTag> read = ResponseHeaderReader.ReadEntityTag([input], limits, HttpParseMode.Strict);
    Console.WriteLine($"ETag: {read.Status}");
    if (read.TryGetValue(out var tag))
        Console.WriteLine($"  wire = {tag}");
}

static void ShowQuery(string input, HttpInputLimits limits) {
    HttpQueryReadResult result = HttpQuery.ReadEncoded(input, limits);
    Console.WriteLine($"Query component (without '?'): {result switch {
        HttpQuery => "Success",
        InvalidQueryEncoding => "Invalid encoding",
        QueryLimitExceeded => "Limit exceeded",
        _ => "Uninitialized result"
    }}");
    if (result is not HttpQuery ordered) return;
    QueryCanonicalOptions policy = new() { NullValues = QueryNullValueHandling.KeyOnly };
    var pairs = ordered.Select(pair => new KeyValuePair<string, string?>(pair.Name, pair.Value));
    HttpParseStatus canonicalStatus = QueryCanonical.TryBuild(pairs, out string canonical, policy, limits);
    Console.WriteLine($"  ordered = {ordered}");
    Console.WriteLine($"  canonical = {(canonicalStatus == HttpParseStatus.Success ? canonical : canonicalStatus.ToString())}");
}

static void ShowConditional(string ifNoneMatch, HttpInputLimits limits) {
    RequestPreconditions conditions = new() { IfNoneMatch = ifNoneMatch };
    RepresentationValidators selected = new(EntityTag.Strong("version-7"));
    PreconditionEvaluationOptions options = PreconditionEvaluationOptions.Default with { Limits = limits };
    PreconditionFacts get = new(PreconditionMethod.GetOrHead, resourceExists: true, validators: selected);
    PreconditionFacts query = new(PreconditionMethod.Query, resourceExists: true, validators: selected);
    HttpParseStatus getStatus = PreconditionEvaluator.TryEvaluate(conditions, get, options, out PreconditionResult getDecision);
    HttpParseStatus queryStatus = PreconditionEvaluator.TryEvaluate(conditions, query, options, out PreconditionResult queryDecision);
    Console.WriteLine($"If-None-Match: GET/HEAD = {getStatus}/{getDecision}; QUERY = {queryStatus}/{queryDecision}");
}
