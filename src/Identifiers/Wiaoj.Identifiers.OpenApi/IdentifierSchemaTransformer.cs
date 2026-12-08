using System.Reflection;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Wiaoj.Identifiers.OpenApi;

internal sealed class IdentifierSchemaTransformer : IOpenApiSchemaTransformer {
    // ASP.NET Core 11 adds the null alternative to component references after schema transformers run.
    private const string FrameworkNullablePropertyMarker = "x-is-nullable-property";

    public Task TransformAsync(
        OpenApiSchema schema,
        OpenApiSchemaTransformerContext context,
        CancellationToken cancellationToken) {
        // Keep host-authored shapes; the framework owns nullable wrappers and references.
        if(schema.Type is not null ||
           schema.Properties is { Count: > 0 } || schema.Items is not null ||
           schema.AllOf is { Count: > 0 } || schema.AnyOf is { Count: > 0 } || schema.OneOf is { Count: > 0 } ||
           schema.Not is not null || schema.Const is not null ||
           context.JsonPropertyInfo?.CustomConverter is not null)
            return Task.CompletedTask;

        // The attribute identifies our declarations, and the active converter identifies their JSON contract.
        var jsonTypeInfo = context.JsonTypeInfo;
        Type? underlying = Nullable.GetUnderlyingType(jsonTypeInfo.Type);
        if(underlying is not null) {
            // Only unwrap the built-in nullable converter, never a host's nullable converter.
            if(jsonTypeInfo.Converter.GetType().Assembly != typeof(JsonConverter).Assembly ||
               !underlying.IsDefined(typeof(IdentifierAttribute), inherit: false))
                return Task.CompletedTask;

            jsonTypeInfo = jsonTypeInfo.Options.GetTypeInfo(underlying);
        }

        Type type = jsonTypeInfo.Type;
        if(type.IsDefined(typeof(IdentifierAttribute), inherit: false) &&
           type.GetCustomAttribute<JsonConverterAttribute>(inherit: false)?.ConverterType == jsonTypeInfo.Converter.GetType())
            schema.Type = underlying is null || HasFrameworkNullableWrapper(schema)
                ? JsonSchemaType.String
                : JsonSchemaType.String | JsonSchemaType.Null;

        return Task.CompletedTask;
    }

    private static bool HasFrameworkNullableWrapper(OpenApiSchema schema) =>
        schema.Metadata?.TryGetValue(FrameworkNullablePropertyMarker, out object? value) == true && value is true;
}
