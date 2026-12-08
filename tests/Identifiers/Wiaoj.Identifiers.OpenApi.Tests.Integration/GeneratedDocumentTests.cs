using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.OpenApi;

namespace Wiaoj.Identifiers.OpenApi.Tests.Integration;

[Trait("Category", "Integration")]
public sealed class GeneratedDocumentTests {
    private const string RawGuid = "12345678-1234-4234-8234-1234567890ab";
    private const string OrderText = "order_123456781234423482341234567890ab";
    private const string V7Text = "versioned_01900000000070008000000000000001";

    [Fact]
    public async Task Request_and_response_schemas_describe_actual_json() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using WebApplication app = await StartAsync(ct);
        using HttpClient client = CreateClient(app);
        using JsonDocument document = await DocumentAsync(client, "v1", ct);
        JsonElement root = document.RootElement;
        JsonElement post = Operation(root, "/orders", "post");
        JsonElement request = Resolve(root, ContentSchema(post.GetProperty("requestBody")));
        JsonElement response = Resolve(root, ContentSchema(post.GetProperty("responses").GetProperty("200")));
        foreach(JsonElement schema in new[] { request, response }) {
            JsonElement properties = schema.GetProperty("properties");
            foreach(string name in new[] { "order", "versioned", "ticket", "protected" })
                AssertIdentifierString(Resolve(root, properties.GetProperty(name)));
            JsonElement raw = Resolve(root, properties.GetProperty("raw"));
            Assert.Equal("string", raw.GetProperty("type").GetString());
            Assert.Equal("uuid", raw.GetProperty("format").GetString());
            JsonElement nullable = Resolve(root, properties.GetProperty("optional"));
            if(nullable.TryGetProperty("oneOf", out JsonElement alternatives)) {
                Assert.Contains(alternatives.EnumerateArray(), part => Resolve(root, part).GetProperty("type").GetString() == "null");
                Assert.Contains(alternatives.EnumerateArray(), part => Resolve(root, part).GetProperty("type").GetString() == "string");
            }
            else {
                string?[] types = nullable.GetProperty("type").EnumerateArray().Select(part => part.GetString()).ToArray();
                Assert.Equal(new[] { "null", "string" }, types.Order(StringComparer.Ordinal));
            }
            Assert.DoesNotContain(schema.GetProperty("required").EnumerateArray(), p => p.GetString() == "optional");
        }

        using JsonDocument sample = JsonDocument.Parse(await client.GetStringAsync("/sample", ct));
        JsonElement values = sample.RootElement;
        Assert.Equal(OrderText, values.GetProperty("order").GetString());
        Assert.Equal(V7Text, values.GetProperty("versioned").GetString());
        Assert.Equal("ticket_z", values.GetProperty("ticket").GetString());
        Assert.StartsWith("protected_", values.GetProperty("protected").GetString());
        Assert.Equal(RawGuid, values.GetProperty("raw").GetString());
        Assert.Equal(JsonValueKind.Null, values.GetProperty("optional").ValueKind);

        Dictionary<string, JsonElement> body = values.EnumerateObject().ToDictionary(p => p.Name, p => p.Value);
        foreach(bool withOptional in new[] { false, true }) {
            if(withOptional)
                body["optional"] = JsonSerializer.SerializeToElement(OrderText);
            else
                body.Remove("optional");
            using HttpResponseMessage echo = await client.PostAsJsonAsync("/orders", body, ct);
            Assert.Equal(HttpStatusCode.OK, echo.StatusCode);
            using JsonDocument echoed = JsonDocument.Parse(await echo.Content.ReadAsStringAsync(ct));
            foreach(string name in new[] { "order", "versioned", "ticket", "protected", "raw" })
                Assert.Equal(values.GetProperty(name).GetString(), echoed.RootElement.GetProperty(name).GetString());
            Assert.Equal(withOptional ? OrderText : null, echoed.RootElement.GetProperty("optional").GetString());
        }
        body["order"] = JsonSerializer.SerializeToElement(RawGuid);
        using HttpResponseMessage wrongGuid = await client.PostAsJsonAsync("/orders", body, ct);
        Assert.Equal(HttpStatusCode.BadRequest, wrongGuid.StatusCode);
        body["order"] = values.GetProperty("order");
        body["ticket"] = JsonSerializer.SerializeToElement(61);
        using HttpResponseMessage numericTicket = await client.PostAsJsonAsync("/orders", body, ct);
        Assert.Equal(HttpStatusCode.BadRequest, numericTicket.StatusCode);
    }

    [Fact]
    public async Task Route_and_query_keep_the_framework_schema_and_binding() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using WebApplication app = await StartAsync(ct);
        using HttpClient client = CreateClient(app);
        using JsonDocument enabled = await DocumentAsync(client, "v1", ct);
        using JsonDocument baseline = await DocumentAsync(client, "baseline", ct);
        JsonElement parameters = Operation(enabled.RootElement, "/orders/{id}", "get").GetProperty("parameters");
        Assert.True(JsonElement.DeepEquals(parameters, Operation(baseline.RootElement, "/orders/{id}", "get").GetProperty("parameters")));
        JsonElement id = parameters.EnumerateArray().Single(p => p.GetProperty("in").GetString() == "path");
        JsonElement query = parameters.EnumerateArray().Single(p => p.GetProperty("in").GetString() == "query");
        Assert.True(id.GetProperty("required").GetBoolean());
        Assert.False(query.TryGetProperty("required", out JsonElement required) && required.GetBoolean());
        AssertIdentifierString(id.GetProperty("schema"));
        AssertIdentifierString(query.GetProperty("schema"));
        using JsonDocument absent = JsonDocument.Parse(await client.GetStringAsync($"/orders/{OrderText}", ct));
        Assert.Equal(OrderText, absent.RootElement.GetProperty("id").GetString());
        Assert.Equal(JsonValueKind.Null, absent.RootElement.GetProperty("query").ValueKind);
        using JsonDocument present = JsonDocument.Parse(await client.GetStringAsync($"/orders/{OrderText}?q={V7Text}", ct));
        Assert.Equal(V7Text, present.RootElement.GetProperty("query").GetString());
        using HttpResponseMessage malformed = await client.GetAsync($"/orders/{OrderText}?q={RawGuid}", ct);
        Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);
    }

    [Fact]
    public async Task Named_documents_preserve_host_options_transformers_and_converter_overrides() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using WebApplication app = await StartAsync(ct);
        using HttpClient client = CreateClient(app);
        using JsonDocument enabled = await DocumentAsync(client, "v1", ct);
        using JsonDocument baseline = await DocumentAsync(client, "baseline", ct);
        using JsonDocument partner = await DocumentAsync(client, "partner", ct);
        Assert.False(ResponseField(baseline.RootElement, "/orders", "post", "order").TryGetProperty("type", out _));
        Assert.StartsWith("3.0.", partner.RootElement.GetProperty("openapi").GetString());
        JsonElement order = ResponseField(partner.RootElement, "/orders", "post", "order");
        AssertIdentifierString(order);
        Assert.Equal("Host description", order.GetProperty("description").GetString());
        Assert.Equal("Host title", order.GetProperty("title").GetString());
        Assert.True(partner.RootElement.GetProperty("components").GetProperty("schemas").TryGetProperty("ExternalOrderId", out _));
        JsonElement hostShape = ResponseField(partner.RootElement, "/external", "get", "shape");
        Assert.Equal("integer", hostShape.GetProperty("type").GetString());
        Assert.Equal("int64", hostShape.GetProperty("format").GetString());
        JsonElement hostEnum = ResponseField(partner.RootElement, "/external", "get", "choice");
        Assert.False(hostEnum.TryGetProperty("type", out _));
        Assert.Equal(7, hostEnum.GetProperty("enum")[0].GetInt32());

        using JsonDocument actual = JsonDocument.Parse(await client.GetStringAsync("/external", ct));
        foreach(string name in new[] { "unrelated", "replacement", "perProperty" }) {
            Assert.False(ResponseField(enabled.RootElement, "/external", "get", name).TryGetProperty("type", out _));
            Assert.Equal(7, actual.RootElement.GetProperty(name).GetInt32());
        }
    }

    [Fact]
    public async Task Nullable_values_do_not_make_required_components_nullable_in_other_document_versions() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using WebApplication app = await StartAsync(ct);
        using HttpClient client = CreateClient(app);
        using JsonDocument partner = await DocumentAsync(client, "partner", ct);
        using JsonDocument inline = await DocumentAsync(client, "inline", ct);
        JsonElement v3 = partner.RootElement;
        JsonElement noRefs = inline.RootElement;
        AssertIdentifierString(ResponseField(v3, "/orders", "post", "versioned"));
        AssertIdentifierString(ResponseField(noRefs, "/orders", "post", "versioned"));

        JsonElement nullableRef = ResponseField(v3, "/orders/{id}", "get", "query");
        Assert.Contains(nullableRef.GetProperty("oneOf").EnumerateArray(), part =>
            part.TryGetProperty("nullable", out JsonElement flag) && flag.GetBoolean() &&
            part.TryGetProperty("enum", out JsonElement alternatives) &&
            alternatives.GetArrayLength() == 1 && alternatives[0].ValueKind == JsonValueKind.Null);
        Assert.Contains(nullableRef.GetProperty("oneOf").EnumerateArray(), part =>
            Resolve(v3, part).TryGetProperty("type", out JsonElement type) && type.GetString() == "string");
        AssertStringOrNull(ResponseField(noRefs, "/orders", "post", "optional"));
        AssertStringOrNull(ResponseField(noRefs, "/orders/{id}", "get", "query"));

        JsonElement array = ResponseSchema(noRefs, "/nullable-items", "get");
        AssertStringOrNull(Resolve(noRefs, array.GetProperty("items")));
        JsonElement nullableResponse = ResponseSchema(noRefs, "/nullable-result", "get");
        AssertNullableReferenceOrInline(noRefs, nullableResponse);
        AssertNullableReferenceOrInline(noRefs, Resolve(noRefs, ContentSchema(
            Operation(noRefs, "/nullable-body", "post").GetProperty("requestBody"))));
        using JsonDocument standard = await DocumentAsync(client, "v1", ct);
        AssertNullableReferenceOrInline(standard.RootElement, ResponseSchema(standard.RootElement, "/nullable-result", "get"));
        AssertNullableReferenceOrInline(standard.RootElement, Resolve(standard.RootElement, ContentSchema(
            Operation(standard.RootElement, "/nullable-body", "post").GetProperty("requestBody"))));
        AssertStringOrNull(Resolve(standard.RootElement, ResponseSchema(standard.RootElement, "/nullable-items", "get").GetProperty("items")));
        using JsonDocument items = JsonDocument.Parse(await client.GetStringAsync("/nullable-items", ct));
        Assert.Equal(V7Text, items.RootElement[0].GetString());
        Assert.Equal(JsonValueKind.Null, items.RootElement[1].ValueKind);
        using HttpResponseMessage nullBody = await client.PostAsJsonAsync<VersionedId?>("/nullable-body", null, ct);
        Assert.Equal(HttpStatusCode.OK, nullBody.StatusCode);
        Assert.True(await nullBody.Content.ReadFromJsonAsync<bool>(ct));
    }

    [Fact]
    public async Task String_keyed_dictionary_value_schema_matches_json_and_keeps_host_overrides() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using WebApplication app = await StartAsync(ct);
        using HttpClient client = CreateClient(app);
        using JsonDocument enabled = await DocumentAsync(client, "v1", ct);
        using JsonDocument baseline = await DocumentAsync(client, "baseline", ct);
        using JsonDocument partner = await DocumentAsync(client, "partner", ct);
        JsonElement root = enabled.RootElement;
        JsonElement v3 = partner.RootElement;

        JsonElement request = Resolve(root, ContentSchema(Operation(root, "/dictionary", "post").GetProperty("requestBody")));
        JsonElement response = ResponseSchema(root, "/dictionary", "post");
        foreach(JsonElement dictionary in new[] { request, response }) {
            Assert.Equal("object", dictionary.GetProperty("type").GetString());
            AssertStringOrNull(Resolve(root, dictionary.GetProperty("additionalProperties")));
        }

        JsonElement v3Dictionary = ResponseSchema(v3, "/dictionary", "post");
        JsonElement v3Values = Resolve(v3, v3Dictionary.GetProperty("additionalProperties"));
        Assert.Equal("string", v3Values.GetProperty("type").GetString());
        Assert.True(v3Values.GetProperty("nullable").GetBoolean());
        AssertIdentifierString(Resolve(root, ResponseSchema(root, "/dictionary-strict", "get").GetProperty("additionalProperties")));
        Assert.False(ResponseSchema(baseline.RootElement, "/dictionary", "post").TryGetProperty("additionalProperties", out _));

        // Host contracts and existing built-in schemas are not inferred a second time.
        Assert.False(ResponseSchema(v3, "/dictionary-strict", "get").GetProperty("additionalProperties").GetBoolean());
        JsonElement hostValues = Resolve(v3, ResponseSchema(v3, "/dictionary-host-values", "get").GetProperty("additionalProperties"));
        Assert.Equal("integer", hostValues.GetProperty("type").GetString());
        Assert.Equal("int64", hostValues.GetProperty("format").GetString());
        foreach((string path, string child, string description) in new[] {
            ("/annotated-dictionary", "additionalProperties", "Host value description"),
            ("/annotated-array", "items", "Host item description")
        }) {
            JsonElement annotated = Resolve(root, ResponseSchema(root, path, "get").GetProperty(child));
            JsonElement annotatedV3 = Resolve(v3, ResponseSchema(v3, path, "get").GetProperty(child));
            Assert.Equal(description, annotated.GetProperty("description").GetString());
            AssertStringOrNull(annotated);
            Assert.Equal(description, annotatedV3.GetProperty("description").GetString());
            Assert.Equal("string", annotatedV3.GetProperty("type").GetString());
            Assert.True(annotatedV3.GetProperty("nullable").GetBoolean());
        }
        foreach(string path in new[] { "/dictionary-numeric", "/dictionary-custom-value", "/dictionary-custom-map", "/dictionary-custom-property" }) {
            Assert.True(JsonElement.DeepEquals(ResponseSchema(root, path, "get"), ResponseSchema(baseline.RootElement, path, "get")), path);
        }

        using HttpResponseMessage echo = await client.PostAsJsonAsync("/dictionary",
            new Dictionary<string, string?> { ["present"] = V7Text, ["empty"] = null }, ct);
        Assert.Equal(HttpStatusCode.OK, echo.StatusCode);
        using JsonDocument echoed = JsonDocument.Parse(await echo.Content.ReadAsStringAsync(ct));
        Assert.Equal(V7Text, echoed.RootElement.GetProperty("present").GetString());
        Assert.Equal(JsonValueKind.Null, echoed.RootElement.GetProperty("empty").ValueKind);
        using HttpResponseMessage numeric = await client.PostAsJsonAsync("/dictionary",
            new Dictionary<string, int> { ["invalid"] = 7 }, ct);
        Assert.Equal(HttpStatusCode.BadRequest, numeric.StatusCode);
        using JsonDocument customMap = JsonDocument.Parse(await client.GetStringAsync("/dictionary-custom-map", ct));
        Assert.Equal(7, customMap.RootElement.GetInt32());
        using JsonDocument customProperty = JsonDocument.Parse(await client.GetStringAsync("/dictionary-custom-property", ct));
        Assert.Equal(7, customProperty.RootElement.GetProperty("map").GetInt32());
    }

    private static void AssertNullableReferenceOrInline(JsonElement root, JsonElement schema) {
        if(schema.TryGetProperty("oneOf", out JsonElement alternatives)) {
            string?[] types = alternatives.EnumerateArray().Select(part => Resolve(root, part).GetProperty("type").GetString()).ToArray();
            Assert.Equal(new[] { "null", "string" }, types.Order(StringComparer.Ordinal));
        }
        else {
            AssertStringOrNull(schema);
        }
    }

    private static void AssertStringOrNull(JsonElement schema) {
        Assert.True(schema.TryGetProperty("type", out JsonElement type), schema.GetRawText());
        string?[] types = type.EnumerateArray().Select(part => part.GetString()).ToArray();
        Assert.Equal(new[] { "null", "string" }, types.Order(StringComparer.Ordinal));
    }

    private static async Task<WebApplication> StartAsync(CancellationToken ct) {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.ConfigureHttpJsonOptions(options => {
            options.SerializerOptions.Converters.Add(new NumberConverter<HostConvertedId>());
            options.SerializerOptions.Converters.Add(new MapAsNumberConverter<VersionedId>());
        });
        builder.Services.AddOpenApi(options => options.AddSchemaTransformer(AnnotateCollectionValues).AddWiaojIdentifiers());
        builder.Services.AddOpenApi("baseline", options => options.ShouldInclude = _ => true);
        builder.Services.AddOpenApi("inline", options => {
            options.ShouldInclude = _ => true;
            options.CreateSchemaReferenceId = _ => null;
            options.AddSchemaTransformer(AnnotateCollectionValues);
            options.AddWiaojIdentifiers();
        });
        builder.Services.AddOpenApi("partner", options => {
            options.ShouldInclude = _ => true;
            options.OpenApiVersion = OpenApiSpecVersion.OpenApi3_0;
            var defaultReferenceId = options.CreateSchemaReferenceId;
            options.CreateSchemaReferenceId = info => info.Type == typeof(OrderId) ? "ExternalOrderId" : defaultReferenceId(info);
            options.AddSchemaTransformer((schema, context, _) => {
                if(context.JsonTypeInfo.Type == typeof(OrderId)) schema.Description = "Host description";
                if(context.JsonTypeInfo.Type == typeof(HostShapeId)) {
                    schema.Type = JsonSchemaType.Integer;
                    schema.Format = "int64";
                }
                if(context.JsonTypeInfo.Type == typeof(HostEnumId))
                    schema.Enum = [JsonValue.Create(7)];
                if(context.JsonTypeInfo.Type == typeof(Dictionary<string, TicketId>))
                    schema.AdditionalPropertiesAllowed = false;
                if(context.JsonTypeInfo.Type == typeof(Dictionary<string, OrderId>))
                    schema.AdditionalProperties = new OpenApiSchema { Type = JsonSchemaType.Integer, Format = "int64" };
                return Task.CompletedTask;
            });
            options.AddSchemaTransformer(AnnotateCollectionValues);
            options.AddWiaojIdentifiers();
            options.AddSchemaTransformer((schema, context, _) => {
                if(context.JsonTypeInfo.Type == typeof(OrderId)) schema.Title = "Host title";
                return Task.CompletedTask;
            });
        });
        WebApplication app = builder.Build();
        // The fixed test codec applies to API traffic only; document generation has no current codec.
        IdCodec codec = new AesIdCodec(new byte[32]);
        app.UseWhen(context => !context.Request.Path.StartsWithSegments("/openapi"), branch =>
            branch.Use(async (context, next) => {
                using IDisposable scope = IdCodec.Override(codec);
                await next(context);
            }));
        app.MapOpenApi();
        app.MapPost("/dictionary", (Dictionary<string, VersionedId?> body) => TypedResults.Ok(body));
        app.MapGet("/dictionary-strict", () => TypedResults.Ok(new Dictionary<string, TicketId> { ["a"] = TicketId.From(new(7)) }));
        app.MapGet("/dictionary-host-values", () => TypedResults.Ok(new Dictionary<string, OrderId> { ["a"] = OrderId.FromGuid(Guid.Parse(RawGuid)) }));
        app.MapGet("/dictionary-numeric", () => TypedResults.Ok(new Dictionary<string, int> { ["number"] = 7 }));
        app.MapGet("/dictionary-custom-value", () => TypedResults.Ok(new Dictionary<string, HostConvertedId> { ["a"] = HostConvertedId.From(new(7)) }));
        app.MapGet("/dictionary-custom-map", () => TypedResults.Ok(new Dictionary<string, VersionedId>()));
        app.MapGet("/dictionary-custom-property", () => TypedResults.Ok(new CustomMapBody(new Dictionary<string, OrderId>())));
        app.MapGet("/annotated-dictionary", () => TypedResults.Ok(new Dictionary<string, OrderId?> { ["empty"] = null }));
        app.MapGet("/annotated-array", () => TypedResults.Ok<OrderId?[]>([null]));
        app.MapGet("/orders/{id}", (OrderId id, VersionedId? q) => TypedResults.Ok(new RouteResult(id, q)));
        app.MapPost("/orders", (OrderBody body) => TypedResults.Ok(body));
        app.MapGet("/sample", () => TypedResults.Ok(new OrderBody(OrderId.FromGuid(Guid.Parse(RawGuid)),
            VersionedId.FromGuid(Guid.Parse("01900000-0000-7000-8000-000000000001")),
            TicketId.From(new(61)), ProtectedTicketId.From(new(61)), Guid.Parse(RawGuid))));
        app.MapGet("/nullable-items", () => TypedResults.Ok<VersionedId?[]>([
            VersionedId.FromGuid(Guid.Parse("01900000-0000-7000-8000-000000000001")), null]));
        app.MapGet("/nullable-result", () => TypedResults.Ok<VersionedId?>(null));
        app.MapPost("/nullable-body", ([FromBody] VersionedId? input) => TypedResults.Ok(input is null));
        app.MapGet("/external", () => TypedResults.Ok(new ExternalBody(HostShapeId.From(new(7)), HostEnumId.From(new(7)),
            new Unrelated(), HostConvertedId.From(new(7)), PropertyConvertedId.From(new(7)))));
        try {
            await app.StartAsync(ct);
            return app;
        }
        catch {
            await app.DisposeAsync();
            throw;
        }
    }

    private static Task AnnotateCollectionValues(
        OpenApiSchema schema,
        OpenApiSchemaTransformerContext context,
        CancellationToken cancellationToken) {
        if(context.JsonTypeInfo.Type == typeof(Dictionary<string, OrderId?>))
            schema.AdditionalProperties = new OpenApiSchema { Description = "Host value description" };
        if(context.JsonTypeInfo.Type == typeof(OrderId?[]))
            schema.Items = new OpenApiSchema { Description = "Host item description" };
        return Task.CompletedTask;
    }

    private static HttpClient CreateClient(WebApplication app) {
        string address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses.Single()
            ?? throw new InvalidOperationException("Missing Kestrel address.");
        return new HttpClient { BaseAddress = new Uri(address) };
    }
    private static async Task<JsonDocument> DocumentAsync(HttpClient client, string name, CancellationToken ct) =>
        JsonDocument.Parse(await client.GetStringAsync($"/openapi/{name}.json", ct));
    private static JsonElement Operation(JsonElement root, string path, string verb) =>
        root.GetProperty("paths").GetProperty(path).GetProperty(verb);
    private static JsonElement ContentSchema(JsonElement body) =>
        body.GetProperty("content").GetProperty("application/json").GetProperty("schema");
    private static JsonElement ResponseField(JsonElement root, string path, string verb, string field) {
        return Resolve(root, ResponseSchema(root, path, verb).GetProperty("properties").GetProperty(field));
    }

    private static JsonElement ResponseSchema(JsonElement root, string path, string verb) =>
        Resolve(root, ContentSchema(Operation(root, path, verb).GetProperty("responses").GetProperty("200")));
    private static JsonElement Resolve(JsonElement root, JsonElement schema) {
        const string prefix = "#/components/schemas/";
        return schema.TryGetProperty("$ref", out JsonElement reference) && reference.GetString() is { } value &&
            value.StartsWith(prefix, StringComparison.Ordinal)
            ? root.GetProperty("components").GetProperty("schemas").GetProperty(value[prefix.Length..]) : schema;
    }
    private static void AssertIdentifierString(JsonElement schema) {
        Assert.Equal("string", schema.GetProperty("type").GetString());
        Assert.False(schema.TryGetProperty("format", out _));
        Assert.False(schema.TryGetProperty("pattern", out _));
        Assert.False(schema.TryGetProperty("example", out _));
    }
}

[Identifier("order", Kind = IdentifierKind.Guid, Codec = IdentifierCodec.Plain)]
public readonly partial record struct OrderId;
[Identifier("versioned", Kind = IdentifierKind.GuidV7, Codec = IdentifierCodec.Plain)]
public readonly partial record struct VersionedId;
[Identifier("ticket", Codec = IdentifierCodec.Plain)]
public readonly partial record struct TicketId;
[Identifier("protected")]
public readonly partial record struct ProtectedTicketId;
[Identifier("shape", Codec = IdentifierCodec.Plain)]
public readonly partial record struct HostShapeId;
[Identifier("choice", Codec = IdentifierCodec.Plain)]
public readonly partial record struct HostEnumId;
[Identifier("replaced", Codec = IdentifierCodec.Plain)]
public readonly partial record struct HostConvertedId;
[Identifier("property", Codec = IdentifierCodec.Plain)]
public readonly partial record struct PropertyConvertedId;
public sealed record RouteResult(OrderId Id, VersionedId? Query);
public sealed record OrderBody(OrderId Order, VersionedId Versioned, TicketId Ticket, ProtectedTicketId Protected, Guid Raw, OrderId? Optional = null);
public sealed record ExternalBody(HostShapeId Shape, HostEnumId Choice, Unrelated Unrelated, HostConvertedId Replacement,
    [property: JsonConverter(typeof(NumberConverter<PropertyConvertedId>))] PropertyConvertedId PerProperty);
[JsonConverter(typeof(NumberConverter<Unrelated>))]
public readonly record struct Unrelated;
public sealed class NumberConverter<T> : JsonConverter<T> where T : struct {
    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) {
        _ = reader.GetInt32();
        return default;
    }

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => writer.WriteNumberValue(7);
}

public sealed record CustomMapBody(
    [property: JsonConverter(typeof(MapAsNumberConverter<OrderId>))] Dictionary<string, OrderId> Map);
public sealed class MapAsNumberConverter<T> : JsonConverter<Dictionary<string, T>> {
    public override Dictionary<string, T> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) {
        _ = reader.GetInt32();
        return new();
    }

    public override void Write(Utf8JsonWriter writer, Dictionary<string, T> value, JsonSerializerOptions options) =>
        writer.WriteNumberValue(7);
}
