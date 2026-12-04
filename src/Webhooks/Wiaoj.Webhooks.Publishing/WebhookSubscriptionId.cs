using Wiaoj.Identifiers;

namespace Wiaoj.Webhooks.Publishing;

/// <summary>Identifies a webhook subscription in canonical GUID v7 text.</summary>
[Identifier("sub", Kind = IdentifierKind.GuidV7, Codec = IdentifierCodec.Plain)]
public readonly partial record struct WebhookSubscriptionId;
