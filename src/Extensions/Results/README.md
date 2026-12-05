# Wiaoj.Results

[![NuGet](https://img.shields.io/nuget/v/Wiaoj.Results.svg)](https://www.nuget.org/packages/Wiaoj.Results)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](https://opensource.org/licenses/MIT)

**Wiaoj.Results** is a high-performance, zero-dependency library that implements the Result Pattern for .NET. It allows you to write robust, expressive, and type-safe code by replacing exception-based control flow with a functional approach known as Railway Oriented Programming (ROP).

Designed with Domain-Driven Design (DDD) and Clean Architecture in mind, it helps you manage application flow elegantly while minimizing performance overhead.

## Features

- **Zero Dependencies.** Built with pure C#, no external packages required.
- **High Performance.** Uses lightweight `readonly record struct` types (`Error`, `ErrorType`) to minimize heap allocations and garbage collection pressure.
- **Rich Error Model.** Structured, immutable errors featuring `Code`, `Description`, `Type`, and extensible `Metadata`.
- **Advanced Async Support.** First-class extension methods for both `Task` and `ValueTask` to keep asynchronous pipelines allocation-conscious.
- **Elegant Control Flow.** Eliminate nested `if` checks using fluent combinators like `.Then()`, `.Map()`, `.Ensure()`, `.Do()`, and `.Match()`.
- **Collection Power.** Combine, partition, or filter `IEnumerable<Result<T>>` and `IAsyncEnumerable<Result<T>>` collections in a single pass.
- **Safe Resource Management.** Handle `IDisposable` and `IAsyncDisposable` payloads using `.Consume()` and `.ConsumeAsync()`.
- **Exception Safety.** Wrap throwing code and third-party libraries using `Result.Try` and `Result.TryAsync`, with automatic mapping of common exception types to `ErrorType`.

## Installation

Install via the .NET CLI:

```bash
dotnet add package Wiaoj.Results
```

Or via the Package Manager Console:

```powershell
Install-Package Wiaoj.Results
```

## Core Concepts

### 1. Returning Results (Success or Failure)

Instead of throwing exceptions or returning `null`, return a `Result<T>`. The library supports implicit conversions from both raw values and `Error` objects, keeping your code clean.

```csharp
using Wiaoj.Results;

public class UserService
{
    public Result<User> GetUser(int id)
    {
        if (id <= 0)
            return Error.Validation("User.InvalidId", "ID must be positive.");

        var user = _repository.Find(id);

        if (user is null)
            return Error.NotFound("User.NotFound", $"User with id {id} was not found.");

        // Implicitly converts the User object to a successful Result<User>
        return user;
    }
}
```

### 2. Operations Without a Payload (`Result`)

For a new operation with no payload, use non-generic `Result` and return `Result.Completed()`
(or the `Ok.Default` case). `Result<Success>` and the parameterless `Result.Success()`
factory remain compatibility entry points for callers of the earlier API.

```csharp
public Result DeleteUser(int id)
{
    if (!_repo.Exists(id))
        return Failure.From(Error.NotFound());

    _repo.Delete(id);
    return Result.Completed();
}
```

### 3. Handling Results (Pattern Matching)

Extract values or handle errors gracefully at the edges of your application (UI, API controllers) using `.Match()` or `.Switch()`.

```csharp
var result = service.GetUser(1);

// Match: returns a value based on the outcome
string response = result.Match(
    user => $"Welcome back, {user.Name}!",
    errors => $"Failed: {errors[0].Description}"
);

// Switch: executes an action based on the outcome (returns void)
result.Switch(
    user => Console.WriteLine($"Success: {user.Email}"),
    errors => Console.WriteLine($"Error Code: {errors[0].Code}")
);
```

## Railway Oriented Programming (Chaining)

Instead of writing nested `if (!result.IsSuccess)` checks, chain your operations. If any step fails, the pipeline short-circuits and bypasses subsequent steps, propagating the error down the chain.

```csharp
public async Task<Result<Guid>> RegisterUserAsync(UserDto dto)
{
    return await ValidateDtoAsync(dto)                                   // 1. Returns Result<UserDto>
        .EnsureAsync(IsEmailUniqueAsync, Error.Conflict("Email.InUse"))  // 2. Fails if email exists
        .ThenAsync(validDto => CreateUserInDbAsync(validDto))            // 3. Executes next step returning Result<User>
        .DoAsync(user => SendWelcomeEmailAsync(user))                    // 4. Side-effect: runs only on success
        .MapAsync(user => user.Id);                                      // 5. Transforms Result<User> to Result<Guid>
}
```

## Rich Error Model

The library uses an extensible value-type approach (`ErrorType`) instead of a plain `enum` to categorize errors, making it straightforward to map them to HTTP status codes or log severity levels. You can declare your own domain-specific `ErrorType` values alongside the built-in ones — see [Custom Errors & Metadata](#custom-errors--metadata) below.

### Built-in Error Types

| Factory Method | Suggested HTTP Code | Use Case |
| :--- | :--- | :--- |
| `Error.Failure()` | 500 | General failures or default unhandled states. |
| `Error.Unexpected()` | 500 | Unexpected system errors. |
| `Error.Validation()` | 400 | Invalid input formats or schema violations. |
| `Error.NotFound()` | 404 | The requested resource does not exist. |
| `Error.Conflict()` | 409 | Duplicate resource or business logic conflict. |
| `Error.Unauthorized()` | 401 | Authentication is required but missing or invalid. |
| `Error.Forbidden()` | 403 | Authenticated, but lacks required permissions. |
| `Error.UnprocessableEntity()` | 422 | Syntactically valid request, but a semantic rule was violated. |
| `Error.RateLimitExceeded()` | 429 | Caller has sent too many requests. |
| `Error.ServiceUnavailable()` | 503 | A downstream dependency is temporarily unreachable. |
| `Error.Timeout()` | 408 / 504 | The operation did not complete within the allowed time. |
| `Error.Gone()` | 410 | The resource has been permanently removed. |

### Custom Errors & Metadata

Define domain-specific error types and attach contextual metadata to your errors.

```csharp
public static class AppErrorTypes
{
    public static readonly ErrorType Maintenance = new("Maintenance");
}

// Emitting a custom error with metadata
return Error.Custom(AppErrorTypes.Maintenance, "System.Offline", "System is under maintenance.")
            .WithMetadata("RetryAfter", DateTime.UtcNow.AddHours(1))
            .WithMetadata("TicketId", 12345);
```

### Multiple Errors

Useful for returning aggregated validation errors instead of failing at the first bad input. A `List<Error>` implicitly converts to a failed `Result<T>` carrying every error in the list.

```csharp
List<Error> errors = [
    Error.Validation("Name.Required", "Name cannot be empty."),
    Error.Validation("Age.Min", "Age must be at least 18.")
];

return errors; // Implicitly converts to a failed Result<Success> containing all errors
```

## Advanced Features

### Safely Wrapping Exceptions (`Try` / `TryAsync`)

Convert exceptions from third-party libraries (or the BCL) into `Result` objects. `Error.FromException` maps common exception types (`TimeoutException`, `UnauthorizedAccessException`, `ArgumentException`) to the matching `ErrorType` automatically; anything else becomes `ErrorType.Unexpected`.

```csharp
// Automatically maps TimeoutException, UnauthorizedAccessException, etc. to the correct ErrorTypes
Result<string> content = await Result.TryAsync(ct => File.ReadAllTextAsync("data.txt", ct));

// Or provide a custom exception mapper:
Result<int> parsed = Result.Try(
    () => int.Parse("bad_input"),
    ex => Error.Validation("ParseError", ex.Message)
);
```

### Null Returns (`ToResult`)

Convert `null` reference returns from existing APIs (like Entity Framework) into a `Result`.

```csharp
var user = await dbContext.Users.FindAsync(id);

// If user is null, returns the provided NotFound error.
return user.ToResult(Error.NotFound("User.NotFound", "User not found."));
```

A successful `Result<T?>` can carry `null`. Success and payload presence are separate;
`TryGetValue` can return true with a nullable value. Use the explicit `ToResult(error)`
helpers when null means a domain failure rather than a successful value.

```csharp
Result<User?> nullableResult = Result.Success<User?>(null);
Result<User> strictResult = nullableResult.Then<User>(user => {
    if(user is null) return Error.NotFound();
    return Result.Success(user);
});
```

### Collection Combinators (`Combine`, `Partition`)

Process a batch of results in a single pass.

```csharp
IEnumerable<Result<User>> userResults = userIds.Select(id => GetUser(id));

// Returns Result<IReadOnlyList<User>>.
// If any GetUser call failed, `combined` becomes a failure holding all collected errors.
Result<IReadOnlyList<User>> combined = userResults.Combine();

// Or split successes and failures without short-circuiting:
var (users, errors) = userResults.Partition();
```

The same operations are available for `Task<Result<T>>` collections (`CombineAsync`, `PartitionAsync`, evaluated in parallel via `Task.WhenAll`) and for `IAsyncEnumerable<Result<T>>` streams.

### Resource Management (`Consume` / `DisposeValue`)

When your `Result<T>` holds an `IDisposable` or `IAsyncDisposable` resource (e.g., a `Stream` or `HttpResponseMessage`), `.Consume()` / `.ConsumeAsync()` ensure it gets disposed right after execution.

```csharp
await Result.TryAsync(ct => httpClient.GetAsync(url, ct))
    .ConsumeAsync(async (response, ct) =>
    {
        var data = await response.Content.ReadAsStringAsync(ct);
        Console.WriteLine(data);
        // The response is automatically disposed at the end of this block.
    });
```

### ValueTask Optimization

For high-performance scenarios (like cache lookups that are usually synchronous), the library provides dedicated `.ThenAsync`, `.MapAsync`, `.EnsureAsync`, `.DoAsync`/`.TapAsync`, and `.MatchAsync` overloads for `ValueTask<Result<T>>` to avoid the heap allocation a `Task`-based pipeline would otherwise incur on the synchronous-completion path.

## Web API / Minimal API Integration

Mapping a `Result<T>` to an HTTP response is straightforward using `.Match()`. Here is a common pattern for ASP.NET Core Minimal APIs or controllers:

```csharp
[HttpGet("{id}")]
public async Task<IResult> GetUser(int id)
{
    var result = await _userService.GetUserAsync(id);

    return result.Match(
        user => Results.Ok(user),
        errors => Results.Problem(
            statusCode: GetStatusCode(errors[0].Type),
            title: errors[0].Description,
            extensions: errors[0].Metadata?.ToDictionary(k => k.Key, v => v.Value)
        )
    );
}

// Helper to map your ErrorTypes to standard HTTP status codes
private static int GetStatusCode(ErrorType type) => type.Name switch
{
    nameof(ErrorType.Validation)   => StatusCodes.Status400BadRequest,
    nameof(ErrorType.NotFound)     => StatusCodes.Status404NotFound,
    nameof(ErrorType.Conflict)     => StatusCodes.Status409Conflict,
    nameof(ErrorType.Unauthorized) => StatusCodes.Status401Unauthorized,
    nameof(ErrorType.Forbidden)    => StatusCodes.Status403Forbidden,
    nameof(ErrorType.RateLimit)    => StatusCodes.Status429TooManyRequests,
    nameof(ErrorType.Unavailable)  => StatusCodes.Status503ServiceUnavailable,
    _                               => StatusCodes.Status500InternalServerError
};
```

### The Package's Own Projection (`ToProblemDetails` / `ToHttpResult`)

The switch above is what `Wiaoj.Results.AspNetCore` already does, including the extensible registry
(`ErrorTypeHttpMapper.Register`) for your own `ErrorType`s. Prefer the package entry points so the problem body is
produced from one rule set:

```csharp
[HttpGet("{id}")]
public async Task<IResult> GetUser(int id)
{
    Result<User> result = await _userService.GetUserAsync(id);

    return result.ToHttpResult(instance: $"/api/users/{id}");   // 200, 204, or an RFC 9457 problem body
}
```

The body is RFC 9457-shaped, with the members in the roles the spec gives them:

| Member | Comes from | Notes |
| :--- | :--- | :--- |
| `type` | `ProblemDetailsProjection.TypeNamespace` + `Error.Code`, else `about:blank` | Set `ProblemDetailsProjection.Default = new() { TypeNamespace = "https://errors.example.com" };` once at startup and every problem class gets its own identity. Leaving it unset is honest: `about:blank`, not somebody else's status site. |
| `title` | the `ErrorType` name, or your override in `ProblemDetailsProjection.Titles` | Stable per problem type, which is what §3.2 asks for. It is **not** the error code any more. |
| `status` | `ErrorTypeHttpMapper.ToStatusCode(error.Type)` | Un-mapped custom types throw by default so you notice them; `ToStatusCode(int fallback)` answers instead. |
| `detail` | `Error.Description` | Unchanged. |
| `instance` | the `instance` argument (often `HttpContext.Request.Path`) | Unchanged. |
| `code` (extension) | `Error.Code` | The machine key a client acts on. Written after metadata, so it always means the projected error's code. |
| `violations` (extension) | every error of a multi-error result | Named `violations` because `errors[]` is already bound to a `{pointer, message}` shape by the validation surface. |

`TypeStyle = ProblemTypeStyle.HttpStatusIo` reproduces the pre-9457 `type` (`https://httpstatuses.io/{status}`) for a consumer
that cannot migrate in the same release; the `code` extension is present in that mode too, which is what most
clients actually needed the old `title` for.

### Native AOT: supply metadata at the endpoint

Use `ToJsonHttpResult` from `Wiaoj.Results.AspNetCore` in a trimmed or Native AOT
host. Pass the host's source-generated JSON metadata for both the success payload and
`ProblemDetails`. The API does not add a resolver or fall back to reflection. There
is no need to change the application's global HTTP JSON options:

```csharp
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Wiaoj.Results;
using Wiaoj.Results.AspNetCore;

app.MapGet("/orders/{id:int}", (int id) => {
    Result<OrderResponse> result = FindOrder(id); // Your application handler
    return result.ToJsonHttpResult(
        OrderJsonContext.Default.OrderResponse,
        OrderJsonContext.Default.ProblemDetails,
        onSuccessStatusCode: 200,
        instance: $"/orders/{id}");
});

public sealed record OrderResponse(int Id);
public sealed record InventoryExtension(string Warehouse, int Remaining);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(OrderResponse))]
[JsonSerializable(typeof(ProblemDetails))]
[JsonSerializable(typeof(ResultProblemViolation[]))]
[JsonSerializable(typeof(InventoryExtension))]
internal sealed partial class OrderJsonContext : JsonSerializerContext { }
```

The two-argument overload uses 200 for a value. For `Result<Success>` you can
pass only the problem metadata; it returns an empty 204 on success. To handle
asynchronous work, await the handler before converting its result. A success
status override affects only successes and does not set headers such as
`Location`. Use endpoint metadata separately if OpenAPI needs explicit response declarations.

Errors retain the existing projection and use `application/problem+json`.
Register `ResultProblemViolation[]` if the endpoint can return more than one
error. For custom `Error.WithMetadata` values, register every runtime value
type the endpoint exposes, including values inside each violation's metadata.
For example, `WithMetadata("inventory", new InventoryExtension("north", 3))`
uses the `InventoryExtension` registration above. Do not include secrets or
standard problem member names in error metadata. If a value's runtime type has
no metadata, serialization fails before the typed problem writer touches the
HTTP response; it neither silently drops it nor falls back to reflection.

The typed problem body is serialized to a private buffer first. Its memory
cost grows with the encoded body, so expose only small, intentional error
metadata, not arbitrary caller payloads. The writer observes the request
cancellation token. Once writing to the transport starts, a disconnect or
transport error can still interrupt delivery. Typed success uses the usual
streaming JSON writer. JSON property naming follows the supplied context;
JSON member order is not a wire guarantee.

The `ToHttpResult`, task, Created/Accepted, and `WithResultFilter` helpers
remain available for JIT hosts. They rely on ASP.NET Core's default JSON path.
Use `ToJsonHttpResult` with explicit metadata when targeting trimming or Native
AOT. The typed writer does not invoke the JIT problem-response service; use the
shared `ProblemDetailsProjection` for projection settings and your supplied
metadata to control JSON serialization.

## Contributing

Contributions, bug reports, and feature requests are welcome. Feel free to open an issue or submit a pull request on the GitHub repository.

## License

This project is licensed under the MIT License.

## C# 15 Result unions

```csharp
Result<string?> payload = Result.Success<string?>(null);
Result completed = Result.Completed();

string text = payload switch {
    Success<string?> success => success.Value ?? "successful null",
    Failure failure => failure.FirstError.Code,
    null => "uninitialized",
};

Result<Error> errorAsData = Result.Success(Error.Validation("Order.Note", "A reporting value."));
Result<Error> actualFailure = Failure.From(Error.Validation("Order.Invalid", "Invalid order."));
```

The non-generic `Result` is a C# 15 union of `Ok` and `Failure`. It uses the
compiler's custom-union pattern so its existing factory and combinator source files can
remain separate partial struct declarations. Existing parameterless `Result.Success()`
still returns `Result<Success>` as a compatibility entry point. For generic results, a
compiler-recognized union member provider exposes
`Success<T>` and `Failure` without replacing public typed `.Value` with the `object?`
property generated by the `union` keyword. The success wrapper is a value type; pattern
matching can use typed case accessors, while the untyped provider can box a case. A
default result has no union case, even though the existing error API still presents
`Error.Uninitialized`. Use an explicit `null` arm, not a catch-all, to keep exhaustive
checking.

Use `Result<T?>` at boundaries that can return a null payload. Reference-type nullable
annotations are erased at runtime: the generic JSON converter distinguishes an explicit
`value: null` from a missing `value`, not `Result<string>` from `Result<string?>`. The HTTP
adapters write an explicit null payload as JSON `null` with status 200, and completion
without a payload as 204. They do not serialize union wrappers as HTTP response bodies.

The non-generic Result type-kind change and null behavior are intentional migration
differences. They are not a drop-in binary compatibility claim. Keep package validation
enabled and review affected consumers before selecting release/version policy.

### Migrate callers that treated null as failure

Earlier code could rely on `Result.Success<T?>(null)` (or an implicit conversion
from a nullable value) to produce `Result.NullValue`. It now takes the **success**
path, including in `Map`, `Then`, `Match`, and HTTP mapping. This is intentional
and breaking. Keep endpoints that mean “not found” or “invalid input” on an
explicit failure path:

```csharp
User? user = await repository.FindAsync(id);
Result<User> result = user.ToResult(Error.NotFoundById("User", id));
```

If clients depend on the old machine code, supply it explicitly instead:

```csharp
Result<User> result = user.ToResult(Error.Unexpected(
    "Result.NullValue", "A success value was promised, but the provided value is null."));
```

The `ToResult(error)` helper also works for nullable value types. Use
`Result.Success<T?>(null)` only when JSON `null` or a successful absent value is
intentional. Use `Result.Completed()` for a successful command with no payload.
Audit stored JSON and API consumers that rejected or retried the old failure.
This rollout also changes non-generic `Result` from a static factory type to a
value type: rebuild consumers and review package compatibility before shipping.

### Verification

Run the Results and ASP.NET Results test projects with the pinned SDK in Release. For a
compiler rejection control, build the Results unit project with
`-p:IncludeResultUnionNegativeCases=true -warnaserror:CS8509`. The dedicated file
must report CS8509 for both omitted Failure arms and CS0029 for the non-generic raw Error
assignment. This control is excluded from normal test builds. Run the packaged Native AOT
Results HTTP smoke to validate 200 JSON null, empty 204, and existing ProblemDetails.
