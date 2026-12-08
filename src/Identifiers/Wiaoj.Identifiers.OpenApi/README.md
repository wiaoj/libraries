# Wiaoj.Identifiers.OpenApi

Opt-in ASP.NET Core OpenAPI documentation for [Wiaoj identifiers](../Wiaoj.Identifiers/README.md). Minimal API binding already documents ordinary typed identifier path and query parameters as strings. In JSON bodies and responses, ASP.NET Core cannot infer a generated custom converter's string shape, so those identifier schemas can be empty.

```csharp
using Microsoft.AspNetCore.OpenApi;

builder.Services.AddOpenApi(options => options.AddWiaojIdentifiers());

// Or enable it for a particular named document:
builder.Services.AddOpenApi("partner", options => {
    options.OpenApiVersion = Microsoft.OpenApi.OpenApiSpecVersion.OpenApi3_0;
    options.AddWiaojIdentifiers();
});
```

The adapter fills in the missing `type: string` for Guid, GuidV7 and Snowflake identifiers using their generated JSON converter. The string contains the identifier prefix and the codec's payload: it is not a raw UUID or an integer. No codec or key is needed to build the document. The adapter does not add a regular expression, use a live codec to generate examples, change binding or serialization, or rewrite the framework's references and nullability.

Normal Guid and unrelated types are unchanged. When an earlier host transformer adds only annotations to an otherwise untyped collection value, those annotations are retained and the identifier type is filled in. If the host replaces an identifier converter, it owns that wire schema. Host transformers still run in order: a concrete shape set before this adapter is preserved, metadata such as descriptions are retained, and transformers registered after it can further customize the schema. Named documents and OpenAPI versions remain standard ASP.NET Core options.

The adapter targets the ASP.NET Core 11 OpenAPI generator. It preserves the framework's null alternative for required/nullable properties sharing a component and supplements otherwise missing inline values, array items, and string-keyed dictionary values. These cases are checked against the emitted OpenAPI 3.0 and 3.2 documents; rerun the integration tests when upgrading ASP.NET Core OpenAPI.
