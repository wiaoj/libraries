using System.Net.Http;
using Wiaoj.Http;

var limits = new HttpInputLimits(4096, 32);

var cache = CacheControl.Parse("private=\"Set-Cookie\", max-age=60, custom=yes", limits);
Console.WriteLine($"Cache-Control max-age: {cache.ReadDuration("max-age").Value}");
Console.WriteLine($"Preserved directives: {cache}");
Console.WriteLine($"Edited: {cache with { MaxAge = 120 }}");

var links = LinkHeader.Create(HttpLink.Create("/items?page=2", "next"));
var read = LinkHeader.Read(links + ", malformed", limits, HttpParseMode.Tolerant);
if(read is HttpSuccess<LinkHeader>(var parsedLinks, var diagnostics))
    Console.WriteLine($"Links: {parsedLinks.Count}; skipped: {diagnostics.InvalidItems}");

var languages = LanguageCatalog.Create("en", "tr");
Console.WriteLine(Describe(languages.Negotiate("tr-TR, en;q=0", "en", limits)));
using var outgoing = new HttpRequestMessage(HttpMethod.Get, "https://example.com/greeting");
outgoing.Headers.SetAcceptLanguage(AcceptLanguage.Create(
    new AcceptLanguagePreference("tr-TR"), new AcceptLanguagePreference("en", new HttpQuality(500)),
    new AcceptLanguagePreference("*", HttpQuality.Zero)));
Console.WriteLine($"Outgoing Accept-Language: {outgoing.Headers.AcceptLanguage}");

var query = HttpQuery.ParseEncoded("z=2&flag&a=hello+world&empty=", limits);
Console.WriteLine($"Ordered query: {query}");
Console.WriteLine($"Canonical: {query.ToCanonicalString(new() { NullValues = QueryNullValueHandling.KeyOnly })}");
var invalid = HttpQuery.ReadEncoded("q=%FF", limits);
Console.WriteLine(Describe(invalid));

var representation = HttpRepresentation.Existing(EntityTag.Strong("version-7"));
var conditions = HttpPreconditions.FromHeaders(ifNoneMatch: "W/\"version-7\"");
var options = new HttpPreconditionOptions { Limits = limits };
Console.WriteLine($"GET: {Describe(conditions.Evaluate(HttpMethod.Get, representation, options))}");
Console.WriteLine($"QUERY: {Describe(conditions.Evaluate(new HttpMethod("QUERY"), representation, options))}");

// The same exhaustive C# 15 switch works across reading, negotiation and evaluation.
static string Describe<T>(HttpResult<T> result) where T : notnull => result switch {
    HttpSuccess<T>(var value) => $"Success: {value}",
    HttpAbsent => "Absent HTTP input",
    HttpInvalid => "Invalid HTTP input",
    HttpUnsupported => "Unsupported HTTP value",
    HttpLimitExceeded => "Configured HTTP limits exceeded",
    HttpNotAcceptable => "No acceptable representation",
    null => "Uninitialized result"
};
