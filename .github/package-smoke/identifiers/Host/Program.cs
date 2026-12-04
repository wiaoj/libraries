using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

if(RuntimeFeature.IsDynamicCodeSupported || JsonSerializer.IsReflectionEnabledByDefault) {
    throw new InvalidOperationException("Run the published native binary with JSON reflection disabled.");
}

OrderId id = OrderId.New();
Check(id.ToGuid().Version == 7, "Generated ID must be UUIDv7.");
string text = id.ToString();
Envelope input = new(id, new Dictionary<OrderId, int>(OrderId.OrdinalComparer) { [id] = 7 });
string json = JsonSerializer.Serialize(input, SmokeJsonContext.Default.Envelope);
Check(json == $$$"""{"id":"{{{text}}}","counts":{"{{{text}}}":7}}""", "JSON wire text changed.");
Envelope copy = JsonSerializer.Deserialize(json, SmokeJsonContext.Default.Envelope)!;
Check(copy.Id == id && copy.Counts[id] == 7, "JSON DTO/dictionary round trip failed.");
Check(input.Counts.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(text, out int count) && count == 7,
    "Canonical span lookup failed.");

WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.TypeInfoResolverChain.Insert(0, SmokeJsonContext.Default));

await using WebApplication app = builder.Build();
app.MapGet("/route/{id}", static (OrderId id) => id.ToString());
app.MapGet("/query", static (OrderId id) => id.ToString());
app.MapPost("/body", static (Envelope body) => body);

using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(30));
CancellationToken ct = deadline.Token;
await app.StartAsync(ct);
string address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
using HttpClient client = new() { BaseAddress = new Uri(address) };

Check(await client.GetStringAsync("/route/" + text, ct) == text, "Route binding failed.");
Check(await client.GetStringAsync("/query?id=" + text, ct) == text, "Query binding failed.");
using HttpResponseMessage invalidRoute = await client.GetAsync("/route/not-an-id", ct);
using HttpResponseMessage invalidQuery = await client.GetAsync("/query?id=not-an-id", ct);
Check(invalidRoute.StatusCode == HttpStatusCode.BadRequest, "Invalid route must return 400.");
Check(invalidQuery.StatusCode == HttpStatusCode.BadRequest, "Invalid query must return 400.");

using StringContent body = new(json, Encoding.UTF8, "application/json");
using HttpResponseMessage valid = await client.PostAsync("/body", body, ct);
Check(valid.StatusCode == HttpStatusCode.OK && await valid.Content.ReadAsStringAsync(ct) == json, "JSON body binding failed.");
using StringContent invalidBody = new("""{"id":"not-an-id","counts":{}}""", Encoding.UTF8, "application/json");
using HttpResponseMessage invalid = await client.PostAsync("/body", invalidBody, ct);
Check(invalid.StatusCode == HttpStatusCode.BadRequest, "Invalid JSON ID must return 400.");

await app.StopAsync(ct);
Console.WriteLine("Identifier Native AOT smoke passed: package generation, JSON value/key, span lookup, route/query/body.");

static void Check(bool condition, string message) {
    if(!condition) {
        throw new InvalidOperationException(message);
    }
}

public sealed record Envelope(OrderId Id, Dictionary<OrderId, int> Counts);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Envelope))]
internal sealed partial class SmokeJsonContext : JsonSerializerContext { }
