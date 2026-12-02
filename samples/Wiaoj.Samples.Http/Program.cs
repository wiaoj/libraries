using System.Globalization;
using System.Text.Json;
using Wiaoj.Http;

const int MaxCharacters = 4096;
const int MaxItems = 32;
var limits = new HttpInputLimits(MaxCharacters, MaxItems);

(string Key, string Preset)[] demos = [
    ("cache", """public, max-age=60, stale-while-revalidate="30", stale-if-error=120"""),
    ("link", "</items?page=2>; rel=\"next\"; title=\"Page 2, more items\", </items?page=1>; rel=\"prev\""),
    ("language", "tr-TR, en-US;q=0.8, en;q=0, *;q=0.1"),
    ("vary", "Accept-Encoding, Accept-Language, accept-encoding"),
    ("etag", "W/\"version-7\""),
    ("query", "?z=2&flag&a=%C4%B0&a=hello+world&empty="),
    ("conditional", "\"old\", W/\"version-7\""),
];

if (args is ["--presets"]) {
    bool success = true;
    foreach (var (key, preset) in demos)
        success &= Run(key, preset);
    return success ? 0 : 1;
}

if (args is ["--stdin", var example] && demos.Any(d => d.Key == example))
    return ReadInput(out string? piped) && piped is not null && Run(example, piped) ? 0 : 1;

if (args.Length != 0) {
    Console.Error.WriteLine("Usage: no arguments | --presets | --stdin <cache|link|language|vary|etag|query|conditional>");
    return 2;
}

Console.WriteLine($"Wiaoj.Http parser playground ({MaxCharacters} characters and {MaxItems} items per example).");
while (true) {
    for (int i = 0; i < demos.Length; i++)
        Console.WriteLine($"  {i + 1}. {demos[i].Key}");
    Console.Write("Choose an example, or 0 to exit: ");
    if (!ReadInput(out string? selection))
        continue;
    if (selection is null || selection.Trim() == "0")
        return 0;
    if (!int.TryParse(selection, out int choice) || choice < 1 || choice > demos.Length) {
        Console.WriteLine("Enter one of the listed numbers.");
        continue;
    }
    var (key, preset) = demos[choice - 1];
    Console.WriteLine($"Preset: {preset}");
    Console.Write("Enter a value, or press Enter to use the preset: ");
    if (!ReadInput(out string? value))
        continue;
    if (value is null)
        return 0;
    Run(key, value.Length == 0 ? preset : value);
    Console.WriteLine();
}

bool Run(string key, string input) {
    Console.WriteLine($"[{key}]");
    switch (key) {
        case "cache":
            var cache = ResponseHeaderReader.ReadCacheControl([input], limits);
            Console.WriteLine($"Parse: {cache.Status}");
            if (!cache.TryGetValue(out var cacheResult)) return false;
            Console.WriteLine($"Wire: {cacheResult}");
            var projection = cacheResult.TryGetPolicy(out var policy);
            Console.WriteLine($"Typed policy: {projection}");
            if (projection == HttpValueParseStatus.Success) Console.WriteLine($"Policy wire: {policy}");
            return true;

        case "link":
            var strict = LinkHeaderReader.TryParse(input, out var links, limits, HttpParseMode.Strict);
            Console.WriteLine($"Strict: {strict}");
            if (strict == HttpValueParseStatus.LimitExceeded) return false;

            var tolerant = LinkHeaderReader.TryParse(input, out var recovered, limits, HttpParseMode.Tolerant);
            Console.WriteLine($"Tolerant: {tolerant} ({recovered.InvalidItems} invalid, {recovered.UnsupportedItems} unsupported, {recovered.IgnoredParameters} ignored parameters)");
            var parsed = strict == HttpValueParseStatus.Success ? links : recovered;
            foreach (var link in parsed)
                Console.WriteLine($"Link: {link} (rel={link.Relation})");
            return strict == HttpValueParseStatus.Success;

        case "language":
            var languageStatus = AcceptLanguageHeader.TryParse(input, out var preferences, limits);
            Console.WriteLine($"Parse: {languageStatus} (invalid entries are ignored)");
            if (languageStatus != HttpParseStatus.Success) return false;
            foreach (var preference in preferences)
                Console.WriteLine($"  {preference.Range} q={preference.Quality.ToString(CultureInfo.InvariantCulture)}");
            string[] available = ["en-US", "en-GB", "tr-TR"];
            Console.WriteLine($"Available: {string.Join(", ", available)}");
            Console.WriteLine($"Negotiated: {(LanguageMatcher.TryNegotiate(preferences, available, "en-US", out string match) ? match : "(none)")}");
            return true;

        case "vary":
            var vary = ResponseHeaderReader.ReadVary([input], limits);
            Console.WriteLine($"Parse: {vary.Status}");
            if (!vary.TryGetValue(out var fields)) return false;
            Console.WriteLine($"Wire: {fields} (wildcard={fields.IsAny})");
            return true;

        case "etag":
            var etag = ResponseHeaderReader.ReadEntityTag([input], limits, HttpParseMode.Strict);
            Console.WriteLine($"Parse: {etag.Status}");
            if (!etag.TryGetValue(out var tag)) return false;
            string wireTag = tag.ToString();
            Console.WriteLine($"Wire: {(wireTag.Any(char.IsControl) ? JsonSerializer.Serialize(wireTag) : wireTag)}");
            return true;

        case "query":
            // The parser takes query content only; accept an optional URI delimiter in this UI.
            ReadOnlySpan<char> queryText = input.StartsWith('?') ? input.AsSpan(1) : input.AsSpan();
            var queryStatus = HttpQuery.TryParseEncoded(queryText, out var query, limits);
            Console.WriteLine($"Parse: {queryStatus}");
            if (queryStatus != HttpValueParseStatus.Success) return false;
            foreach (var pair in query)
                Console.WriteLine($"  {JsonSerializer.Serialize(pair.Name)}: {(pair.Value is null ? "(key only)" : JsonSerializer.Serialize(pair.Value))}");
            Console.WriteLine($"Ordered: {query}");
            var pairs = query.Select(pair => new KeyValuePair<string, string?>(pair.Name, pair.Value));
            var canonical = QueryCanonical.TryBuild(pairs, out string sorted, new QueryCanonicalOptions { NullValues = QueryNullValueHandling.KeyOnly }, limits);
            Console.WriteLine($"Canonical: {(canonical == HttpParseStatus.Success ? sorted : canonical.ToString())}");
            return canonical == HttpParseStatus.Success;

        case "conditional":
            var conditions = new RequestPreconditions { IfNoneMatch = input };
            var current = new RepresentationValidators(EntityTag.Strong("version-7"));
            var options = PreconditionEvaluationOptions.Default with { Limits = limits };
            Console.WriteLine("Selected representation: \"version-7\"");
            bool success = true;
            foreach (var method in new[] { PreconditionMethod.GetOrHead, PreconditionMethod.Query }) {
                var facts = new PreconditionFacts(method, resourceExists: true, validators: current);
                var status = PreconditionEvaluator.TryEvaluate(conditions, facts, options, out var result);
                Console.WriteLine($"{method}: {status}; {(status == HttpParseStatus.Success ? result.ToString() : "no decision")}");
                success &= status == HttpParseStatus.Success;
            }
            return success;

        default:
            throw new InvalidOperationException("Unknown example.");
    }
}

// Bound the line before allocating its string. Drain oversized input so the menu can continue.
static bool ReadInput(out string? line) {
    Span<char> buffer = stackalloc char[MaxCharacters + 1];
    int length = 0;
    bool overflow = false;
    int value;
    while ((value = Console.Read()) != -1 && value != '\n') {
        if (length < buffer.Length) buffer[length++] = (char)value;
        else overflow = true;
    }

    if (length > 0 && buffer[length - 1] == '\r') length--;
    if (overflow || length > MaxCharacters) {
        line = null;
        Console.WriteLine($"Input: LimitExceeded (at most {MaxCharacters} characters)");
        return false;
    }

    line = value == -1 && length == 0 ? null : new string(buffer[..length]);
    return true;
}
