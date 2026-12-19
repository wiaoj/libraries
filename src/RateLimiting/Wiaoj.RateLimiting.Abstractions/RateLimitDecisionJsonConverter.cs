using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Wiaoj.RateLimiting;

/// <summary>Preserves the flat decision JSON shape for reflection and source-generated serializers.</summary>
public sealed class RateLimitDecisionJsonConverter : JsonConverter<RateLimitDecision> {
    private static readonly ConditionalWeakTable<JsonSerializerOptions, DecisionJsonContext> Contexts = new();

    private static DecisionJsonContext Context(JsonSerializerOptions options) =>
        Contexts.GetValue(options, static key => new DecisionJsonContext(new JsonSerializerOptions(key)));

    /// <inheritdoc/>
    public override RateLimitDecision Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) {
        var data = JsonSerializer.Deserialize(ref reader, Context(options).DecisionJson);
        try {
            if(data.IsAllowed) {
                if(data.RetryAfter.HasValue || data.RejectionReason != RateLimitRejectionReason.Admitted) {
                    throw new JsonException("An admission cannot include rejection metadata.");
                }
                return new RateLimitAdmission(data.Remaining);
            }
            var reason = data.RejectionReason == RateLimitRejectionReason.Admitted
                ? RateLimitRejectionReason.Unspecified : data.RejectionReason;
            return new RateLimitRejection(reason, data.RetryAfter, data.Remaining);
        }
        catch(ArgumentException error) {
            throw new JsonException("Invalid rate limit decision.", error);
        }
    }

    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, RateLimitDecision value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, new DecisionJson(value.IsAllowed, value.RetryAfter, value.Remaining, value.RejectionReason),
            Context(options).DecisionJson);
}

internal readonly record struct DecisionJson(bool IsAllowed, TimeSpan? RetryAfter, long? Remaining, RateLimitRejectionReason RejectionReason);

[JsonSerializable(typeof(DecisionJson))]
internal partial class DecisionJsonContext : JsonSerializerContext;
