using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Wiaoj.RateLimiting;

/// <summary>Keeps the flat rejection JSON shape while the type stores value objects.</summary>
public sealed class RateLimitRejectionJsonConverter : JsonConverter<RateLimitRejection> {
    private static readonly ConditionalWeakTable<JsonSerializerOptions, CaseJsonContext> Contexts = new();

    private static CaseJsonContext Context(JsonSerializerOptions options) =>
        Contexts.GetValue(options, static key => new CaseJsonContext(new JsonSerializerOptions(key)));

    /// <inheritdoc/>
    public override RateLimitRejection Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) {
        RejectionJson payload = JsonSerializer.Deserialize(ref reader, Context(options).RejectionJson);
        return new RateLimitRejection(payload.Reason, payload.RetryAfter, payload.Remaining);
    }

    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, RateLimitRejection value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer,
            new RejectionJson(value.Reason, value.RetryAdvice?.Delay, value.RemainingQuota?.Value),
            Context(options).RejectionJson);
}

internal readonly record struct RejectionJson(RateLimitRejectionReason Reason, TimeSpan? RetryAfter, long? Remaining);
