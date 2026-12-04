namespace Wiaoj.Identifiers;

/// <summary>Selects the text codec used by a generated identifier type.</summary>
public enum IdentifierCodec {
    /// <summary>Uses the host's current identifier codec.</summary>
    Current = 0,

    /// <summary>Uses the plain codec independently of the host's configuration.</summary>
    Plain = 1
}
