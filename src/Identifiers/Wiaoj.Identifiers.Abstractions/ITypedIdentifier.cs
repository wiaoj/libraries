namespace Wiaoj.Identifiers;

/// <summary>Enables a single typed codec API for identifiers with different backing values.</summary>
/// <remarks>Use <see cref="IdCodec"/> for normal calls. Implement the backing-kind contract for a Snowflake or GUID identifier.</remarks>
/// <typeparam name="TSelf">The identifier type.</typeparam>
public interface ITypedIdentifier<TSelf> where TSelf : struct, ITypedIdentifier<TSelf> {
    /// <summary>Writes the identifier with the selected codec and the type's own prefix.</summary>
    static abstract string EncodeUsingCodec(IdCodec codec, TSelf id);

    /// <summary>Reads an identifier from text using the selected codec.</summary>
    static abstract bool TryDecodeUsingCodec(IdCodec codec, ReadOnlySpan<char> text, out TSelf id);

    /// <summary>Reads an identifier from ASCII UTF-8 using the selected codec.</summary>
    static abstract bool TryDecodeUsingCodec(IdCodec codec, ReadOnlySpan<byte> utf8Text, out TSelf id);
}
