using System.Net;
using Wiaoj.Http;
using Wiaoj.Pagination;
using Wiaoj.Pagination.AspNetCore;
using Wiaoj.Primitives.Collections;

var builder = WebApplication.CreateSlimBuilder();
builder.WebHost.UseUrls("http://127.0.0.1:0");
await using var app = builder.Build();
app.MapGet("/items", () => TypedResults.Ok(new PagedResult<string>(
    new EquatableArray<string>("answer"),
    new PageMetadata(totalCount: 2, page: 1, size: 1)))).WithPagination();
await app.StartAsync();

using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
using var initial = await client.GetAsync("/items");
Check(initial.StatusCode == HttpStatusCode.OK, "Initial GET should return 200.");
Check(initial.Headers.Contains("Link"), "Pagination should write links using the HTTP adapter.");
Check(initial.Headers.ETag is { IsWeak: true }, "Pagination should emit a weak ETag.");
string wireTag = initial.Headers.ETag!.ToString();
Check(EntityTag.TryParse(wireTag, out EntityTag tag) && tag.IsWeak, "The shared HTTP package should parse the emitted tag.");

using var matching = new HttpRequestMessage(HttpMethod.Get, "/items");
matching.Headers.TryAddWithoutValidation("If-None-Match", EntityTag.Strong(tag.OpaqueTag).ToString());
using var unchanged = await client.SendAsync(matching);
Check(unchanged.StatusCode == HttpStatusCode.NotModified, "The matching strong spelling should return 304.");
Check(unchanged.Headers.ETag?.ToString() == wireTag, "The 304 should repeat the original weak ETag.");
Check((await unchanged.Content.ReadAsByteArrayAsync()).Length == 0, "The 304 should not send a body.");

using var nonmatching = new HttpRequestMessage(HttpMethod.Get, "/items");
nonmatching.Headers.TryAddWithoutValidation("If-None-Match", "\"different,opaque-tag\"");
using var changed = await client.SendAsync(nonmatching);
Check(changed.StatusCode == HttpStatusCode.OK, "An unrelated opaque value should return 200.");
Check((await changed.Content.ReadAsStringAsync()).Contains("answer", StringComparison.Ordinal), "The page body should be returned.");

Console.WriteLine($"Packed HTTP and Pagination GET/304 smoke passed on .NET {Environment.Version}.");

static void Check(bool condition, string message) {
    if(!condition) {
        throw new InvalidOperationException(message);
    }
}
