using System.Text.Json.Serialization;

namespace Wiaoj.Results.AspNetCore;

/// <summary>One item in the <c>violations</c> extension of a multi-error typed problem response.</summary>
/// <param name="Code">The machine-readable error code.</param>
/// <param name="Description">The human-readable error description.</param>
/// <param name="Type">The error category name.</param>
/// <param name="Metadata">The optional error metadata; its value types also need JSON metadata.</param>
public sealed record ResultProblemViolation(
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("metadata")] IReadOnlyDictionary<string, object?>? Metadata);
