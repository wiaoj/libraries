using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.OpenApi;
using Wiaoj.Identifiers;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Services.AddOpenApi(options => options.AddWiaojIdentifiers());
await using WebApplication app = builder.Build();
app.MapOpenApi();
app.MapGet("/sample", () => {
    ExternalId id = ExternalId.From(new(61));
    return TypedResults.Ok(new Sample(id, new() { ["value"] = id, ["empty"] = null }));
});
await app.StartAsync();
string address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses.Single()
    ?? throw new InvalidOperationException("The local Kestrel address was missing.");
using HttpClient client = new() { BaseAddress = new Uri(address) };
using JsonDocument document = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json"));
JsonElement schemas = document.RootElement.GetProperty("components").GetProperty("schemas");
if(schemas.GetProperty("ExternalId").GetProperty("type").GetString() != "string")
    throw new InvalidOperationException("The packaged adapter did not describe the generated identifier as a string.");
JsonElement values = schemas.GetProperty("Sample").GetProperty("properties").GetProperty("metadata")
    .GetProperty("additionalProperties").GetProperty("type");
if(!values.EnumerateArray().Select(value => value.GetString()).ToHashSet().SetEquals(["null", "string"]))
    throw new InvalidOperationException("The packaged adapter did not describe nullable identifier dictionary values.");
using JsonDocument sample = JsonDocument.Parse(await client.GetStringAsync("/sample"));
if(sample.RootElement.GetProperty("id").GetString() != "external_z")
    throw new InvalidOperationException("The packaged generator and adapter do not match the real JSON wire value.");
JsonElement metadata = sample.RootElement.GetProperty("metadata");
if(metadata.GetProperty("value").GetString() != "external_z" || metadata.GetProperty("empty").ValueKind != JsonValueKind.Null)
    throw new InvalidOperationException("The dictionary schema does not match the real payload.");
Console.WriteLine("Identifier OpenAPI isolated NuGet consumer passed.");

[Identifier("external", Codec = IdentifierCodec.Plain)]
public readonly partial record struct ExternalId;
public sealed record Sample(ExternalId Id, Dictionary<string, ExternalId?> Metadata);
