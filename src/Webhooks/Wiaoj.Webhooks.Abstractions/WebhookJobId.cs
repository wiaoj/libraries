using Wiaoj.Identifiers;

namespace Wiaoj.Webhooks;

/// <summary>Identifies a webhook delivery job in canonical GUID v7 text.</summary>
[Identifier("job", Kind = IdentifierKind.GuidV7, Codec = IdentifierCodec.Plain)]
public readonly partial record struct WebhookJobId;
