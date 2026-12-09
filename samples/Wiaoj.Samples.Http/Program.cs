using System.Net.Http;
using Wiaoj.Http;

var limits = new HttpInputLimits(4096, 32);

var cache = CacheControl.Parse("private=\"Set-Cookie\", max-age=60, custom=yes", limits);
Console.WriteLine($"Cache-Control max-age: {cache.ReadDuration("max-age").Value}");
Console.WriteLine($"Preserved directives: {cache}");
Console.WriteLine($"Edited: {cache with { MaxAge = 120 }}");

var links = LinkHeader.Create(HttpLink.Create("/items?page=2", "next"));
var read = LinkHeader.Read(links + ", malformed", limits, HttpParseMode.Tolerant);
Console.WriteLine($"Links: {read.Value.Count}; skipped: {read.Diagnostics.InvalidItems}");

var languages = LanguageCatalog.Create("en", "tr");
Console.WriteLine($"Language: {languages.Negotiate("tr-TR, en;q=0", "en", limits).Language}");
using var outgoing = new HttpRequestMessage(HttpMethod.Get, "https://example.com/greeting");
outgoing.Headers.SetAcceptLanguage(AcceptLanguage.Create(
    new AcceptLanguagePreference("tr-TR"), new AcceptLanguagePreference("en", new HttpQuality(500)),
    new AcceptLanguagePreference("*", HttpQuality.Zero)));
Console.WriteLine($"Outgoing Accept-Language: {outgoing.Headers.AcceptLanguage}");

var query = HttpQuery.ParseEncoded("z=2&flag&a=hello+world&empty=", limits);
Console.WriteLine($"Ordered query: {query}");
Console.WriteLine($"Canonical: {query.ToCanonicalString(new() { NullValues = QueryNullValueHandling.KeyOnly })}");
var invalid = HttpQuery.ReadEncoded("q=%FF", limits);
Console.WriteLine($"Malformed query: {invalid.Status}");

var representation = HttpRepresentation.Existing(EntityTag.Strong("version-7"));
var conditions = HttpPreconditions.FromHeaders(ifNoneMatch: "W/\"version-7\"");
var options = new HttpPreconditionOptions { Limits = limits };
Console.WriteLine($"GET: {conditions.Evaluate(HttpMethod.Get, representation, options).Outcome}");
Console.WriteLine($"QUERY: {conditions.Evaluate(new HttpMethod("QUERY"), representation, options).Outcome}");
