# Wiaoj.Pagination.Client

Read paged JSON responses through `HttpClient` and standard RFC 8288 `Link` headers. The client does not know the shape of
your page or interpret offset or cursor values. It takes JSON metadata for your own model and follows the URL the server supplies.

```csharp
await foreach (var page in client.PagesAsync(
    new Uri("/items?q=keyboard", UriKind.Relative),
    CatalogJsonContext.Default.ItemPage,
    maxPages: 20,
    cancellationToken: ct))
{
    foreach (var item in page.Items)
        Console.WriteLine(item.Name);
}
```

Use an absolute first URI or configure `client.BaseAddress`. JSON metadata can come from a source-generated context.
Each response is disposed before a page is yielded; stop enumerating to avoid requesting more pages. The client never
owns the caller's `HttpClient`.

A missing `rel="next"` ends iteration. Multiple next links, malformed headers, repeated page URIs, excessive Link headers,
and a next URI on another scheme/host/port fail rather than fetching a different destination or returning a silently
truncated result. Links anchored to a different context are not followed. The default traversal bound is 100 pages.

**Configure `AllowAutoRedirect = false`** on the caller's HTTP handler if it carries credentials or needs a strict origin
boundary. The paginator checks each Link target before sending but cannot prevent redirects that the supplied handler
follows internally. HTTP failures are not automatically retried.

## Consuming as an SDK

For paging alone, reference `Wiaoj.Pagination.Client`. To construct first-page URLs with
`QueryRequest.CreateBuilder().Build().ToQueryString()`, also reference `Wiaoj.Querying`.
The client uses `Wiaoj.Http` for Link parsing; the combined NuGet graph includes
`Wiaoj.Primitives` and `Wiaoj.Preconditions`. No ASP.NET Core host or Entity Framework provider
is needed in the consumer. The HTTP regression workflow packs the candidates and verifies a
clean standalone console restore, build and three-page loopback exchange.
