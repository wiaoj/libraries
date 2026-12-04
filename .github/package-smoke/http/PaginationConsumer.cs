using System.Net;
using Wiaoj.Http;
using Wiaoj.Pagination;
using Wiaoj.Pagination.AspNetCore;
using Wiaoj.Primitives.Collections;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateSlimBuilder();
builder.WebHost.UseUrls("http://127.0.0.1:0");
IPaginationBuilder pagination = builder.Services.AddPagination();
Check(ReferenceEquals(builder.Services, pagination.Services), "Use the original service collection.");
pagination.AddAspNetCoreDefaults(options => options.EnableETag = false);

var legacyBuilder = WebApplication.CreateSlimBuilder();
IServiceCollection legacy = legacyBuilder.Services;
IServiceCollection legacyReturned = legacy.AddPagination(options => options.EnableLinkHeaders = false);
Check(ReferenceEquals(legacy, legacyReturned), "The published callback overload should still return the service collection.");
await using (var legacyHost = legacyBuilder.Build()) {
    var legacyDefaults = legacyHost.Services.GetRequiredService<IOptions<PaginationOptions>>().Value;
    Check(!legacyDefaults.EnableLinkHeaders && legacyDefaults.EnableETag, "The published callback still applies ASP.NET defaults.");
}
await using var app = builder.Build();
app.UsePathBase("/api");
app.MapGet("/items", () => TypedResults.Ok(new PagedResult<string>(
    new EquatableArray<string>("answer"),
    new PageMetadata(totalCount: 2, page: 1, size: 1)))).WithPagination(options => options.EnableETag = true);
app.MapGet("/defaults", () => new PagedResult<string>(new EquatableArray<string>("defaults"),
    new PageMetadata(totalCount: 2, page: 1, size: 1))).WithPagination();
await app.StartAsync();

using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
const string pagePath = "/api/items?tag=a%2Bb&tag=c%26d";
using var initial = await client.GetAsync(pagePath);
Check(initial.StatusCode == HttpStatusCode.OK, "Initial GET should return 200.");
var links = initial.Headers.ReadLinks();
Check(links.HasValue, "The Wiaoj.Http package should read the generated Link header.");
Check(links.Value.Single(link => link.ContainsRelation("next")).Target == "/api/items?tag=a%2Bb&tag=c%26d&page=2",
    "The packaged ASP.NET Core adapter must preserve PathBase and the decoded repeated query values.");
Check(initial.Headers.ETag is { IsWeak: true }, "Pagination should emit a weak ETag.");
string wireTag = initial.Headers.ETag!.ToString();

using var defaults = await client.GetAsync("/api/defaults");
Check(defaults.StatusCode == HttpStatusCode.OK && defaults.Headers.ETag is null && defaults.Headers.ReadLinks().HasValue,
    "Host defaults should apply without leaking an endpoint override.");

using var matching = new HttpRequestMessage(HttpMethod.Get, pagePath);
matching.Headers.TryAddWithoutValidation("If-None-Match", initial.Headers.ETag!.Tag);
using var unchanged = await client.SendAsync(matching);
Check(unchanged.StatusCode == HttpStatusCode.NotModified, "The matching strong spelling should return 304.");
Check(unchanged.Headers.ETag?.ToString() == wireTag, "The 304 should repeat the original weak ETag.");
Check((await unchanged.Content.ReadAsByteArrayAsync()).Length == 0, "The 304 should not send a body.");

using var nonmatching = new HttpRequestMessage(HttpMethod.Get, pagePath);
nonmatching.Headers.TryAddWithoutValidation("If-None-Match", "\"different,opaque-tag\"");
using var changed = await client.SendAsync(nonmatching);
Check(changed.StatusCode == HttpStatusCode.OK, "An unrelated opaque value should return 200.");
Check((await changed.Content.ReadAsStringAsync()).Contains("answer", StringComparison.Ordinal), "The page body should be returned.");

Console.WriteLine($"Packed Pagination GET/304 smoke passed on .NET {Environment.Version}.");

static void Check(bool condition, string message) {
    if(!condition) {
        throw new InvalidOperationException(message);
    }
}
