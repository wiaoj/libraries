using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Wiaoj.RateLimiting;

/// <summary>Keeps the flat admission JSON shape while the type stores a value object.</summary>
public sealed class RateLimitAdmissionJsonConverter : JsonConverter<RateLimitAdmission> {
    private static readonly ConditionalWeakTable<JsonSerializerOptions, CaseJsonContext> Contexts = new();

    private static CaseJsonContext Context(JsonSerializerOptions options) =>
        Contexts.GetValue(options, static key => new CaseJsonContext(new JsonSerializerOptions(key)));

    /// <inheritdoc/>
    public override RateLimitAdmission Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        new(JsonSerializer.Deserialize(ref reader, Context(options).AdmissionJson).Remaining);

    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, RateLimitAdmission value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, new AdmissionJson(value.RemainingQuota?.Value), Context(options).AdmissionJson);
}

internal readonly record struct AdmissionJson(long? Remaining);

[JsonSerializable(typeof(AdmissionJson))]
[JsonSerializable(typeof(RejectionJson))]
internal partial class CaseJsonContext : JsonSerializerContext;
