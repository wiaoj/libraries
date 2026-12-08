using System.Reflection;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Wiaoj.Identifiers.OpenApi;

internal sealed class IdentifierSchemaTransformer : IOpenApiSchemaTransformer {
    // ASP.NET Core 11's schema resolver wraps nullable property references after transformers run.
    // The referenced component itself must not admit null, because required IDs reuse it.
    private const string FrameworkNullablePropertyMarker = "x-is-nullable-property";
    private const string FrameworkComponentMarker = "x-schema-id";

    public Task TransformAsync(
        OpenApiSchema schema,
        OpenApiSchemaTransformerContext context,
        CancellationToken cancellationToken) {
        if(context.JsonPropertyInfo?.CustomConverter is not null ||
           schema.AllOf is { Count: > 0 } || schema.AnyOf is { Count: > 0 } || schema.OneOf is { Count: > 0 } ||
           schema.Not is not null || schema.Const is not null || schema.Enum is { Count: > 0 })
            return Task.CompletedTask;

        JsonTypeInfo info = context.JsonTypeInfo;
        if(schema.Type is { } type && type.HasFlag(JsonSchemaType.Array) &&
           schema.Items is null && info.Kind == JsonTypeInfoKind.Enumerable &&
           info.ElementType is { } element && IdentifierShape(info.Options.GetTypeInfo(element)) is { } itemShape) {
            // The exporter drops unconstrained custom-converter items instead of passing an empty
            // item to transformers. Add only the missing item schema, not a second array schema.
            schema.Items = new OpenApiSchema { Type = itemShape };
            return Task.CompletedTask;
        }

        if(schema.Type is { } objectType && objectType.HasFlag(JsonSchemaType.Object) &&
           schema.AdditionalPropertiesAllowed && schema.AdditionalProperties is null &&
           schema.Properties is not { Count: > 0 } &&
           info.Kind == JsonTypeInfoKind.Dictionary && info.KeyType == typeof(string) &&
           info.ElementType is { } valueType && IdentifierShape(info.Options.GetTypeInfo(valueType)) is { } valueShape) {
            // As with array items, the exporter omits unconstrained custom-converter values.
            schema.AdditionalProperties = new OpenApiSchema { Type = valueShape };
            return Task.CompletedTask;
        }

        if(schema.Type is not null || schema.Properties is { Count: > 0 } ||
           schema.Items is not null || schema.AdditionalProperties is not null)
            return Task.CompletedTask;

        if(IdentifierShape(info) is { } shape)
            // Top-level schemas also receive the framework's nullable wrapper; inline DTO
            // properties do not always receive it (for example when they have a default of null).
            schema.Type = context.JsonPropertyInfo is null || IsFrameworkComponent(schema)
                ? JsonSchemaType.String
                : shape;

        return Task.CompletedTask;
    }

    private static JsonSchemaType? IdentifierShape(JsonTypeInfo info) {
        Type? underlying = Nullable.GetUnderlyingType(info.Type);
        if(underlying is not null) {
            // Only unwrap the built-in nullable converter, never a host's nullable converter.
            if(info.Converter.GetType().Assembly != typeof(JsonConverter).Assembly ||
               !underlying.IsDefined(typeof(IdentifierAttribute), inherit: false))
                return null;

            info = info.Options.GetTypeInfo(underlying);
        }

        // The attribute identifies our declarations, and the active converter identifies their JSON contract.
        Type type = info.Type;
        return type.IsDefined(typeof(IdentifierAttribute), inherit: false) &&
               type.GetCustomAttribute<JsonConverterAttribute>(inherit: false)?.ConverterType == info.Converter.GetType()
            ? underlying is null ? JsonSchemaType.String : JsonSchemaType.String | JsonSchemaType.Null
            : null;
    }

    private static bool IsFrameworkComponent(OpenApiSchema schema) =>
        schema.Metadata?.TryGetValue(FrameworkNullablePropertyMarker, out object? nullable) == true && nullable is true ||
        schema.Metadata?.TryGetValue(FrameworkComponentMarker, out object? component) == true && component is string { Length: > 0 };
}
