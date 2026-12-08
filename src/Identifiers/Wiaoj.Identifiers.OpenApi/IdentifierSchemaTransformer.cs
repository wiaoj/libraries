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
        if(context.JsonPropertyInfo?.CustomConverter is not null || HasCompositionOrValueConstraint(schema))
            return Task.CompletedTask;

        JsonTypeInfo info = context.JsonTypeInfo;
        if(schema.Type is { } collectionType && info.ElementType is { } element) {
            if(collectionType.HasFlag(JsonSchemaType.Array) && info.Kind == JsonTypeInfoKind.Enumerable)
                schema.Items = DescribeCollectionValue(info.Options.GetTypeInfo(element), schema.Items);
            else if(collectionType.HasFlag(JsonSchemaType.Object) && info.Kind == JsonTypeInfoKind.Dictionary &&
                    info.KeyType == typeof(string) && schema.AdditionalPropertiesAllowed &&
                    schema.Properties is not { Count: > 0 })
                schema.AdditionalProperties = DescribeCollectionValue(info.Options.GetTypeInfo(element), schema.AdditionalProperties);

            return Task.CompletedTask;
        }

        if(!HasValueShape(schema) && IdentifierShape(info) is { } shape) {
            // Top-level schemas also receive the framework's nullable wrapper; inline DTO
            // properties do not always receive it (for example when they have a default of null).
            schema.Type = context.JsonPropertyInfo is null || IsFrameworkComponent(schema)
                ? JsonSchemaType.String
                : shape;
        }

        return Task.CompletedTask;
    }

    private static IOpenApiSchema? DescribeCollectionValue(JsonTypeInfo valueInfo, IOpenApiSchema? value) {
        if(IdentifierShape(valueInfo) is not { } shape)
            return value;

        // The exporter drops unconstrained custom-converter items/values. An earlier host
        // transformer may supply annotations on one instead. This is an inline nullable value,
        // not the shared component or the top-level schema handled by the framework's wrapper.
        if(value is null)
            return new OpenApiSchema { Type = shape };

        if(value is OpenApiSchema concrete && !HasValueShape(concrete) && !HasCompositionOrValueConstraint(concrete) &&
           !IsFrameworkComponent(concrete))
            concrete.Type = shape;

        return value;
    }

    private static bool HasValueShape(OpenApiSchema schema) =>
        schema.Type is not null || schema.Properties is { Count: > 0 } || schema.Required is { Count: > 0 } ||
        schema.Items is not null || schema.AdditionalProperties is not null || !schema.AdditionalPropertiesAllowed ||
        schema.Format is not null || schema.Pattern is not null;

    private static bool HasCompositionOrValueConstraint(OpenApiSchema schema) =>
        schema.AllOf is { Count: > 0 } || schema.AnyOf is { Count: > 0 } || schema.OneOf is { Count: > 0 } ||
        schema.Not is not null || schema.Const is not null || schema.Enum is { Count: > 0 } ||
        schema.Minimum is not null || schema.Maximum is not null ||
        schema.MinLength is not null || schema.MaxLength is not null || schema.MultipleOf is not null;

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
