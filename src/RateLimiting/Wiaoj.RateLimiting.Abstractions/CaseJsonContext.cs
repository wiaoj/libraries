using System.Text.Json.Serialization;

namespace Wiaoj.RateLimiting;

/// <summary>Source-generated serializer context for the admission and rejection wire shapes.</summary>
[JsonSerializable(typeof(AdmissionJson))]
[JsonSerializable(typeof(RejectionJson))]
internal partial class CaseJsonContext : JsonSerializerContext;
