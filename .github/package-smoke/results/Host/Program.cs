using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc;
using Wiaoj.Results;
using Wiaoj.Results.AspNetCore;
using HttpResult = Microsoft.AspNetCore.Http.IResult;

Check(!RuntimeFeature.IsDynamicCodeSupported && !JsonSerializer.IsReflectionEnabledByDefault,
    "Run the published native binary with JSON reflection disabled.");

WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));

// The endpoint does not register this context globally in ASP.NET Core's JSON options.
await using WebApplication app = builder.Build();
app.MapGet("/orders", static HttpResult () =>
    Result.Success(new Receipt(17)).ToJsonHttpResult(SmokeJsonContext.Default.Receipt,
        SmokeJsonContext.Default.ProblemDetails));

app.MapGet("/orders/17", static HttpResult () => InvalidOrder().ToJsonHttpResult(
    SmokeJsonContext.Default.Receipt, SmokeJsonContext.Default.ProblemDetails, 201, "/orders/17"));

app.MapGet("/null", static HttpResult () => {
    // A generated reference type's metadata is the same at runtime for its nullable annotation.
    if(SmokeJsonContext.Default.GetTypeInfo(typeof(Receipt)) is not JsonTypeInfo<Receipt?> nullableReceipt) {
        throw new InvalidOperationException("Receipt metadata was not generated.");
    }
    return Result.Success<Receipt?>(null).ToJsonHttpResult(nullableReceipt, SmokeJsonContext.Default.ProblemDetails);
});

app.MapGet("/empty", static HttpResult () => Result.Completed().ToJsonHttpResult(
    SmokeJsonContext.Default.ProblemDetails));

using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(30));
CancellationToken ct = deadline.Token;
await app.StartAsync(ct);

string address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
using HttpClient client = new(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = new Uri(address) };

using HttpResponseMessage ok = await client.GetAsync("/orders", ct);
Check(ok.StatusCode == HttpStatusCode.OK && ok.Content.Headers.ContentType?.MediaType == "application/json" &&
    await ok.Content.ReadAsStringAsync(ct) == """{"id":17}""", "Typed success status, media type or body changed.");

using HttpResponseMessage missing = await client.GetAsync("/orders/17", ct);
Check(missing.StatusCode == HttpStatusCode.BadRequest && missing.Content.Headers.ContentType?.MediaType == "application/problem+json",
    "Mapped problem status or media type changed.");
using JsonDocument problem = JsonDocument.Parse(await missing.Content.ReadAsStringAsync(ct));
JsonElement root = problem.RootElement;
Check(root.GetProperty("type").GetString() == "about:blank" &&
      root.GetProperty("title").GetString() == "Validation" &&
      root.GetProperty("status").GetInt32() == 400 &&
      root.GetProperty("detail").GetString() == "Quantity is required." &&
      root.GetProperty("instance").GetString() == "/orders/17" &&
      root.GetProperty("code").GetString() == "Order.Quantity" &&
      root.GetProperty("inventory").GetProperty("warehouse").GetString() == "north",
    "Standard members or typed extension changed.");
JsonElement violations = root.GetProperty("violations");
Check(violations.GetArrayLength() == 2 &&
      violations[0].GetProperty("code").GetString() == "Order.Quantity" &&
      violations[0].GetProperty("description").GetString() == "Quantity is required." &&
      violations[0].GetProperty("type").GetString() == "Validation" &&
      violations[0].GetProperty("metadata").GetProperty("inventory").GetProperty("remaining").GetInt32() == 3 &&
      violations[1].GetProperty("code").GetString() == "Order.Stock",
    "Generated metadata did not write the ordered violations and nested typed payload.");

using HttpResponseMessage explicitNull = await client.GetAsync("/null", ct);
Check(explicitNull.StatusCode == HttpStatusCode.OK &&
    explicitNull.Content.Headers.ContentType?.MediaType == "application/json" &&
    await explicitNull.Content.ReadAsStringAsync(ct) == "null", "A null payload must be a literal JSON null with 200.");

using HttpResponseMessage empty = await client.GetAsync("/empty", ct);
Check(empty.StatusCode == HttpStatusCode.NoContent && empty.Content.Headers.ContentType is null &&
    (await empty.Content.ReadAsByteArrayAsync(ct)).Length == 0, "Marker success must be empty.");

await CheckMissingMetadataAsync(Result.Failure<Receipt>(Error.Validation("Order.Unknown", "Unknown validation detail.")
    .WithMetadata("custom", new NotInJsonContext("unregistered"))), app.Services);

Result<Receipt> lateFailure = new List<Error> {
    Error.Validation("Order.First", "First validation detail.").WithMetadata("large", new string('x', 65_536)),
    Error.Validation("Order.Second", "Second validation detail.").WithMetadata("late", new NotInJsonContext("nested"))
};
await CheckMissingMetadataAsync(lateFailure, app.Services);

await app.StopAsync(ct);
Console.WriteLine("Results Native AOT smoke passed: package-only typed success, multi-error problem and typed extension, 200 null, 204, missing metadata.");

static async Task CheckMissingMetadataAsync(Result<Receipt> failure, IServiceProvider services) {
    DefaultHttpContext context = new() { RequestServices = services };
    using MemoryStream body = new();
    context.Response.Body = body;
    HttpResult response = failure.ToJsonHttpResult(SmokeJsonContext.Default.Receipt, SmokeJsonContext.Default.ProblemDetails);
    try {
        await response.ExecuteAsync(context);
        throw new InvalidOperationException("Unregistered extension unexpectedly serialized.");
    }
    catch(NotSupportedException ex) when(ex.Message.Contains(nameof(NotInJsonContext), StringComparison.Ordinal)) {
        Check(!context.Response.HasStarted && context.Response.StatusCode == StatusCodes.Status200OK &&
              context.Response.ContentType is null && body.Length == 0,
            "Missing metadata must not start or mutate the HTTP response.");
    }
}

static Result<Receipt> InvalidOrder() => new List<Error> {
    Error.Validation("Order.Quantity", "Quantity is required.").WithMetadata("inventory", new Inventory("north", 3)),
    Error.Validation("Order.Stock", "Stock must be positive.")
};

static void Check(bool condition, string message) {
    if(!condition) {
        throw new InvalidOperationException(message);
    }
}

public sealed record Receipt(int Id);
public sealed record Inventory(string Warehouse, int Remaining);
internal sealed record NotInJsonContext(string Value);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(Receipt))]
[JsonSerializable(typeof(ProblemDetails))]
[JsonSerializable(typeof(ResultProblemViolation[]))]
[JsonSerializable(typeof(Inventory))]
internal sealed partial class SmokeJsonContext : JsonSerializerContext { }
