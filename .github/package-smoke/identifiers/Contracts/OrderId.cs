using Wiaoj.Identifiers;

[Identifier("order", Kind = IdentifierKind.GuidV7, Codec = IdentifierCodec.Plain)]
public readonly partial record struct OrderId;

[Identifier("external", Kind = IdentifierKind.Guid)]
public readonly partial record struct ExternalId;

[Identifier("ticket")]
public readonly partial record struct TicketId;
