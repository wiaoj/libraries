# Temporary HTTP packaging transition

[Tracking issue #301](https://github.com/wiaoj/libraries/issues/301) owns removing the copies.

Both Wiaoj.Http projects are .NET 11-only source projects during the API refactor.
They are not packable and are absent from the publishing solution. The debugger
sample and HTTP tests follow the source projects to .NET 11.

Only Wiaoj.Pagination.AspNetCore still depends on this behavior while targeting
.NET 10. Its internal compatibility folder derives from the pre-migration
revision aeb5ebfd3e1da8d00c7876cf1d78fd614349da2d:

| Local file | Source behavior |
| --- | --- |
| PagingUri.cs | HttpRequestUriExtensions.ToHttpQuery, HttpUriReference.FormatWithQueryParameters, HttpQuery.ReplacementPlan and UriComponentEncoding: keep PathBase, preserve query order and repeated values, replace paging keys case-insensitively and percent-encode components |
| PagingLinkHeader.cs | LinkHeader.BuildPaging: validate encoded targets and emit the four paging relations in the same order |
| PagingEntityTag.cs | EntityTag: format weak/strong tags, match strict wildcard and quoted lists with weak comparison |

No HTTP types are exposed by Pagination and no shared source is linked across
the package boundary. Once Pagination adopts .NET 11 and the shared HTTP API
is ready, reconnect the project, delete these files and re-run transport and
clean package-restore coverage. Resume NuGet publishing only on explicit
approval.

For shared source consumers, use HttpQuery.ReadEncoded for an explicit HTTP
query outcome. Its C# 15 union separates successful queries, invalid encoding
and configured limit failures. ASP.NET Core consumers can use
request.Query.ReadQuery() to preserve already form-decoded values. Reserve
ToCanonicalQuery for protocols that explicitly require canonical form.
