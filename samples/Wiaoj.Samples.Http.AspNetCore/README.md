# Wiaoj.Http ASP.NET Core quick start

Run this standalone .NET 11 web app from the repository root:

```sh
dotnet run --project samples/Wiaoj.Samples.Http.AspNetCore -- --urls http://127.0.0.1:5080
```

| Request to `/greeting` | Expected response |
| --- | --- |
| `GET` with `Accept-Language: tr-TR` | `200`, `Merhaba`, `Content-Language: tr`, `ETag: "greeting-tr-v1"` |
| Same request with `If-None-Match: "greeting-tr-v1"` | `304` with no body and the same ETag, Cache-Control and Vary |
| `GET` with `Accept-Language: en` and the Turkish ETag | `200`, `Hello`, a different ETag |
| `GET` with `Accept-Language: *;q=0` | `406` with `Cache-Control: no-store` |

The sample chooses the language and an existing public representation before asking the adapter
to evaluate cache preconditions. It chooses a public policy explicitly; don't reuse that policy
for personalized content. If a production endpoint compresses or otherwise transforms a response,
make strong ETags specific to the representation bytes or use an appropriate weak validator.

The only direct project reference is the HTTP adapter. This is a source-consumer example, not
a NuGet install test. The HTTP projects remain non-packable during the
[packaging transition](../../src/Http/NET11-TRANSITION.md).
