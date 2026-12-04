using Wiaoj.Identifiers;

namespace Wiaoj.Webhooks;

[Identifier("batch", Kind = IdentifierKind.GuidV7, Codec = IdentifierCodec.Plain)]
internal readonly partial record struct WebhookDispatchBatchId;
