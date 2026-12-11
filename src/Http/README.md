# Wiaoj HTTP libraries

Two packages for HTTP metadata and protocol decisions in .NET 11:

- [Wiaoj.Http](Wiaoj.Http/README.md): values, readers, formatting, language negotiation, query/URI construction, and conditional evaluation.
- [Wiaoj.Http.AspNetCore](Wiaoj.Http.AspNetCore/README.md): request/response adapters without required service registration.

Start with EntityTag, CacheControl, LinkHeader, AcceptLanguage, HttpQuery, or HttpUriReference. Reading, language negotiation and conditional evaluation share the C# 15 HttpResult<T> union. Conditional evaluation uses HttpPreconditions plus HttpRepresentation and returns HttpResult<PreconditionDecision>; the ASP.NET adapter's IsHandled convenience indicates when to stop the normal response path.

Both projects are part of Wiaoj.Publish.slnf. Core depends on Wiaoj.Primitives and Wiaoj.Preconditions, and has no ASP.NET Core dependency. Parser limits do not replace transport limits. Resource selection, authorization, cache visibility, retry eligibility, and outbound URI policy remain application decisions.

See the [breaking API migration and feature map](MIGRATION.md), [core sample](../../samples/Wiaoj.Samples.Http/Program.cs), [ASP.NET sample](../../samples/Wiaoj.Samples.Http.AspNetCore/Program.cs), and [benchmark guide](../../benchmarks/Wiaoj.Benchmarks.Http/README.md).
