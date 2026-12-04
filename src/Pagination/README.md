# Wiaoj.Pagination

A modular, high-performance pagination toolkit for .NET applications supporting offset-based and keyset (cursor-based) pagination, cryptographic cursor signing, and database extensions.

---

## Compose host features

`services.AddPagination(pagination => ...)` configures a transport-neutral builder and returns the original service collection for chaining. Select features from their adapters:

```csharp
services.AddPagination(pagination =>
{
    pagination.AddAspNetCoreDefaults(options => options.EnableETag = false);
    // If installed, configure signing here with AddKeysetCursorSigning<TProfile, TContext>(section).
})
.AddSingleton<OtherService>();
```

The no-argument `services.AddPagination()` returns the same builder for fluent composition and registers no features by itself. **Migration:** the former ASP.NET-only `services.AddPagination(options => ...)` callback now receives a pagination builder, not options. Move the options callback into `pagination.AddAspNetCoreDefaults(options => ...)`. This removes the previous ASP.NET overload; recompile applications against the new version.

## Packages

| Package | Description | Target Layer |
| :--- | :--- | :--- |
| **`Wiaoj.Pagination`** | Core primitives, request/response records, cursor tokens, HMAC signing, and JSON converters. Zero external dependencies. | Domain, Application, Contracts |
| [**`Wiaoj.Pagination.Signing`**](Wiaoj.Pagination.Signing/README.md) | Optional deterministic signing and key rotation for opaque cursor payloads, with host DI profiles. | Application, Infrastructure |
| **`Wiaoj.Pagination.EntityFrameworkCore`** | Asynchronous LINQ query extensions (`ToPagedResultAsync`, `ToCursorResultAsync`) optimized for relational databases. | Infrastructure, Persistence |
| **`Wiaoj.Pagination.AspNetCore`** | RFC 8288 Link headers, RFC 6648 metadata, and XxHash3 ETag evaluation (304 Not Modified) for Minimal APIs. Application-wide settings with `AddPagination(pagination => pagination.AddAspNetCoreDefaults(...))`, and envelope responses with `WithPagination<TResponse>(r => r.Metadata)`. | Web API, Presentation |
| **`Wiaoj.Pagination.OpenApi`** | Documents what `WithPagination()` does — paging parameters, `Link` / `ETag` headers, `304` — and the real shape of `PagedResult<T>` / `CursorResult<T>`. | Web API, Presentation |
| [**`Wiaoj.Pagination.Client`**](Wiaoj.Pagination.Client/README.md) | Lazily reads typed JSON pages by following standard `Link: rel="next"` headers with `HttpClient`. | Client, SDK |

---

## Architecture & Layering

The solution follows Clean Architecture separation of concerns to avoid leaking infrastructure dependencies into core application layers:

```text
┌──────────────────────────────────────────────────────────┐
│                   API / Presentation                     │
│               (Minimal APIs, Controllers)                │
└────────────────────────────┬─────────────────────────────┘
                             │
                             ▼
┌──────────────────────────────────────────────────────────┐
│              Application / Domain Layers                 │
│         Depends on: Wiaoj.Pagination (Core)              │
│    (PageRequest, PagedResult<T>, CursorToken, Metadata)  │
└────────────────────────────▲─────────────────────────────┘
                             │
                             ▼
┌──────────────────────────────────────────────────────────┐
│                   Infrastructure Layer                   │
│   Depends on: Wiaoj.Pagination.EntityFrameworkCore       │
│           (IQueryable extensions, SQL Execution)         │
└──────────────────────────────────────────────────────────┘
```

---

## Quick Starts

### 1. Offset Pagination (Classic Page Number & Size)

```csharp
using Wiaoj.Pagination;
using Wiaoj.Pagination.EntityFrameworkCore;

// Handler / Service
public async Task<PagedResult<ProductDto>> GetProductsAsync(
    PageRequest request, 
    AppDbContext db, 
    CancellationToken ct)
{
    return await db.Products
        .AsNoTracking()
        .Where(p => p.IsActive)
        .OrderBy(p => p.Id)
        .Select(p => new ProductDto(p.Id, p.Name, p.Price))
        .ToPagedResultAsync(request, ct);
}
```

---

### 2. Keyset / Cursor Pagination (High-Performance Seek)

Keyset pagination eliminates costly `COUNT(*)` and large `OFFSET` queries by fetching $N + 1$ items to detect forward/backward boundaries:

```csharp
using Wiaoj.Pagination;
using Wiaoj.Pagination.EntityFrameworkCore;

// Handler / Service
public async Task<CursorResult<OrderDto>> GetOrdersAsync(
    CursorRequest request, 
    AppDbContext db, 
    CancellationToken ct)
{
    return await db.Orders
        .AsNoTracking()
        .OrderByDescending(o => o.Id)
        .ToCursorResultAsync(
            request: request,
            keySelector: o => o.Id,
            cursorEncoder: id => CursorToken.FromUtf8(id.ToString()),
            cursorDecoder: token => long.Parse(token.ToUtf8String()),
            cancellationToken: ct);
}
```

> Taking `CursorRequest` is right for a **service** method, as above. In a minimal API **endpoint**, take
> `CursorParameters` from `Wiaoj.Pagination.AspNetCore` instead and pass it here — it converts implicitly.
> A `CursorRequest` bound directly from a request either rejects the first page or rejects `rel="next"`,
> depending on how it is bound; that package's README explains both.

---

### 3. Cryptographic Cursor Signing (HMAC-SHA256)

Prevent client-side cursor tampering and ID enumeration:

```csharp
using Wiaoj.Pagination;

ReadOnlySpan<byte> secretKey = "your-32-byte-secret-key-here-!!!"u8;

// 1. Sign cursor before sending to client
CursorToken rawToken = CursorToken.FromUtf8("order_9901");
SignedCursorToken signedToken = SignedCursorToken.Sign(rawToken, secretKey);

// 2. Verify incoming cursor from client
if (SignedCursorToken.TryParse(requestCursorString, out var signed) &&
    signed.TryUnsign(secretKey, out CursorToken validToken))
{
    // Token is verified and untampered
}
```

---

### 4. Standard Query Parameters (`PaginationParameters`)

Central constants defining HTTP query string parameter names across offset and keyset pagination:

```csharp
using Wiaoj.Pagination;

// Available constants:
// PaginationParameters.Page      => "page"
// PaginationParameters.Size      => "size"
// PaginationParameters.Cursor    => "cursor"
// PaginationParameters.Direction => "direction"
// PaginationParameters.Limit     => "limit"
// PaginationParameters.All       => ["page", "size", "cursor", "direction", "limit"]
```

---

<!-- ## Repository Structure

```text
Pagination/
├── src/
│   ├── Wiaoj.Pagination/                       # Core contracts, tokens, JSON converters
│   │   ├── JsonConverters/
│   │   ├── CursorDirection.cs
│   │   ├── CursorMetadata.cs
│   │   ├── CursorRequest.cs
│   │   ├── CursorResult.cs
│   │   ├── CursorToken.cs
│   │   ├── PageMetadata.cs
│   │   ├── PageRequest.cs
│   │   ├── PagedResult.cs
│   │   └── SignedCursorToken.cs
│   └── Wiaoj.Pagination.EntityFrameworkCore/    # EF Core IQueryable async extensions
│       ├── Extensions/
│       └── Providers/
└── tests/
    ├── Wiaoj.Pagination.Tests.Unit/            # Target-Member unit test suite
    └── Wiaoj.Pagination.EntityFrameworkCore.Tests.Integration/ # SQLite integration tests
``` 

---
-->
## Building and Testing

From the repository root with the SDK pinned in [global.json](../../global.json):

```bash
dotnet test --solution .github/test-filters/http-pagination.slnf -c Release -p:GeneratePackageOnBuild=false
```

This filter selects the HTTP/Pagination regression projects. Use the
[repository test guide](../../README.md#build-and-test) for the full test suite.

---

## License

This project is licensed under the MIT License.
