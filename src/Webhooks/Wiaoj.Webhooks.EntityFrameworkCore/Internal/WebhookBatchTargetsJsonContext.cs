using System.Text.Json.Serialization;
using Wiaoj.Serialization;

namespace Wiaoj.Webhooks.EntityFrameworkCore.Internal;

// Persistent row metadata, not the application-defined WebhookSerializerKey payload.
internal readonly struct WebhookBatchTargetsSerializerKey : ISerializerKey;

[JsonSerializable(typeof(string[]))]
internal sealed partial class WebhookBatchTargetsJsonContext : JsonSerializerContext;
