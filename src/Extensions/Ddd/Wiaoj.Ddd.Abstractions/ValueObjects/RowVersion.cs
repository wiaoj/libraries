namespace Wiaoj.Ddd.ValueObjects;
/// <summary>
/// Represents a database concurrency token (Optimistic Concurrency Control).
/// Replaces raw byte[] to prevent primitive obsession.
/// </summary>
public readonly record struct RowVersion : IEquatable<RowVersion> {
    private readonly byte[] _value;

    /// <summary>Gets the token representing the absence of row-version bytes.</summary>
    public static RowVersion Empty { get; } = new([]);

    /// <summary>Gets the underlying token bytes without copying, or an empty array if unset. Treat the returned bytes as read-only.</summary>
    public byte[] Value => this._value ?? [];

    private RowVersion(byte[] value) {
        this._value = value;
    }

    /// <summary>Creates a row version from token bytes without copying. Null or empty input yields the empty token.</summary>
    public static RowVersion From(byte[] bytes) {
        if(bytes is null || bytes.Length == 0) {
            return Empty;
        }

        return new RowVersion(bytes);
    }

    // --- Equality ---
    /// <summary>Compares the token bytes with those of another row version.</summary>
    public bool Equals(RowVersion other) {
        return this.Value.AsSpan().SequenceEqual(other.Value.AsSpan());
    }
     

    /// <summary>Returns a hash code computed from the token bytes.</summary>
    public override int GetHashCode() {
        HashCode hash = new(); 
        hash.AddBytes(this.Value.AsSpan());
        return hash.ToHashCode();
    } 

    /// <summary>Returns the token bytes as standard Base64 text.</summary>
    public override string ToString() {
        return Convert.ToBase64String(this.Value);
    }
}