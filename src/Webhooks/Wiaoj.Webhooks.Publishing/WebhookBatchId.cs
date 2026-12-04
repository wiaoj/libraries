using Wiaoj.Identifiers;

namespace Wiaoj.Webhooks.Publishing;

/// <summary>Identifies a webhook publish batch in canonical GUID v7 text.</summary>
[Identifier("batch", Kind = IdentifierKind.GuidV7, Codec = IdentifierCodec.Plain)]
public readonly partial record struct WebhookBatchId;
