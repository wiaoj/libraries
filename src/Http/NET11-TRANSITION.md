# Temporary HTTP packaging transition

[Tracking issue #301](https://github.com/wiaoj/libraries/issues/301) owns removing the copies.

Both Wiaoj.Http projects target .NET 11 and are included in the publishing solution. This does not itself publish either package.
The debugger sample and HTTP tests follow the source projects to .NET 11.

Wiaoj.Pagination.AspNetCore now uses the shared HTTP packages for decoded query pairs, URI replacement and Link formatting. Its remaining internal
compatibility code derives from the pre-migration
revision aeb5ebfd3e1da8d00c7876cf1d78fd614349da2d:

| Local file | Source behavior |
| --- | --- |
| PagingEntityTag.cs | EntityTag: format weak/strong tags, match strict wildcard and quoted lists with weak comparison |

No HTTP types are exposed by Pagination and no shared source is linked across the package boundary.
Keep #301 open until the remaining copies are replaced and their transport and clean package-restore coverage is verified.

For shared source consumers, use HttpQuery.ReadEncoded for an explicit HTTP
query outcome. Its C# 15 union separates successful queries, invalid encoding
and configured limit failures. ASP.NET Core consumers can use
request.Query.ReadQuery() to preserve already form-decoded values. Reserve
ToCanonicalQuery for protocols that explicitly require canonical form.
