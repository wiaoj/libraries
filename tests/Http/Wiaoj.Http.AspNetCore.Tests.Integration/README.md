# Wiaoj.Http.AspNetCore.Tests.Integration

TestServer lifecycle tests and loopback Kestrel HTTP/1.1/HTTP/2 tests cover condition headers,
status codes, OnStarting, HEAD bodies, encoded queries, cancellation, aggregate parser limits,
gzip/Brotli/Zstandard and encoding-specific strong ETags. No database or external service is required.
Kestrel binds ephemeral loopback ports. ConditionalGet still assumes resource existence; the explicit
ConditionalRequest adapter takes explicit resource-existence information before revalidation.

```powershell
dotnet test --project tests/Http/Wiaoj.Http.AspNetCore.Tests.Integration -c Release
```

See [HTTP regression workflow](../../../.github/workflows/http-regression.yml).
