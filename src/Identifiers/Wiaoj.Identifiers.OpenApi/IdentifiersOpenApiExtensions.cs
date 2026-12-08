using Wiaoj.Identifiers.OpenApi;
using Wiaoj.Preconditions;

#pragma warning disable IDE0130
namespace Microsoft.AspNetCore.OpenApi;
#pragma warning restore IDE0130

/// <summary>Opt-in documentation for JSON values written by Wiaoj identifier converters.</summary>
public static class IdentifiersOpenApiExtensions {
    /// <summary>Adds string schemas for otherwise untyped Wiaoj identifier JSON values.</summary>
    /// <param name="options">The OpenAPI options for the document to enrich.</param>
    /// <returns>The same options, for chaining.</returns>
    public static OpenApiOptions AddWiaojIdentifiers(this OpenApiOptions options) {
        Preca.ThrowIfNull(options);
        options.AddSchemaTransformer(new IdentifierSchemaTransformer());
        return options;
    }
}
