# Temporary HTTP packaging transition

[Tracking issue #301](https://github.com/wiaoj/libraries/issues/301) owns removing the copies.

Both Wiaoj.Http projects target .NET 11 and are included in the publishing solution. This does not itself publish either package.
The debugger sample and HTTP tests follow the source projects to .NET 11.

Wiaoj.Pagination.AspNetCore uses the shared HTTP packages for decoded query pairs, URI
replacement, Link formatting, and entity-tag formatting and weak comparison. Pagination still
owns the payload hashes and when to return conditional responses. The temporary compatibility
copies from revision aeb5ebfd3e1da8d00c7876cf1d78fd614349da2d are no longer needed.
No HTTP types are exposed by Pagination and no shared source is linked across the package boundary.
The package smoke exercises this dependency chain from a clean NuGet consumer without publishing.

For shared source consumers, use HttpQuery.ReadEncoded for an explicit HTTP
query outcome. Its C# 15 union separates successful queries, invalid encoding
and configured limit failures. ASP.NET Core consumers can use
request.ReadDecodedQuery() to preserve already form-decoded values. Reserve
ToCanonicalQuery for protocols that explicitly require canonical form.
