namespace Wiaoj.Identifiers;

/// <summary>Selects the backing value and validation rules of a generated identifier.</summary>
public enum IdentifierKind {
    /// <summary>A Snowflake identifier. This is the default.</summary>
    Snowflake = 0,
    /// <summary>A non-empty GUID. Newly generated values are version 7.</summary>
    Guid = 1,
    /// <summary>A non-empty, strictly version-7 GUID.</summary>
    GuidV7 = 2
}
