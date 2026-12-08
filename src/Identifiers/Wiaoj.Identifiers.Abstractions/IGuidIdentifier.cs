namespace Wiaoj.Identifiers;

/// <summary>Exposes the underlying database value and factories of a generated GUID-backed identifier.</summary>
/// <typeparam name="TSelf">The identifier type.</typeparam>
public interface IGuidIdentifier<TSelf> : ITypedIdentifier<TSelf> where TSelf : struct, IGuidIdentifier<TSelf> {
    /// <summary>Gets the prefix written for this identifier.</summary>
    static abstract string Prefix { get; }

    /// <summary>Creates an identifier with a fresh version-7 GUID.</summary>
    static abstract TSelf New();

    /// <summary>Creates an identifier from a raw GUID, validating the selected identifier kind.</summary>
    static abstract TSelf FromGuid(Guid value);

    /// <summary>Attempts to create an identifier from a raw GUID, validating the selected identifier kind.</summary>
    static virtual bool TryFromGuid(Guid value, out TSelf identifier) {
        if(value != Guid.Empty) {
            try {
                identifier = TSelf.FromGuid(value);
                return true;
            }
            catch(ArgumentException) {
            }
            catch(InvalidCastException) {
            }
        }

        identifier = default;
        return false;
    }

    /// <summary>Returns the raw GUID used by persistence providers.</summary>
    Guid ToGuid();

    static string ITypedIdentifier<TSelf>.EncodeUsingCodec(IdCodec codec, TSelf id) =>
        codec.EncodeGuid(TSelf.Prefix, id.ToGuid());

    static bool ITypedIdentifier<TSelf>.TryDecodeUsingCodec(IdCodec codec, ReadOnlySpan<char> text, out TSelf id) {
        if(codec.TryDecodeGuid(TSelf.Prefix, text, out Guid value)) {
            return TSelf.TryFromGuid(value, out id);
        }

        id = default;
        return false;
    }

    static bool ITypedIdentifier<TSelf>.TryDecodeUsingCodec(IdCodec codec, ReadOnlySpan<byte> utf8Text, out TSelf id) {
        if(codec.TryDecodeGuid(TSelf.Prefix, utf8Text, out Guid value)) {
            return TSelf.TryFromGuid(value, out id);
        }

        id = default;
        return false;
    }
}
